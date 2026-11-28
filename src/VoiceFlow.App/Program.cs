using System.Text;
using VoiceFlow.App.UI;
using VoiceFlow.Windows;

namespace VoiceFlow.App;

internal static class Program
{
    private static Mutex? _instanceMutex;

    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Contains("--preview-indicator", StringComparer.OrdinalIgnoreCase))
        {
            return UI.IndicatorPreview.Run();
        }

        _instanceMutex = new Mutex(true, @"Local\VoiceFlow.SingleInstance", out var isFirstInstance);
        if (!isFirstInstance)
        {
            MessageBox.Show(
                "VoiceFlow is already running. Look for the microphone icon in the notification area.",
                "VoiceFlow",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
            return 0;
        }

        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.SetColorMode(SystemColorMode.Dark);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);

        Application.ThreadException += (_, eventArgs) => ReportCrash(eventArgs.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, eventArgs) =>
            ReportCrash(eventArgs.ExceptionObject as Exception);

        AppPaths.EnsureCreated();

        using var host = new AppHost();
        host.Start();
        Application.Run(host);

        GC.KeepAlive(_instanceMutex);
        return 0;
    }

    private static void ReportCrash(Exception? exception)
    {
        try
        {
            var message = new StringBuilder()
                .AppendLine($"[{DateTimeOffset.Now:O}] Unhandled exception")
                .AppendLine(exception?.ToString() ?? "Unknown exception")
                .ToString();

            Directory.CreateDirectory(AppPaths.LogDirectory);
            File.AppendAllText(Path.Combine(AppPaths.LogDirectory, "crash.log"), message, Encoding.UTF8);
        }
        catch
        {
            // Crash reporting is best effort.
        }

        MessageBox.Show(
            "VoiceFlow hit an unexpected problem. The details were written to the log folder.\n\n" +
            (exception?.Message ?? "Unknown error"),
            "VoiceFlow",
            MessageBoxButtons.OK,
            MessageBoxIcon.Error);
    }
}
