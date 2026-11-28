using System.Runtime.InteropServices;
using System.Text;

namespace VoiceFlow.Diagnostics;

/// <summary>
/// Writes to both the diagnostic window and, in --self-test mode, the console that launched the
/// process, and to a report file. WinExe processes have no console of their own.
/// </summary>
internal sealed class ReportWriter : IDisposable
{
    private readonly StringBuilder _text = new();
    private readonly string _path;
    private StreamWriter? _console;

    public ReportWriter(string name)
    {
        var directory = Path.Combine(FindRepositoryRoot(), "artifacts");
        try
        {
            Directory.CreateDirectory(directory);
        }
        catch
        {
            directory = Path.GetTempPath();
        }

        _path = Path.Combine(directory, $"{name}-{DateTime.Now:yyyyMMdd-HHmmss}.md");
    }

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "VoiceFlow.sln")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        return AppContext.BaseDirectory;
    }

    public string Text => _text.ToString();

    public string ReportPath => _path;

    public void AttachConsole()
    {
        try
        {
            NativeConsole.AttachConsole(-1);
            var stream = new FileStream("CONOUT$", FileMode.Open, FileAccess.Write, FileShare.Write);
            _console = new StreamWriter(stream, Encoding.UTF8) { AutoFlush = true };
        }
        catch
        {
            _console = null;
        }
    }

    public void Line(string message = "")
    {
        _text.AppendLine(message);
        _console?.WriteLine(message);
    }

    public void Section(string title)
    {
        Line();
        Line("## " + title);
        Line();
    }

    public void Item(string status, string name, string detail = "")
    {
        var suffix = string.IsNullOrWhiteSpace(detail) ? string.Empty : " — " + detail;
        Line($"- **{status}** `{name}`{suffix}");
    }

    public void Dispose()
    {
        try
        {
            File.WriteAllText(_path, _text.ToString(), new UTF8Encoding(true));
        }
        catch
        {
            // Reporting is best effort.
        }

        _console?.Dispose();
    }

    private static class NativeConsole
    {
        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool AttachConsole(int processId);
    }
}
