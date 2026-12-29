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
    private readonly SemaphoreSlim _nativeLock = new(1, 1);
    private volatile bool _disposed;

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
        if (_disposed || ct.IsCancellationRequested)
            return null;

        await _nativeLock.WaitAsync(ct);
        try
        {
            if (_disposed || ct.IsCancellationRequested)
                return null;

            var totalSw = Stopwatch.StartNew();
            double audioSec = samples.Length / (double)AudioChunker.TargetSampleRate;

            string lang;
            if (_mode == LanguageMode.Portuguese)
            {
                lang = "pt";
            }
            else if (_mode == LanguageMode.English)
            {
                lang = "en";
            }
            else
            {
                AppLogger.Debug("Whisper", $"Detectando idioma (PT/EN) para {audioSec:F2}s...");
                var detectSw = Stopwatch.StartNew();
                var (detected, prob) = _ptProcessor.DetectLanguageWithProbability(samples, "pt", "en");
                detectSw.Stop();
                lang = string.IsNullOrWhiteSpace(detected) ? "en" : detected;
                AppLogger.Debug("Whisper", $"Idioma detectado: {lang.ToUpperInvariant()} ({prob:P0}) em {detectSw.ElapsedMilliseconds}ms");
            }

            if (_disposed || ct.IsCancellationRequested)
                return null;

            AppLogger.Debug("Whisper", $"Iniciando transcrição ({lang.ToUpperInvariant()}) de {audioSec:F2}s...");
            var procSw = Stopwatch.StartNew();
            var processor = lang == "pt" ? _ptProcessor : _enProcessor;

            var parts = new List<string>();
            await foreach (var segment in processor.ProcessAsync(samples, ct))
            {
                string t = segment.Text.Trim();
                if (!string.IsNullOrWhiteSpace(t) && !IsNoiseArtifact(t))
                    parts.Add(t);
            }

            procSw.Stop();
            totalSw.Stop();

            double rtf = totalSw.ElapsedMilliseconds / (audioSec * 1000.0);

            if (parts.Count == 0)
            {
                AppLogger.Info("Whisper",
                    $"Sem texto aproveitável | {lang.ToUpperInvariant()} | {audioSec:F1}s -> proc {procSw.ElapsedMilliseconds}ms / total {totalSw.ElapsedMilliseconds}ms (RTF {rtf:F2}x)");
                return null;
            }

            string text = string.Join(" ", parts);
            int wordCount = text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;

            AppLogger.Info("Whisper",
                $"OK | {lang.ToUpperInvariant()} | {audioSec:F1}s -> proc {procSw.ElapsedMilliseconds}ms / total {totalSw.ElapsedMilliseconds}ms (RTF {rtf:F2}x) | {wordCount} palavras");

            return new TranscriptionResult(text, lang.ToUpperInvariant(), audioSec, totalSw.ElapsedMilliseconds);
        }
        finally
        {
            _nativeLock.Release();
        }
    }

    private static bool IsNoiseArtifact(string text)
    {
        if (text.StartsWith('[') && text.EndsWith(']')) return true;
        if (text.StartsWith('(') && text.EndsWith(')')) return true;
        return text is "." or "..." or "♪" or "🎵";
    }

    public void Dispose()
    {
        _nativeLock.Wait();
        try
        {
            if (_disposed) return;
            _disposed = true;

            _ptProcessor.Dispose();
            _enProcessor.Dispose();
            _factory.Dispose();
            AppLogger.Info("Whisper", "Recursos do Whisper liberados com segurança.");
        }
        finally
        {
            _nativeLock.Release();
        }
    }
}