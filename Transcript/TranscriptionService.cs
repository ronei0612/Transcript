using System.Diagnostics;
using Whisper.net;
using Whisper.net.Ggml;

namespace Transcript;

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
    private readonly WhisperProcessor _processor;
    private readonly LanguageMode _mode;
    private readonly SemaphoreSlim _nativeLock = new(1, 1);
    private volatile bool _disposed;

    private TranscriptionService(
        WhisperFactory factory,
        WhisperProcessor processor,
        LanguageMode mode)
    {
        _factory = factory;
        _processor = processor;
        _mode = mode;
    }

    public static Task<TranscriptionService> CreateAsync(
        LanguageMode languageMode,
        string modelFileName,
        int threads,
        string? vocabularyPrompt,
        IProgress<string>? statusProgress = null,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        if (string.IsNullOrWhiteSpace(modelFileName))
            throw new FileNotFoundException("Nenhum modelo .bin configurado para este idioma. Abra Configurações.");

        string modelPath = Path.Combine(EnvironmentChecker.ModelsDirectory, modelFileName);
        if (!File.Exists(modelPath))
            throw new FileNotFoundException($"Modelo não encontrado: {modelPath}", modelPath);

        long size = new FileInfo(modelPath).Length;
        if (size < 15L * 1024 * 1024)
            throw new InvalidDataException($"O arquivo '{modelFileName}' parece corrompido ou incompleto ({size / (1024.0 * 1024.0):F1} MB).");

        statusProgress?.Report($"Carregando {modelFileName} na CPU ({threads} threads)...");

        string whisperLang = languageMode switch
        {
            LanguageMode.Portuguese => "pt",
            LanguageMode.English => "en",
            _ => "auto"
        };

        AppLogger.Info("Whisper",
            $"Carregando {modelFileName} ({size / (1024.0 * 1024.0):F1} MB) | UseGpu=false | Threads={threads} | Lang={whisperLang} | Prompt={(string.IsNullOrWhiteSpace(vocabularyPrompt) ? "não" : "sim")}");

        var loadSw = Stopwatch.StartNew();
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

        var builder = factory.CreateBuilder()
            .WithLanguage(whisperLang)
            .WithThreads(threads)
            .WithSingleSegment();

        if (!string.IsNullOrWhiteSpace(vocabularyPrompt))
            builder.WithPrompt(vocabularyPrompt.Trim());

        var processor = builder.Build();
        loadSw.Stop();

        AppLogger.Info("Whisper", $"Modelo carregado com sucesso em {loadSw.ElapsedMilliseconds}ms.");
        return Task.FromResult(new TranscriptionService(factory, processor, languageMode));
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

            var sw = Stopwatch.StartNew();
            double audioSec = samples.Length / (double)AudioChunker.TargetSampleRate;

            string defaultLang = _mode switch
            {
                LanguageMode.Portuguese => "PT",
                LanguageMode.English => "EN",
                _ => "AUTO"
            };

            AppLogger.Debug("Whisper", $"Transcrevendo ({defaultLang}) {audioSec:F2}s...");

            string detectedLang = defaultLang;
            var parts = new List<string>();

            await foreach (var segment in _processor.ProcessAsync(samples, ct))
            {
                if (_mode == LanguageMode.AutoPtEn && !string.IsNullOrWhiteSpace(segment.Language))
                    detectedLang = segment.Language.ToUpperInvariant();

                string t = segment.Text.Trim();
                if (!string.IsNullOrWhiteSpace(t) && !IsNoiseArtifact(t))
                    parts.Add(t);
            }

            sw.Stop();
            double rtf = sw.ElapsedMilliseconds / (audioSec * 1000.0);

            if (parts.Count == 0)
            {
                AppLogger.Info("Whisper",
                    $"Sem texto aproveitável | {detectedLang} | {audioSec:F1}s -> {sw.ElapsedMilliseconds}ms (RTF {rtf:F2}x)");
                return null;
            }

            string text = string.Join(" ", parts);
            int wordCount = text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;

            // Privacidade: não registra o conteúdo da conversa no log técnico
            AppLogger.Info("Whisper",
                $"OK | {detectedLang} | {audioSec:F1}s -> {sw.ElapsedMilliseconds}ms (RTF {rtf:F2}x) | {wordCount} palavras");

            return new TranscriptionResult(text, detectedLang, audioSec, sw.ElapsedMilliseconds);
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

            _processor.Dispose();
            _factory.Dispose();
            AppLogger.Info("Whisper", "Recursos do Whisper liberados com segurança.");
        }
        finally
        {
            _nativeLock.Release();
        }
    }
}