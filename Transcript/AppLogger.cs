using System.Diagnostics;
using System.Text;

namespace Transcript;

public enum LogLevel
{
    Debug,
    Info,
    Warn,
    Error
}

public static class AppLogger
{
    private static readonly object WriteLock = new();
    private static readonly string LogsDir = Path.Combine(AppContext.BaseDirectory, "logs");

    public static string CurrentLogDirectory => LogsDir;

    public static string CurrentLogFile =>
        Path.Combine(LogsDir, $"app-{DateTime.Now:yyyy-MM-dd}.log");

    public static void Debug(string category, string message) => Write(LogLevel.Debug, category, message);
    public static void Info(string category, string message) => Write(LogLevel.Info, category, message);
    public static void Warn(string category, string message) => Write(LogLevel.Warn, category, message);

    public static void Error(string category, string message, Exception? ex = null)
    {
        if (ex is null)
        {
            Write(LogLevel.Error, category, message);
            return;
        }

        var sb = new StringBuilder();
        sb.AppendLine(message);
        AppendException(sb, ex, 0);
        Write(LogLevel.Error, category, sb.ToString().TrimEnd());
    }

    private static void Write(LogLevel level, string category, string message)
    {
        try
        {
            string line =
                $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] [{level.ToString().ToUpperInvariant(),-5}] [{category}] {message}{Environment.NewLine}";

            lock (WriteLock)
            {
                Directory.CreateDirectory(LogsDir);
                File.AppendAllText(CurrentLogFile, line, Encoding.UTF8);
            }
        }
        catch
        {
            // Evita que erro de escrita de log derrube o aplicativo
        }
    }

    private static void AppendException(StringBuilder sb, Exception ex, int depth)
    {
        string indent = new(' ', depth * 2);
        sb.AppendLine($"{indent}Tipo: {ex.GetType().FullName}");
        sb.AppendLine($"{indent}Mensagem: {ex.Message}");

        if (ex is HttpRequestException httpEx)
            sb.AppendLine($"{indent}HTTP Status: {httpEx.StatusCode?.ToString() ?? "N/A"} | Error: {httpEx.HttpRequestError}");

        if (!string.IsNullOrWhiteSpace(ex.StackTrace))
            sb.AppendLine($"{indent}StackTrace: {ex.StackTrace}");

        if (ex.InnerException is not null)
        {
            sb.AppendLine($"{indent}--- InnerException ---");
            AppendException(sb, ex.InnerException, depth + 1);
        }
    }

    public static void OpenCurrentLogOrFolder()
    {
        Directory.CreateDirectory(LogsDir);
        string target = File.Exists(CurrentLogFile) ? CurrentLogFile : LogsDir;

        Process.Start(new ProcessStartInfo
        {
            FileName = target,
            UseShellExecute = true
        });
    }
}