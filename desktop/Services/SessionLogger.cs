using System;
using System.IO;
using System.Text;

namespace WnacgMangaApp.Services;

public sealed class SessionLogger
{
    private const long MaxLogBytes = 1024 * 1024;
    private readonly object _lock = new();
    private readonly string _logPath;
    private readonly string _prevLogPath;

    public SessionLogger(string? logDirectory = null)
    {
        var dir = string.IsNullOrWhiteSpace(logDirectory)
            ? ConfigService.ResolveDataDirectory()
            : logDirectory;
        _logPath = Path.Combine(dir, "wnacg-session.log");
        _prevLogPath = Path.Combine(dir, "wnacg-session.prev.log");
    }

    public string LogPath => _logPath;

    public void Log(string category, string message)
    {
        var line = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] [{category}] {message}{Environment.NewLine}";
        lock (_lock)
        {
            try
            {
                var dir = Path.GetDirectoryName(_logPath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

                if (File.Exists(_logPath) && new FileInfo(_logPath).Length >= MaxLogBytes)
                {
                    File.Move(_logPath, _prevLogPath, overwrite: true);
                }

                File.AppendAllText(_logPath, line, new UTF8Encoding(false));
            }
            catch
            {
                // Ignore logging IO errors
            }
        }
    }

    public string ReadTail(int maxChars = 12000)
    {
        lock (_lock)
        {
            try
            {
                if (!File.Exists(_logPath)) return "暂无运行日志。";
                var text = File.ReadAllText(_logPath, Encoding.UTF8);
                if (text.Length <= maxChars) return text;
                return "...(已截断早期日志)\n" + text[^maxChars..];
            }
            catch
            {
                return "读取日志失败。";
            }
        }
    }
}
