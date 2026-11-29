using System.Diagnostics;

namespace Winfin.Core;

/// <summary>Tiny rolling file log in %LOCALAPPDATA%\Winfin\logs (helps diagnose playback issues).</summary>
public static class Log
{
    private static readonly Lock Gate = new();
    private static readonly string Dir = Path.Combine(SettingsService.DataDirectory, "logs");
    private static readonly string FilePath = Path.Combine(Dir, $"winfin-{DateTime.Now:yyyyMMdd}.log");

    static Log()
    {
        try
        {
            Directory.CreateDirectory(Dir);
            foreach (var f in new DirectoryInfo(Dir).GetFiles("*.log").Where(f => f.LastWriteTime < DateTime.Now.AddDays(-7))) f.Delete();
        }
        catch { }
    }

    public static string Directory_ => Dir;

    public static void Info(string message) => Write("INFO", message);
    public static void Warn(string message) => Write("WARN", message);
    public static void Error(string message, Exception? e = null) => Write("ERROR", e == null ? message : $"{message}: {e}");

    private static void Write(string level, string message)
    {
        var line = $"{DateTime.Now:HH:mm:ss.fff} [{level}] {message}";
        Debug.WriteLine(line);
        lock (Gate)
        {
            try { File.AppendAllText(FilePath, line + Environment.NewLine); } catch { }
        }
    }
}
