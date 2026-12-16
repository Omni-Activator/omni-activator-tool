using System.Diagnostics;

namespace VeronicaUnlocker;

internal static class AppLog
{
    internal static string LogsDirectory => Path.Combine(AppContext.BaseDirectory, "logs");

    internal static void Write(string fileName, string message)
    {
        try
        {
            Directory.CreateDirectory(LogsDirectory);
            File.AppendAllText(Path.Combine(LogsDirectory, fileName),
                DateTimeOffset.Now.ToString("O") + " " + message + Environment.NewLine);
        }
        catch
        {
            // Logging must never interrupt device work.
        }
    }

    internal static void OpenLogsFolder()
    {
        Directory.CreateDirectory(LogsDirectory);
        Process.Start(new ProcessStartInfo
        {
            FileName = LogsDirectory,
            UseShellExecute = true
        });
    }
}
