using System.Runtime.InteropServices;
using System.Runtime.Intrinsics.X86;
using System.Text;
using NAudio.CoreAudioApi;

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

    public static EnvironmentReport RunChecks(LanguageMode languageMode, AppSettings settings)
    {
        var items = new List<CheckItem>();
        string? modelFile = settings.GetModelFile(languageMode);

        // 1. Sistema operacional e arquitetura
        bool isWin = RuntimeInformation.IsOSPlatform(OSPlatform.Windows);
        bool isX64 = RuntimeInformation.ProcessArchitecture == Architecture.X64;
        items.Add(new CheckItem(
            "Sistema / Arquitetura",
            isWin && isX64 ? CheckStatus.Ok : CheckStatus.Error,
            $"{RuntimeInformation.OSDescription} | Processo: {RuntimeInformation.ProcessArchitecture} | .NET {Environment.Version}"));

        // 2. CPU e instruções AVX/AVX2/FMA
        int cores = Environment.ProcessorCount;
        int whisperThreads = settings.GetEffectiveThreads();
        bool avx = Avx.IsSupported;
        bool avx2 = Avx2.IsSupported;
        bool fma = Fma.IsSupported;

        var cpuStatus = avx2 && fma ? CheckStatus.Ok
            : avx ? CheckStatus.Warning
            : CheckStatus.Error;

        items.Add(new CheckItem(
            "CPU / Instruções",
            cpuStatus,
            $"{cores} núcleos lógicos ({whisperThreads} threads p/ Whisper) | AVX={avx}, AVX2={avx2}, FMA={fma}"));

        // 3. Memória RAM (total e disponível)
        var (totalGb, availGb) = GetMemoryInfoGb();
        if (totalGb > 0)
        {
            var ramStatus = availGb >= 1.5 ? CheckStatus.Ok
                : availGb >= 0.5 ? CheckStatus.Warning
                : CheckStatus.Error;

            items.Add(new CheckItem(
                "Memória RAM",
                ramStatus,
                $"Livre: {availGb:F1} GB de {totalGb:F1} GB"));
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

        // 6. Pasta models
        items.Add(CheckModelsDirectory());

        // 7. Modelo configurado para o idioma atual
        items.Add(CheckModelFile(languageMode, modelFile));

        // 8. Coerência idioma x modelo .en
        if (languageMode != LanguageMode.English && AppSettings.IsEnglishOnlyModel(modelFile))
        {
            items.Add(new CheckItem(
                "Compatibilidade",
                CheckStatus.Warning,
                $"O modo {languageMode} está usando '{modelFile}' (exclusivo de inglês). Ajuste em Configurações."));
        }

        var report = new EnvironmentReport(items);
        AppLogger.Info("Diagnostico", $"Relatório ({languageMode} | {modelFile ?? "(vazio)"} | MaxChunk={settings.MaxChunkSeconds:F1}s):{Environment.NewLine}{report.ToFormattedText()}");
        return report;
    }

    public static CheckItem CheckModelFile(LanguageMode mode, string? fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
        {
            return new CheckItem(
                $"Modelo ({mode})",
                CheckStatus.Error,
                "Nenhum arquivo .bin selecionado. Coloque um modelo na pasta 'models' e abra Configurações.");
        }

        string path = Path.Combine(ModelsDirectory, fileName);
        if (!File.Exists(path))
        {
            return new CheckItem(
                $"Modelo ({mode})",
                CheckStatus.Error,
                $"Arquivo '{fileName}' não encontrado em {ModelsDirectory}.");
        }

        var fi = new FileInfo(path);
        double sizeMb = fi.Length / (1024.0 * 1024.0);

        // Até o menor modelo (tiny-q5_1) tem ~31 MiB; abaixo de 15 MB indica arquivo inválido/incompleto
        if (fi.Length < 15L * 1024 * 1024)
        {
            return new CheckItem(
                $"Modelo ({mode})",
                CheckStatus.Error,
                $"'{fileName}' parece corrompido ou incompleto ({sizeMb:F1} MB).");
        }

        return new CheckItem(
            $"Modelo ({mode})",
            CheckStatus.Ok,
            $"{fileName} ({sizeMb:F1} MB)");
    }

    private static CheckItem CheckModelsDirectory()
    {
        try
        {
            Directory.CreateDirectory(ModelsDirectory);
            int count = AppSettings.ListAvailableModels().Count;
            return new CheckItem("Pasta models", CheckStatus.Ok, $"{count} arquivo(s) .bin encontrado(s) em {ModelsDirectory}");
        }
        catch (Exception ex)
        {
            return new CheckItem("Pasta models", CheckStatus.Error, $"Erro ao acessar {ModelsDirectory}: {ex.Message}");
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