using System.Text;

namespace TorrentWatch;

/// <summary>Минимальный файловый лог с ротацией (1 МБ, одна старая копия).</summary>
public static class Log
{
    private static readonly object Gate = new();
    private static string? _path;

    public static string LogDir => Path.Combine(ConfigStore.ConfigDir, "logs");

    public static string LogPath => _path ??= Path.Combine(LogDir, "app.log");

    public static void Info(string message) => Write("INFO", message);

    public static void Warn(string message) => Write("WARN", message);

    public static void Error(string message, Exception? ex = null) =>
        Write("ERROR", ex is null ? message : $"{message}: {ex.GetType().Name}: {ex.Message}");

    private static void Write(string level, string message)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(LogDir);
                var path = LogPath;
                var fi = new FileInfo(path);
                if (fi.Exists && fi.Length > 1024 * 1024)
                {
                    var old = path + ".old";
                    File.Copy(path, old, overwrite: true);
                    using (var fs = new FileStream(path, FileMode.Truncate, FileAccess.Write, FileShare.ReadWrite)) { }
                }
                var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{level}] {message}{Environment.NewLine}";
                File.AppendAllText(path, line, Encoding.UTF8);
            }
        }
        catch
        {
            // Лог не должен ронять приложение.
        }
    }
}
