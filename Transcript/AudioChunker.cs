using NAudio.CoreAudioApi;
using NAudio.Wave;
using System.Runtime.InteropServices;
using System.Threading.Channels;

namespace Transcript;
public sealed class AudioChunker : IDisposable
{
    public const int TargetSampleRate = 16000;

    private readonly float _rmsThreshold;
    private readonly TimeSpan _silenceToFlush;
    private readonly int _maxSamples;
    private readonly int _minSamples;
    private readonly int _minManualSamples;
    private readonly int _preRollSamples;

    private readonly object _lock = new();
    private readonly List<float> _utterance = new(TargetSampleRate * 8);
    private readonly Queue<float> _preRoll = new();

    private WasapiLoopbackCapture? _capture;
    private System.Threading.Timer? _silenceTimer;
    private Channel<float[]>? _channel;

    private bool _inSpeech;
    private long _lastSpeechTicks;
    private double _resamplePhase;
    private double _resampleSum;
    private int _resampleCount;

    public ChannelReader<float[]> Reader =>
        _channel?.Reader ?? throw new InvalidOperationException("Captura não iniciada.");

    public event Action<float>? LevelChanged;

    public AudioChunker(
        float rmsThreshold = 0.012f,
        double silenceSeconds = 0.65,
        double maxChunkSeconds = 6.5,
        double minChunkSeconds = 0.5)
    {
        _rmsThreshold = rmsThreshold;
        _silenceToFlush = TimeSpan.FromSeconds(silenceSeconds);
        _maxSamples = (int)(TargetSampleRate * maxChunkSeconds);
        _minSamples = (int)(TargetSampleRate * minChunkSeconds);
        _minManualSamples = (int)(TargetSampleRate * 0.25);
        _preRollSamples = (int)(TargetSampleRate * 0.30);
    }

    public void Start()
    {
        Stop();

        _channel = Channel.CreateBounded<float[]>(new BoundedChannelOptions(12)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
            SingleWriter = false
        });

        lock (_lock)
        {
            _utterance.Clear();
            _preRoll.Clear();
            _inSpeech = false;
            _lastSpeechTicks = 0;
            _resamplePhase = 0;
            _resampleSum = 0;
            _resampleCount = 0;
        }

