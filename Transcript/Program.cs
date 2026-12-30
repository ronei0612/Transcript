namespace Transcript;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);

        Application.ThreadException += (_, e) =>
        {
            AppLogger.Error("GlobalUI", "Exceção não tratada na thread de UI.", e.Exception);
            MessageBox.Show(
                $"Erro inesperado: {e.Exception.Message}\n\nDetalhes salvos em:\n{AppLogger.CurrentLogFile}",
                "Erro",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
        };

        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            AppLogger.Error("GlobalDomain", "Exceção não tratada no domínio.", e.ExceptionObject as Exception);
        };

        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            AppLogger.Error("GlobalTask", "Exceção não observada em Task.", e.Exception);
            e.SetObserved();
        };

        AppLogger.Info("Startup", $"Aplicativo iniciado. BaseDirectory: {AppContext.BaseDirectory}");

        ApplicationConfiguration.Initialize();
        Application.Run(new MainForm());

        AppLogger.Info("Shutdown", "Aplicativo encerrado.");
    }
}
//https://huggingface.co/ggerganov/whisper.cpp/tree/main