using System.IO;

namespace MyLens.Services;

public static class AppLogger
{
    private static readonly object Sync = new();
    private static readonly string LogDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "MyLens", "logs");

    public static string LogFilePath { get; private set; } = Path.Combine(LogDir, "mylens.log");

    static AppLogger()
    {
        Directory.CreateDirectory(LogDir);
    }

    public static void SetLogPath(string path)
    {
        string? dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        lock (Sync)
        {
            LogFilePath = path;
        }
    }

    public static void Info(string message)
    {
        string line = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] [INFO] {message}";
        WriteLine(line);
    }

    public static void Warn(string message)
    {
        string line = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] [WARN] {message}";
        WriteLine(line);
    }

    public static void Error(string message, Exception? ex = null)
    {
        string line = ex is null
            ? $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] [ERROR] {message}"
            : $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] [ERROR] {message} :: {ex}";
        WriteLine(line);
    }

    public static void Timing(string metricName, double elapsedMs, string? extra = null)
    {
        string suffix = string.IsNullOrWhiteSpace(extra) ? "" : $" | {extra}";
        string line = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] [METRIC] {metricName}={elapsedMs:F1}ms{suffix}";
        WriteLine(line);
    }

    private static void WriteLine(string line)
    {
        lock (Sync)
        {
            File.AppendAllText(LogFilePath, line + Environment.NewLine);
        }
    }
}
