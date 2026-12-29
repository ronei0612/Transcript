using System.Diagnostics;
using Whisper.net;
using Whisper.net.Ggml;

namespace Transcript;

public enum ModelOption
{
    Small,
    Base,
    LargeV3TurboQ5
}

public enum LanguageMode
{
    AutoPtEn,
    Portuguese,
    English
}

public sealed record TranscriptionResult(
    string Text,
    string Language,
    double AudioSeconds,
    long ElapsedMs);

public sealed class TranscriptionService : IDisposable
{
    private readonly WhisperFactory _factory;
    private readonly WhisperProcessor _ptProcessor;
    private readonly WhisperProcessor _enProcessor;
    private readonly LanguageMode _mode;

    private TranscriptionService(
        WhisperFactory factory,
        WhisperProcessor ptProcessor,
        WhisperProcessor enProcessor,
        LanguageMode mode)
    {
        _factory = factory;
        _ptProcessor = ptProcessor;
        _enProcessor = enProcessor;
        _mode = mode;
    }

    public static (GgmlType Type, QuantizationType Quant, string FileName, long MinExpectedBytes) GetModelMetadata(ModelOption option) =>
        option switch
        {
            ModelOption.Base => (GgmlType.Base, QuantizationType.NoQuantization, "ggml-base.bin", 100L * 1024 * 1024),
            ModelOption.LargeV3TurboQ5 => (GgmlType.LargeV3Turbo, QuantizationType.Q5_0, "ggml-large-v3-turbo-q5_0.bin", 450L * 1024 * 1024),
            _ => (GgmlType.Small, QuantizationType.NoQuantization, "ggml-small.bin", 400L * 1024 * 1024)
        };

    public static async Task<TranscriptionService> CreateAsync(
        ModelOption modelOption,
        LanguageMode languageMode,
        string? vocabularyPrompt,
        IProgress<string>? statusProgress = null,
        CancellationToken ct = default)
    {
        string modelsDir = EnvironmentChecker.ModelsDirectory;
        Directory.CreateDirectory(modelsDir);

        var (ggmlType, quant, fileName, minBytes) = GetModelMetadata(modelOption);
        string modelPath = Path.Combine(modelsDir, fileName);

        if (File.Exists(modelPath))
        {
            long size = new FileInfo(modelPath).Length;
            if (size < minBytes)
            {
                string msg = $"O arquivo '{fileName}' parece incompleto/corrompido ({size / (1024.0 * 1024.0):F1} MB). Apague-o e tente novamente.";
                AppLogger.Error("Model", msg);
                throw new InvalidDataException(msg);
            }
            AppLogger.Info("Model", $"Usando modelo local: {modelPath} ({size / (1024.0 * 1024.0):F1} MB)");
        }
        else
        {
            statusProgress?.Report($"Baixando modelo {fileName}... (só na primeira vez)");
            AppLogger.Info("Model", $"Modelo não encontrado em disco. Iniciando download: {fileName} ({ggmlType}, {quant})");
            string tempPath = modelPath + ".downloading";

            try
            {
                await using (var source = await WhisperGgmlDownloader.Default.GetGgmlModelAsync(ggmlType, quant, ct))
                await using (var dest = File.Create(tempPath))
                {
                    await source.CopyToAsync(dest, ct);
                }

                File.Move(tempPath, modelPath, overwrite: true);
                AppLogger.Info("Model", $"Download concluído: {modelPath} ({new FileInfo(modelPath).Length / (1024.0 * 1024.0):F1} MB)");
            }
            catch (Exception ex)
            {
                try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { /* ignore */ }
                AppLogger.Error("Model", $"Falha ao baixar o modelo {fileName}.", ex);
                throw;
            }
        }

        statusProgress?.Report($"Carregando {fileName} na CPU...");
        int threads = Math.Max(2, Environment.ProcessorCount - 2);
        var loadSw = Stopwatch.StartNew();

        AppLogger.Info("Whisper", $"Carregando {fileName} (UseGpu=false, Threads={threads}, ModoIdioma={languageMode}, Prompt={(string.IsNullOrWhiteSpace(vocabularyPrompt) ? "não" : "sim")})");

        WhisperFactory factory;
        try
        {
            factory = WhisperFactory.FromPath(modelPath, new WhisperFactoryOptions { UseGpu = false });
        }
        catch (Exception ex)
        {
            AppLogger.Error("Whisper", "Erro ao carregar runtime nativo ou modelo Whisper.", ex);
            throw;
        }

        WhisperProcessor BuildProcessor(string lang)
        {
            var builder = factory.CreateBuilder()
                .WithLanguage(lang)
                .WithThreads(threads);

            if (!string.IsNullOrWhiteSpace(vocabularyPrompt))
                builder.WithPrompt(vocabularyPrompt.Trim());

            return builder.Build();
        }

        var ptProc = BuildProcessor("pt");
        var enProc = BuildProcessor("en");
        loadSw.Stop();

        AppLogger.Info("Whisper", $"Modelo carregado com sucesso em {loadSw.ElapsedMilliseconds}ms.");
        return new TranscriptionService(factory, ptProc, enProc, languageMode);
    }

    public async Task<TranscriptionResult?> TranscribeAsync(float[] samples, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        double audioSec = samples.Length / (double)AudioChunker.TargetSampleRate;

        string lang = _mode switch
        {
            LanguageMode.Portuguese => "pt",
            LanguageMode.English => "en",
            _ => _ptProcessor.DetectLanguageWithProbability(samples, "pt", "en").language ?? "en"
        };

        var processor = lang == "pt" ? _ptProcessor : _enProcessor;

        var parts = new List<string>();
        await foreach (var segment in processor.ProcessAsync(samples, ct))
        {
            string t = segment.Text.Trim();
            if (!string.IsNullOrWhiteSpace(t) && !IsNoiseArtifact(t))
                parts.Add(t);
        }

        sw.Stop();
        double rtf = sw.ElapsedMilliseconds / (audioSec * 1000.0);

        if (parts.Count == 0)
        {
            AppLogger.Debug("Whisper", $"Sem texto aproveitável | {lang.ToUpperInvariant()} | {audioSec:F1}s -> {sw.ElapsedMilliseconds}ms (RTF {rtf:F2}x)");
            return null;
        }

        string text = string.Join(" ", parts);
        int wordCount = text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;

        // Privacidade: loga apenas metadados, não o conteúdo transcrito da reunião
        AppLogger.Info("Whisper",
            $"OK | {lang.ToUpperInvariant()} | {audioSec:F1}s -> {sw.ElapsedMilliseconds}ms (RTF {rtf:F2}x) | {wordCount} palavras");

        return new TranscriptionResult(text, lang.ToUpperInvariant(), audioSec, sw.ElapsedMilliseconds);
    }

    private static bool IsNoiseArtifact(string text)
    {
        if (text.StartsWith('[') && text.EndsWith(']')) return true;
        if (text.StartsWith('(') && text.EndsWith(')')) return true;
        return text is "." or "..." or "♪" or "🎵";
    }

    public void Dispose()
    {
        _ptProcessor.Dispose();
        _enProcessor.Dispose();
        _factory.Dispose();
        AppLogger.Info("Whisper", "Recursos do Whisper liberados.");
    }
}