using System.IO;

namespace DriftLight.Services;

/// <summary>轻量诊断日志：%LOCALAPPDATA%\DriftLight\island_trace.log（每次启动覆盖，超过 2MB 停止写入）。</summary>
public static class IslandTrace
{
    private static readonly object Gate = new();
    private static readonly string PathName = System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DriftLight", "island_trace.log");
    private static bool _init;
    private static long _bytes;

    public static void Log(string msg)
    {
        try
        {
            lock (Gate)
            {
                if (!_init)
                {
                    Directory.CreateDirectory(System.IO.Path.GetDirectoryName(PathName)!);
                    File.WriteAllText(PathName, string.Empty);
                    _init = true;
                }
                if (_bytes > 2_000_000) return;
                var line = $"[{DateTime.Now:HH:mm:ss.fff}] {msg}{Environment.NewLine}";
                _bytes += line.Length;
                File.AppendAllText(PathName, line);
            }
        }
        catch { }
    }
}