        string deviceName = "Desconhecido";
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            using var device = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            deviceName = device.FriendlyName;
        }
        catch (Exception ex)
        {
            AppLogger.Warn("Audio", $"Não foi possível consultar o nome do dispositivo padrão: {ex.Message}");
        }

        _capture = new WasapiLoopbackCapture();
        var fmt = _capture.WaveFormat;
        AppLogger.Info("Audio",
            $"Iniciando loopback: '{deviceName}' | Formato: {fmt.SampleRate} Hz, {fmt.Channels} ch, {fmt.BitsPerSample}-bit ({fmt.Encoding})");

        _capture.DataAvailable += OnDataAvailable;
        _capture.RecordingStopped += OnRecordingStopped;
        _capture.StartRecording();

        _silenceTimer = new System.Threading.Timer(CheckSilenceFlush, null, 100, 100);
    }

    /// <summary>
    /// Envia imediatamente o áudio acumulado para transcrição, sem esperar pausa ou limite máximo.
    /// </summary>
    public bool FlushNow()
    {
        float[]? toEmit = null;

        lock (_lock)
        {
            if (_utterance.Count >= _minManualSamples)
            {
                toEmit = _utterance.ToArray();
                _utterance.Clear();
                _preRoll.Clear();
                _inSpeech = false;
                AppLogger.Info("Audio", $"Bloco enviado (manual): {toEmit.Length / (double)TargetSampleRate:F2}s");
            }
        }

        if (toEmit is null)
            return false;

        return _channel?.Writer.TryWrite(toEmit) ?? false;
    }

    private void OnRecordingStopped(object? sender, StoppedEventArgs e)
    {
        if (e.Exception is not null)
            AppLogger.Error("Audio", "Captura WASAPI interrompida por erro.", e.Exception);
        else
            AppLogger.Info("Audio", "Captura WASAPI encerrada normalmente.");
    }

    private void OnDataAvailable(object? sender, WaveInEventArgs e)
    {
        try
        {
            if (e.BytesRecorded <= 0 || _capture is null)
                return;

            var fmt = _capture.WaveFormat;
            var resampled = ConvertToMono16k(e.Buffer.AsSpan(0, e.BytesRecorded), fmt);
            if (resampled.Length == 0)
                return;

            float rms = CalculateRms(resampled);
            LevelChanged?.Invoke(Math.Min(1f, rms * 8f));

            long nowTicks = DateTime.UtcNow.Ticks;
            float[]? toEmit = null;

            lock (_lock)
            {
                bool isVoice = rms >= _rmsThreshold;

                if (isVoice)
                {
                    if (!_inSpeech)
                    {
                        _inSpeech = true;
                        _utterance.AddRange(_preRoll);
                        _preRoll.Clear();
                    }
                    _lastSpeechTicks = nowTicks;
                }

                if (_inSpeech)
                {
                    _utterance.AddRange(resampled);

                    bool silenceExceeded = !isVoice &&
                        (nowTicks - _lastSpeechTicks) >= _silenceToFlush.Ticks;
                    bool maxExceeded = _utterance.Count >= _maxSamples;

                    if (silenceExceeded || maxExceeded)
                    {
                        toEmit = ExtractUtteranceLocked(maxExceeded ? "limite-maximo" : "pausa");
                        _inSpeech = maxExceeded && isVoice;
                        if (_inSpeech) _lastSpeechTicks = nowTicks;
                    }
                }
                else
                {
                    foreach (var s in resampled)
                    {
                        _preRoll.Enqueue(s);
                        if (_preRoll.Count > _preRollSamples)
                            _preRoll.Dequeue();
                    }
                }
            }

            if (toEmit is not null)
                _channel?.Writer.TryWrite(toEmit);
        }
        catch (Exception ex)
        {
            AppLogger.Error("Audio", "Erro ao processar buffer de áudio.", ex);
        }
    }

    private void CheckSilenceFlush(object? state)
    {
        try
        {
            float[]? toEmit = null;
            long nowTicks = DateTime.UtcNow.Ticks;

            lock (_lock)
            {
                if (_inSpeech && (nowTicks - _lastSpeechTicks) >= _silenceToFlush.Ticks)
                {
                    toEmit = ExtractUtteranceLocked("timeout-silencio");
                    _inSpeech = false;
                }
            }

            if (toEmit is not null)
                _channel?.Writer.TryWrite(toEmit);
        }
        catch (Exception ex)
        {
            AppLogger.Error("Audio", "Erro no timer de silêncio.", ex);
        }
    }

    private float[]? ExtractUtteranceLocked(string reason)
    {
        if (_utterance.Count < _minSamples)
        {
            _utterance.Clear();
            return null;
        }

        var result = _utterance.ToArray();
        _utterance.Clear();
        AppLogger.Debug("Audio", $"Bloco enviado ({reason}): {result.Length / (double)TargetSampleRate:F2}s");
        return result;
    }

    private float[] ConvertToMono16k(ReadOnlySpan<byte> bytes, WaveFormat fmt)
    {
        int channels = fmt.Channels;
        int bytesPerSample = fmt.BitsPerSample / 8;
        int bytesPerFrame = channels * bytesPerSample;
        if (bytesPerFrame <= 0) return [];

        int frameCount = bytes.Length / bytesPerFrame;
        if (frameCount <= 0) return [];

        bool isFloat = fmt.Encoding == WaveFormatEncoding.IeeeFloat ||
                       (fmt is WaveFormatExtensible ext && ext.SubFormat == new Guid("00000003-0000-0010-8000-00aa00389b71"));

        var output = new List<float>((int)(frameCount * (double)TargetSampleRate / fmt.SampleRate) + 4);
        double step = (double)TargetSampleRate / fmt.SampleRate;

        lock (_lock)
        {
            for (int f = 0; f < frameCount; f++)
            {
                int frameOffset = f * bytesPerFrame;
                double sum = 0;

                if (isFloat && bytesPerSample == 4)
                {
                    var floats = MemoryMarshal.Cast<byte, float>(bytes.Slice(frameOffset, bytesPerFrame));
                    for (int c = 0; c < channels; c++) sum += floats[c];
                }
                else if (bytesPerSample == 2)
                {
                    var shorts = MemoryMarshal.Cast<byte, short>(bytes.Slice(frameOffset, bytesPerFrame));
                    for (int c = 0; c < channels; c++) sum += shorts[c] / 32768.0;
                }
                else
                {
                    continue;
                }

                float mono = (float)(sum / channels);
                _resampleSum += mono;
                _resampleCount++;
                _resamplePhase += step;

                if (_resamplePhase >= 1.0)
                {
                    output.Add((float)(_resampleSum / _resampleCount));
                    _resampleSum = 0;
                    _resampleCount = 0;
                    _resamplePhase -= 1.0;
                }
            }
        }

        return [.. output];
    }

    private static float CalculateRms(float[] samples)
    {
        double sumSq = 0;
        for (int i = 0; i < samples.Length; i++)
            sumSq += samples[i] * samples[i];
        return (float)Math.Sqrt(sumSq / samples.Length);
    }

    public void Stop()
    {
        _silenceTimer?.Dispose();
        _silenceTimer = null;

        if (_capture is not null)
        {
            _capture.DataAvailable -= OnDataAvailable;
            _capture.RecordingStopped -= OnRecordingStopped;
            try { _capture.StopRecording(); } catch (Exception ex) { AppLogger.Warn("Audio", $"Erro ao parar captura: {ex.Message}"); }
            _capture.Dispose();
            _capture = null;
        }

        _channel?.Writer.TryComplete();
    }

    public void Dispose() => Stop();
}