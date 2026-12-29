using NAudio.CoreAudioApi;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics.X86;
using System.Text;

namespace Transcript;

public enum CheckStatus
{
    Ok,
    Warning,
    Error
}

public sealed record CheckItem(string Name, CheckStatus Status, string Details);

public sealed record EnvironmentReport(IReadOnlyList<CheckItem> Items)
{
    public bool HasErrors => Items.Any(i => i.Status == CheckStatus.Error);
    public bool HasWarnings => Items.Any(i => i.Status == CheckStatus.Warning);

    public string ToFormattedText()
    {
        var sb = new StringBuilder();
        foreach (var item in Items)
        {
            string tag = item.Status switch
            {
                CheckStatus.Ok => "[OK]    ",
                CheckStatus.Warning => "[AVISO] ",
                _ => "[ERRO]  "
            };
            sb.AppendLine($"{tag}{item.Name}: {item.Details}");
        }
        return sb.ToString().TrimEnd();
    }
}

public static class EnvironmentChecker
{
    public static string ModelsDirectory => Path.Combine(AppContext.BaseDirectory, "models");

    public static EnvironmentReport RunChecks(ModelOption selectedModel, bool checkNetworkIfModelMissing = false)
    {
        var items = new List<CheckItem>();

        // 1. Sistema operacional e arquitetura
        bool isWin = RuntimeInformation.IsOSPlatform(OSPlatform.Windows);
        bool isX64 = RuntimeInformation.ProcessArchitecture == Architecture.X64;
        items.Add(new CheckItem(
            "Sistema / Arquitetura",
            isWin && isX64 ? CheckStatus.Ok : CheckStatus.Error,
            $"{RuntimeInformation.OSDescription} | Processo: {RuntimeInformation.ProcessArchitecture} | .NET {Environment.Version}"));

        // 2. CPU e instruções AVX/AVX2/FMA
        int cores = Environment.ProcessorCount;
        int whisperThreads = Math.Max(2, cores - 2);
        bool avx = Avx.IsSupported;
        bool avx2 = Avx2.IsSupported;
        bool fma = Fma.IsSupported;

        var cpuStatus = avx2 && fma ? CheckStatus.Ok
            : avx ? CheckStatus.Warning
            : CheckStatus.Error;

        items.Add(new CheckItem(
            "CPU / Instruções",
            cpuStatus,
            $"{cores} núcleos lógicos ({whisperThreads} p/ Whisper) | AVX={avx}, AVX2={avx2}, FMA={fma}"));

        // 3. Memória RAM (total e disponível)
        var (totalGb, availGb) = GetMemoryInfoGb();
        double minRecGb = selectedModel == ModelOption.LargeV3TurboQ5 ? 2.0 : 1.0;

        if (totalGb > 0)
        {
            var ramStatus = availGb >= minRecGb ? CheckStatus.Ok
                : availGb >= 0.5 ? CheckStatus.Warning
                : CheckStatus.Error;

            items.Add(new CheckItem(
                "Memória RAM",
                ramStatus,
                $"Livre: {availGb:F1} GB de {totalGb:F1} GB (mín. recomendado p/ modelo: {minRecGb:F1} GB)"));
        }
        else
        {
            items.Add(new CheckItem("Memória RAM", CheckStatus.Warning, "Não foi possível ler a memória disponível."));
        }

        // 4. Visual C++ Redistributable 2022 (x64)
        string[] vcDlls = ["vcruntime140.dll", "vcruntime140_1.dll", "msvcp140.dll"];
        var missingDlls = vcDlls.Where(dll => !CanLoadLibrary(dll)).ToList();

        items.Add(missingDlls.Count == 0
            ? new CheckItem("Visual C++ x64", CheckStatus.Ok, "DLLs encontradas (vcruntime140, vcruntime140_1, msvcp140).")
            : new CheckItem("Visual C++ x64", CheckStatus.Error,
                $"Faltando: {string.Join(", ", missingDlls)}. Instale o Visual C++ Redistributable 2022 (x64)."));

        // 5. Dispositivo de áudio de saída (necessário para Loopback)
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            using var device = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            var fmt = device.AudioClient.MixFormat;
            items.Add(new CheckItem(
                "Áudio de saída",
                CheckStatus.Ok,
                $"{device.FriendlyName} ({fmt.SampleRate} Hz, {fmt.Channels} ch, {fmt.BitsPerSample}-bit)"));
        }
        catch (Exception ex)
        {
            items.Add(new CheckItem(
                "Áudio de saída",
                CheckStatus.Error,
                $"Nenhum dispositivo de saída ativo encontrado ({ex.Message})."));
        }

