using System.Text.Json;
using System.Text.Json.Serialization;

namespace Transcript;

public sealed class AppSettings
{
    public string? AutoModelFile { get; set; }
    public string? PtModelFile { get; set; }
    public string? EnModelFile { get; set; }

    /// <summary>0 = automático (núcleos lógicos - 2, mínimo 2).</summary>
    public int CpuThreads { get; set; }

    public double MaxChunkSeconds { get; set; } = 4.5;
    public bool TopMost { get; set; } = true;
    public int OpacityPercent { get; set; } = 95;
    public LanguageMode LastLanguageMode { get; set; } = LanguageMode.AutoPtEn;
    public string VocabularyPrompt { get; set; } = string.Empty;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public static string SettingsPath => Path.Combine(AppContext.BaseDirectory, "settings.json");

    public string? GetModelFile(LanguageMode mode) => mode switch
    {
        LanguageMode.Portuguese => PtModelFile,
        LanguageMode.English => EnModelFile,
        _ => AutoModelFile
    };

    public int GetEffectiveThreads() =>
        CpuThreads > 0
            ? Math.Clamp(CpuThreads, 1, Environment.ProcessorCount)
            : Math.Max(2, Environment.ProcessorCount - 2);

    public static IReadOnlyList<string> ListAvailableModels()
    {
        string dir = EnvironmentChecker.ModelsDirectory;
        if (!Directory.Exists(dir))
            return [];

        return Directory.EnumerateFiles(dir, "*.bin", SearchOption.TopDirectoryOnly)
            .Select(Path.GetFileName)
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
            .ToList()!;
    }

    public static bool IsEnglishOnlyModel(string? fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName)) return false;
        string lower = fileName.ToLowerInvariant();
        return lower.EndsWith(".en.bin", StringComparison.Ordinal) ||
               lower.Contains(".en-", StringComparison.Ordinal);
    }

    public void ApplySmartDefaultsIfNeeded()
    {
        var available = ListAvailableModels();
        if (available.Count == 0) return;

        string? firstMulti = available.FirstOrDefault(f => !IsEnglishOnlyModel(f)) ?? available[0];
        string? firstEn = available.FirstOrDefault(IsEnglishOnlyModel) ?? firstMulti;

        if (string.IsNullOrWhiteSpace(AutoModelFile) || !available.Contains(AutoModelFile, StringComparer.OrdinalIgnoreCase))
            AutoModelFile = firstMulti;

        if (string.IsNullOrWhiteSpace(PtModelFile) || !available.Contains(PtModelFile, StringComparer.OrdinalIgnoreCase))
            PtModelFile = firstMulti;

        if (string.IsNullOrWhiteSpace(EnModelFile) || !available.Contains(EnModelFile, StringComparer.OrdinalIgnoreCase))
            EnModelFile = firstEn;
    }

    public static AppSettings Load()
    {
        AppSettings settings;
        try
        {
            if (File.Exists(SettingsPath))
            {
                string json = File.ReadAllText(SettingsPath);
                settings = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions) ?? new AppSettings();
                AppLogger.Info("Settings", $"Configurações carregadas de {SettingsPath}");
            }
            else
            {
                settings = new AppSettings();
                AppLogger.Info("Settings", "settings.json não encontrado. Usando padrões.");
            }
        }
        catch (Exception ex)
        {
            AppLogger.Error("Settings", "Erro ao ler settings.json. Usando padrões.", ex);
            settings = new AppSettings();
        }

        settings.MaxChunkSeconds = Math.Clamp(settings.MaxChunkSeconds, 2.0, 15.0);
        settings.OpacityPercent = Math.Clamp(settings.OpacityPercent, 60, 100);
        settings.CpuThreads = Math.Clamp(settings.CpuThreads, 0, Environment.ProcessorCount);
        settings.ApplySmartDefaultsIfNeeded();

        return settings;
    }

    public void Save()
    {
        try
        {
            string json = JsonSerializer.Serialize(this, JsonOptions);
            File.WriteAllText(SettingsPath, json);
            AppLogger.Info("Settings",
                $"Salvo | Auto={AutoModelFile ?? "(vazio)"} | PT={PtModelFile ?? "(vazio)"} | EN={EnModelFile ?? "(vazio)"} | Threads={(CpuThreads == 0 ? "Auto" : CpuThreads)} | MaxChunk={MaxChunkSeconds:F1}s");
        }
        catch (Exception ex)
        {
            AppLogger.Error("Settings", "Erro ao salvar settings.json.", ex);
        }
    }
}