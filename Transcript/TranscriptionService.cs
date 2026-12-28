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

    public static async Task<TranscriptionService> CreateAsync(
        ModelOption modelOption,
        LanguageMode languageMode,
        string? vocabularyPrompt,
        IProgress<string>? statusProgress = null,
        CancellationToken ct = default)
    {
        string modelsDir = Path.Combine(AppContext.BaseDirectory, "models");
        Directory.CreateDirectory(modelsDir);

        var (ggmlType, quant, fileName) = modelOption switch
        {
            ModelOption.Base => (GgmlType.Base, QuantizationType.NoQuantization, "ggml-base.bin"),
            ModelOption.LargeV3TurboQ5 => (GgmlType.LargeV3Turbo, QuantizationType.Q5_0, "ggml-large-v3-turbo-q5_0.bin"),
            _ => (GgmlType.Small, QuantizationType.NoQuantization, "ggml-small.bin")
        };

        string modelPath = Path.Combine(modelsDir, fileName);

        if (!File.Exists(modelPath))
        {
            statusProgress?.Report($"Baixando modelo {fileName}... (só na primeira vez)");
            string tempPath = modelPath + ".downloading";

            await using (var source = await WhisperGgmlDownloader.Default.GetGgmlModelAsync(ggmlType, quant, ct))
            await using (var dest = File.Create(tempPath))
            {
                await source.CopyToAsync(dest, ct);
            }

            File.Move(tempPath, modelPath, overwrite: true);
        }

        statusProgress?.Report($"Carregando {fileName} na CPU...");

        // Deixa 2 núcleos livres para o Meet/Teams/Zoom não engasgar
        int threads = Math.Max(2, Environment.ProcessorCount - 2);

        var factory = WhisperFactory.FromPath(modelPath, new WhisperFactoryOptions { UseGpu = false });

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

        return new TranscriptionService(factory, ptProc, enProc, languageMode);
    }

    public async Task<TranscriptionResult?> TranscribeAsync(float[] samples, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();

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
        if (parts.Count == 0)
            return null;

        double audioSec = samples.Length / (double)AudioChunker.TargetSampleRate;
        return new TranscriptionResult(string.Join(" ", parts), lang.ToUpperInvariant(), audioSec, sw.ElapsedMilliseconds);
    }

    private static bool IsNoiseArtifact(string text)
    {
        // Filtra marcações comuns do Whisper em trechos de pausa/ruído
        if (text.StartsWith('[') && text.EndsWith(']')) return true;
        if (text.StartsWith('(') && text.EndsWith(')')) return true;
        return text is "." or "..." or "♪" or "🎵";
    }

    public void Dispose()
    {
        _ptProcessor.Dispose();
        _enProcessor.Dispose();
        _factory.Dispose();
    }
}