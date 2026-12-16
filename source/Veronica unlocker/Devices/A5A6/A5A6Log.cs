using System;
using System.IO;
using System.Text;

namespace VeronicaUnlocker.Devices.A5A6;

/// <summary>
/// Dedicated log for the A5/A6 workspace. It never writes into the existing
/// sequence or device-detection logs.
/// </summary>
internal static class A5A6Log
{
    private static readonly object Sync = new();

    internal static string LogPath => Path.Combine(
        AppDomain.CurrentDomain.BaseDirectory, "logs", "a5-activation.log");

    internal static void BeginRun(string title)
    {
        Write(Environment.NewLine + "=== " + title + " | " +
              DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss zzz") + " ===");
    }

    internal static void Write(string message)
    {
        try
        {
            lock (Sync)
            {
                string path = LogPath;
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.AppendAllText(path,
                    DateTimeOffset.Now.ToString("O") + " " + message + Environment.NewLine,
                    new UTF8Encoding(false));
            }
        }
        catch
        {
            // Logging must never stop an activation attempt.
        }
    }
}