        // 6. Permissão de escrita na pasta models
        items.Add(CheckModelsDirectoryWritable());

        // 7. Arquivo do modelo selecionado
        var modelCheck = CheckModelFile(selectedModel);
        items.Add(modelCheck);

        // 8. Rede (opcional, só se o modelo ainda não existir localmente)
        if (checkNetworkIfModelMissing && modelCheck.Status != CheckStatus.Ok)
        {
            items.Add(CheckHuggingFaceReachability());
        }

        var report = new EnvironmentReport(items);
        AppLogger.Info("Diagnostico", $"Relatório ({selectedModel}):{Environment.NewLine}{report.ToFormattedText()}");
        return report;
    }

    public static CheckItem CheckModelFile(ModelOption modelOption)
    {
        var (_, _, fileName, minBytes) = TranscriptionService.GetModelMetadata(modelOption);
        string path = Path.Combine(ModelsDirectory, fileName);

        if (!File.Exists(path))
        {
            return new CheckItem(
                "Modelo local",
                CheckStatus.Warning,
                $"Não encontrado em {path}. Será tentado o download automático ao iniciar.");
        }

        var fi = new FileInfo(path);
        double sizeMb = fi.Length / (1024.0 * 1024.0);

        if (fi.Length < minBytes)
        {
            return new CheckItem(
                "Modelo local",
                CheckStatus.Error,
                $"{fileName} parece corrompido ou incompleto ({sizeMb:F1} MB). Apague e baixe novamente.");
        }

        return new CheckItem(
            "Modelo local",
            CheckStatus.Ok,
            $"{fileName} encontrado ({sizeMb:F0} MB) em {ModelsDirectory}");
    }

    private static CheckItem CheckModelsDirectoryWritable()
    {
        try
        {
            Directory.CreateDirectory(ModelsDirectory);
            string probe = Path.Combine(ModelsDirectory, $".write-test-{Guid.NewGuid():N}");
            File.WriteAllText(probe, "ok");
            File.Delete(probe);
            return new CheckItem("Pasta models", CheckStatus.Ok, $"Leitura e escrita OK ({ModelsDirectory}).");
        }
        catch (Exception ex)
        {
            return new CheckItem("Pasta models", CheckStatus.Error, $"Sem permissão em {ModelsDirectory}: {ex.Message}");
        }
    }

    private static CheckItem CheckHuggingFaceReachability()
    {
        const string probeUrl = "https://huggingface.co";
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("LegendaEntrevista/1.0");
            using var req = new HttpRequestMessage(HttpMethod.Head, probeUrl);
            using var resp = http.Send(req);

            return resp.IsSuccessStatusCode
                ? new CheckItem("Rede (Hugging Face)", CheckStatus.Ok, $"Acessível (HTTP {(int)resp.StatusCode}).")
                : new CheckItem("Rede (Hugging Face)", CheckStatus.Warning,
                    $"Servidor respondeu HTTP {(int)resp.StatusCode} ({resp.ReasonPhrase}). Se falhar o download, baixe manualmente.");
        }
        catch (Exception ex)
        {
            return new CheckItem("Rede (Hugging Face)", CheckStatus.Warning,
                $"Não acessível ({ex.Message}). Use o modelo baixado manualmente em 'models'.");
        }
    }

    private static bool CanLoadLibrary(string dllName)
    {
        if (NativeLibrary.TryLoad(dllName, out IntPtr handle))
        {
            NativeLibrary.Free(handle);
            return true;
        }
        return false;
    }

    private static (double TotalGb, double AvailGb) GetMemoryInfoGb()
    {
        var mem = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        if (!GlobalMemoryStatusEx(ref mem))
            return (0, 0);

        const double bytesPerGb = 1024.0 * 1024.0 * 1024.0;
        return (mem.ullTotalPhys / bytesPerGb, mem.ullAvailPhys / bytesPerGb);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct MEMORYSTATUSEX
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);
}
