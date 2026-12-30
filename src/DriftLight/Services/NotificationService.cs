using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Media.Imaging;
using System.Xml.Linq;
using Microsoft.Win32;
using Windows.UI.Notifications;
using Windows.UI.Notifications.Management;

namespace DriftLight.Services;

public sealed class IslandNotificationItem
{
    public uint Id { get; init; }
    public string AppName { get; init; } = string.Empty;
    public string AppUserModelId { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public string Body { get; init; } = string.Empty;
    public BitmapImage? AppIcon { get; init; }
    public bool IsDemo { get; init; }
}

public sealed class NotificationService : IDisposable
{
    private const string NotifSettingsRegPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Notifications\Settings";
    private const int SQLITE_OK = 0;
    private const int SQLITE_ROW = 100;
    private const int SQLITE_OPEN_READONLY = 0x00000001;
    private const int SQLITE_OPEN_URI = 0x00000040;

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_open_v2(
        [MarshalAs(UnmanagedType.LPUTF8Str)] string filename,
        out IntPtr ppDb,
        int flags,
        IntPtr zVfs);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_close(IntPtr db);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_busy_timeout(IntPtr db, int ms);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_prepare_v2(
        IntPtr db,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string zSql,
        int nByte,
        out IntPtr ppStmt,
        IntPtr pzTail);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_bind_int64(IntPtr stmt, int index, long value);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_step(IntPtr stmt);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_finalize(IntPtr stmt);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern long sqlite3_column_int64(IntPtr stmt, int iCol);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr sqlite3_column_text(IntPtr stmt, int iCol);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_column_bytes(IntPtr stmt, int iCol);

    private UserNotificationListener? _listener;
    private FileSystemWatcher? _dbWatcher;
    private System.Threading.Timer? _dbPollTimer;
    private string? _wpnDbPath;
    private long _lastDbId;
    private int _dbPollInProgress;

    private readonly HashSet<uint> _seenIds = [];
    private readonly object _seenLock = new();
    private readonly SemaphoreSlim _pollGate = new(1, 1);
    private readonly List<(string SubKey, bool HadValue, int OldValue)> _bannerBackups = [];
    private bool _bannersMuted;
    private bool _disposed;

    public event Action<IslandNotificationItem>? NotificationReceived;
    public event Action? StatusChanged;
    public bool IsListening { get; private set; }
    public string StatusText { get; private set; } = "未初始化";
    public string GuidanceText { get; private set; } = string.Empty;

    public async Task InitializeAsync(bool suppressBanners)
    {
        ApplyBannerSuppression(suppressBanners);

        // 1. Try native WinRT UserNotificationListener first (works if MSIX / Sparse Packaged)
        try
        {
            _listener = UserNotificationListener.Current;
            var access = _listener.GetAccessStatus();
            if (access == UserNotificationListenerAccessStatus.Unspecified)
            {
                access = await _listener.RequestAccessAsync();
            }

            if (access == UserNotificationListenerAccessStatus.Allowed)
            {
                await PollNotificationsAsync(emitNew: false);
                _listener.NotificationChanged -= OnNotificationChanged;
                _listener.NotificationChanged += OnNotificationChanged;
                IsListening = true;
                StatusText = "已连接 Windows 系统通知 (WinRT)";
                GuidanceText = string.Empty;
                StatusChanged?.Invoke();
                return;
            }
        }
        catch (Exception ex)
        {
            // Expected 0x80070490 on unpackaged Win32 .exe; seamlessly fall back to wpndatabase.db watcher
            if (ex.HResult != unchecked((int)0x80070490))
            {
                LogError($"WinRT UserNotificationListener fallback: {ex.GetType().Name} (0x{ex.HResult:X8}) {ex.Message}");
            }
        }

        // 2. Zero-dependency unpackaged fallback: watch Windows local wpndatabase.db via built-in winsqlite3.dll
        if (TryStartWpnDatabaseWatcher())
        {
            IsListening = true;
            StatusText = "已连接 Windows 系统通知（免打包直连引擎）";
            GuidanceText = string.Empty;
            StatusChanged?.Invoke();
            return;
        }

        IsListening = false;
        StatusText = "无法连接 Windows 通知数据库";
        GuidanceText =
            "排查步骤：\n" +
            "1. 点击下方「通知隐私权限」，确认已开启「通知访问权限」。\n" +
            "2. 点击「系统通知设置」，确认 Windows 通知总开关已开启，且未开启勿扰模式。\n" +
            "3. 设置完成后点击「重新检测」即可生效。";
        StatusChanged?.Invoke();
    }

    private bool TryStartWpnDatabaseWatcher()
    {
        try
        {
            var dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Microsoft", "Windows", "Notifications");
            var dbPath = Path.Combine(dir, "wpndatabase.db");
            if (!File.Exists(dbPath)) return false;

            _wpnDbPath = dbPath;
            _lastDbId = QueryMaxToastId(dbPath);
            if (_lastDbId < 0) return false;

            StopWpnDatabaseWatcher();

            _dbWatcher = new FileSystemWatcher(dir, "wpndatabase.db*")
            {
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size,
                IncludeSubdirectories = false,
                EnableRaisingEvents = true
            };
            _dbWatcher.Changed += OnWpnDbFileChanged;

            // Lightweight fallback poll every 1.2s in case WAL writes coalesce
            _dbPollTimer = new System.Threading.Timer(_ => PollWpnDatabase(), null, 1200, 1200);
            return true;
        }
        catch (Exception ex)
        {
            LogError($"WPN database watcher init failed: {ex.GetType().Name} {ex.Message}");
            return false;
        }
    }

    private void StopWpnDatabaseWatcher()
    {
        if (_dbWatcher is not null)
        {
            try
            {
                _dbWatcher.EnableRaisingEvents = false;
                _dbWatcher.Changed -= OnWpnDbFileChanged;
                _dbWatcher.Dispose();
            }
            catch { }
            _dbWatcher = null;
        }

        if (_dbPollTimer is not null)
        {
            try { _dbPollTimer.Dispose(); } catch { }
            _dbPollTimer = null;
        }
    }

    private void OnWpnDbFileChanged(object sender, FileSystemEventArgs e)
    {
        if (_disposed) return;
        _ = Task.Delay(120).ContinueWith(_ => PollWpnDatabase());
    }

    private long QueryMaxToastId(string dbPath)
    {
        IntPtr db = IntPtr.Zero;
        IntPtr stmt = IntPtr.Zero;
        try
        {
            if (sqlite3_open_v2(ToReadOnlyUri(dbPath), out db, SQLITE_OPEN_READONLY | SQLITE_OPEN_URI, IntPtr.Zero) != SQLITE_OK)
                return -1;
            sqlite3_busy_timeout(db, 300);

            const string sql = "SELECT COALESCE(MAX(Id), 0) FROM Notification WHERE Type = 'toast'";
            if (sqlite3_prepare_v2(db, sql, -1, out stmt, IntPtr.Zero) != SQLITE_OK)
                return -1;

            if (sqlite3_step(stmt) == SQLITE_ROW)
                return sqlite3_column_int64(stmt, 0);
            return 0;
        }
        catch
        {
            return -1;
        }
        finally
        {
            if (stmt != IntPtr.Zero) sqlite3_finalize(stmt);
            if (db != IntPtr.Zero) sqlite3_close(db);
        }
    }

    private void PollWpnDatabase()
    {
        if (_disposed || string.IsNullOrEmpty(_wpnDbPath)) return;
        if (Interlocked.CompareExchange(ref _dbPollInProgress, 1, 0) != 0) return;

        IntPtr db = IntPtr.Zero;
        IntPtr stmt = IntPtr.Zero;
        try
        {
            if (sqlite3_open_v2(ToReadOnlyUri(_wpnDbPath), out db, SQLITE_OPEN_READONLY | SQLITE_OPEN_URI, IntPtr.Zero) != SQLITE_OK)
                return;
            sqlite3_busy_timeout(db, 250);

            const string sql =
                "SELECT n.Id, COALESCE(h.PrimaryId, ''), COALESCE(CAST(n.Payload AS TEXT), '') " +
                "FROM Notification n " +
                "LEFT JOIN NotificationHandler h ON n.HandlerId = h.RecordId " +
                "WHERE n.Type = 'toast' AND n.Id > ?1 " +
                "ORDER BY n.Id ASC LIMIT 12";

            if (sqlite3_prepare_v2(db, sql, -1, out stmt, IntPtr.Zero) != SQLITE_OK)
                return;

            sqlite3_bind_int64(stmt, 1, _lastDbId);

            var newItems = new List<IslandNotificationItem>();
            while (sqlite3_step(stmt) == SQLITE_ROW)
            {
                long id = sqlite3_column_int64(stmt, 0);
                if (id > _lastDbId) _lastDbId = id;

                string primaryId = ReadUtf8Column(stmt, 1);
                string payloadXml = ReadUtf8Column(stmt, 2);
                if (string.IsNullOrWhiteSpace(payloadXml)) continue;

                var (title, body) = ParseToastXml(payloadXml);
                if (string.IsNullOrWhiteSpace(title) && string.IsNullOrWhiteSpace(body)) continue;

                string appName = ExtractFriendlyAppName(primaryId);
                BitmapImage? icon = TryExtractExeIcon(primaryId);

                newItems.Add(new IslandNotificationItem
                {
                    Id = (uint)(id & 0xFFFFFFFF),
                    AppName = appName,
                    AppUserModelId = primaryId,
                    Title = title,
                    Body = body,
                    AppIcon = icon
                });
            }

            foreach (var item in newItems)
            {
                NotificationReceived?.Invoke(item);
            }
        }
        catch (Exception ex)
        {
            LogError($"WPN database poll failed: {ex.Message}");
        }
        finally
        {
            if (stmt != IntPtr.Zero) sqlite3_finalize(stmt);
            if (db != IntPtr.Zero) sqlite3_close(db);
            Interlocked.Exchange(ref _dbPollInProgress, 0);
        }
    }

    private static string ToReadOnlyUri(string path) =>
        "file:" + path.Replace('\\', '/') + "?mode=ro";

    private static string ReadUtf8Column(IntPtr stmt, int col)
    {
        IntPtr ptr = sqlite3_column_text(stmt, col);
        if (ptr == IntPtr.Zero) return string.Empty;
        int len = sqlite3_column_bytes(stmt, col);
        if (len <= 0) return string.Empty;
        byte[] buf = new byte[len];
        Marshal.Copy(ptr, buf, 0, len);
        return Encoding.UTF8.GetString(buf);
    }

    private static (string Title, string Body) ParseToastXml(string xml)
    {
        try
        {
            var doc = XDocument.Parse(xml);
            var texts = doc.Descendants()
                .Where(e => e.Name.LocalName.Equals("text", StringComparison.OrdinalIgnoreCase))
                .Select(e => e.Value?.Trim())
                .Where(s => !string.IsNullOrWhiteSpace(s))
                .ToList();

            if (texts.Count == 0) return (string.Empty, string.Empty);
            string title = texts[0]!;
            string body = texts.Count > 1 ? string.Join(" ", texts.Skip(1)) : string.Empty;
            return (title, body);
        }
        catch
        {
            return (string.Empty, string.Empty);
        }
    }

    private static string ExtractFriendlyAppName(string primaryId)
    {
        if (string.IsNullOrWhiteSpace(primaryId)) return "系统通知";

        // Strip common UWP package suffixes like "_8wekyb3d8bbwe!App"
        string clean = primaryId;
        int bang = clean.IndexOf('!');
        if (bang > 0) clean = clean[..bang];
        int under = clean.IndexOf('_');
        if (under > 0) clean = clean[..under];

        // If it's a file path (e.g., C:\...\WeChat.exe), take the filename without extension
        if (clean.Contains('\\') || clean.Contains('/'))
        {
            try
            {
                string fileName = Path.GetFileNameWithoutExtension(clean);
                if (!string.IsNullOrWhiteSpace(fileName)) return fileName;
            }
            catch { }
        }

        // If dot-separated (e.g., Microsoft.Windows.ShellExperienceHost), take the last readable segment
        int lastDot = clean.LastIndexOf('.');
        if (lastDot >= 0 && lastDot + 1 < clean.Length)
            clean = clean[(lastDot + 1)..];

        return string.IsNullOrWhiteSpace(clean) ? "系统通知" : clean;
    }

    private static BitmapImage? TryExtractExeIcon(string primaryId)
    {
        if (string.IsNullOrWhiteSpace(primaryId)) return null;
        try
        {
            string candidate = Environment.ExpandEnvironmentVariables(primaryId);
            if (!candidate.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || !File.Exists(candidate))
                return null;

            using var icon = System.Drawing.Icon.ExtractAssociatedIcon(candidate);
            if (icon is null) return null;
            using var bmp = icon.ToBitmap();
            using var ms = new MemoryStream();
            bmp.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
            return ImageHelper.DecodeThumbnail(ms.ToArray(), 64);
        }
        catch
        {
            return null;
        }
    }

    public static void OpenSystemNotificationSettings()
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "ms-settings:privacy-notifications",
                UseShellExecute = true
            });
        }
        catch { }
    }

    public static void OpenGeneralNotificationSettings()
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "ms-settings:notifications",
                UseShellExecute = true
            });
        }
        catch { }
    }

    public static void OpenErrorLog()
    {
        try
        {
            var dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "DriftLight");
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, "error.log");
            if (!File.Exists(path)) File.WriteAllText(path, string.Empty);
            Process.Start(new ProcessStartInfo
            {
                FileName = path,
                UseShellExecute = true
            });
        }
        catch { }
    }

    private static int _previewIndex;

    public static IslandNotificationItem CreatePreviewNotification(string? styleName = null)
    {
        int idx = Interlocked.Increment(ref _previewIndex) - 1;
        var samples = new (string App, string Aumid, string Title, string Body)[]
        {
            ("浮光 DriftLight", "DriftLight.Demo.1", "灵动岛分裂预览 · 微信消息", "鼠标悬停到任意分裂气泡上即可展开完整内容，支持打开应用、复制或关闭。"),
            ("邮件提醒", "DriftLight.Demo.2", "收到 1 封新邮件", "项目周报已同步更新，点击右侧按钮可快速复制内容或关闭此通知。"),
            ("系统提醒", "DriftLight.Demo.3", "多通知分裂演示", "连续点击「预览通知效果」可体验多个通知气泡同时分裂弹出效果。")
        };
        var s = samples[idx % samples.Length];
        return new IslandNotificationItem
        {
            Id = (uint)Random.Shared.Next(100000, 999999),
            AppName = s.App,
            AppUserModelId = s.Aumid,
            Title = s.Title,
            Body = s.Body,
            AppIcon = ImageHelper.AppIconBitmap,
            IsDemo = true
        };
    }

    public static IslandNotificationItem CreateCtrlDragTipNotification() => new()
    {
        Id = (uint)Random.Shared.Next(100000, 999999),
        AppName = "浮光 DriftLight",
        AppUserModelId = "DriftLight.Tip.CtrlDrag",
        Title = "小提示：按住 Ctrl 键可拖动灵动岛",
        Body = "随时按住键盘 Ctrl 键并用鼠标左键拖动，即可自由调整灵动岛位置（此提示仅显示一次）。",
        AppIcon = ImageHelper.AppIconBitmap,
        IsDemo = true
    };

    private async void OnNotificationChanged(UserNotificationListener sender, UserNotificationChangedEventArgs args)
    {
        if (_disposed) return;
        if (args.ChangeKind == UserNotificationChangedKind.Added)
        {
            await PollNotificationsAsync(emitNew: true);
        }
    }

    private async Task PollNotificationsAsync(bool emitNew)
    {
        if (_listener is null || _disposed) return;
        if (!await _pollGate.WaitAsync(0)) return;
        try
        {
            var list = await _listener.GetNotificationsAsync(NotificationKinds.Toast);
            foreach (var n in list)
            {
                bool isNew;
                lock (_seenLock)
                {
                    isNew = _seenIds.Add(n.Id);
                }
                if (!isNew || !emitNew) continue;

                string appName = string.Empty;
                string aumid = string.Empty;
                BitmapImage? icon = null;

                try
                {
                    var appInfo = n.AppInfo;
                    if (appInfo is not null)
                    {
                        aumid = appInfo.AppUserModelId ?? string.Empty;
                        appName = appInfo.DisplayInfo?.DisplayName ?? string.Empty;
                        try
                        {
                            var logoRef = appInfo.DisplayInfo?.GetLogo(new Windows.Foundation.Size(64, 64));
                            if (logoRef is not null)
                            {
                                using var stream = await logoRef.OpenReadAsync();
                                using var ms = new MemoryStream();
                                await stream.AsStreamForRead().CopyToAsync(ms);
                                var bytes = ms.ToArray();
                                if (bytes.Length > 0)
                                {
                                    icon = ImageHelper.DecodeThumbnail(bytes, 64);
                                }
                            }
                        }
                        catch { }
                    }
                }
                catch { }

                string title = string.Empty;
                string body = string.Empty;
                try
                {
                    var binding = n.Notification?.Visual?.GetBinding(KnownNotificationBindings.ToastGeneric);
                    if (binding is not null)
                    {
                        var texts = binding.GetTextElements();
                        if (texts.Count > 0) title = texts[0].Text ?? string.Empty;
                        if (texts.Count > 1)
                        {
                            body = string.Join(" ", texts.Skip(1).Select(t => t.Text).Where(s => !string.IsNullOrWhiteSpace(s)));
                        }
                    }
                }
                catch { }

                if (string.IsNullOrWhiteSpace(title) && string.IsNullOrWhiteSpace(body))
                    continue;

                NotificationReceived?.Invoke(new IslandNotificationItem
                {
                    Id = n.Id,
                    AppName = appName,
                    AppUserModelId = aumid,
                    Title = title,
                    Body = body,
                    AppIcon = icon
                });
            }
        }
        catch (Exception ex)
        {
            LogError($"Notification poll failed: {ex.Message}");
        }
        finally
        {
            _pollGate.Release();
        }
    }

    public void ApplyBannerSuppression(bool suppress)
    {
        if (suppress)
        {
            if (!_bannersMuted) MuteSystemBanners();
        }
        else
        {
            if (_bannersMuted) RestoreSystemBanners();
        }
    }

    private void MuteSystemBanners()
    {
        try
        {
            using var root = Registry.CurrentUser.OpenSubKey(NotifSettingsRegPath, false);
            if (root is null) return;

            _bannerBackups.Clear();
            foreach (var subName in root.GetSubKeyNames())
            {
                try
                {
                    using var sub = Registry.CurrentUser.OpenSubKey($@"{NotifSettingsRegPath}\{subName}", true);
                    if (sub is null) continue;

                    var existing = sub.GetValue("ShowBanner");
                    bool hadVal = existing is int;
                    int oldVal = hadVal ? (int)existing! : 1;

                    if (!hadVal || oldVal != 0)
                    {
                        sub.SetValue("ShowBanner", 0, RegistryValueKind.DWord);
                        _bannerBackups.Add((subName, hadVal, oldVal));
                    }
                }
                catch { }
            }
            _bannersMuted = true;
        }
        catch { }
    }

    public void RestoreSystemBanners()
    {
        if (!_bannersMuted) return;
        foreach (var (subKey, hadVal, oldVal) in _bannerBackups)
        {
            try
            {
                using var sub = Registry.CurrentUser.OpenSubKey($@"{NotifSettingsRegPath}\{subKey}", true);
                if (sub is null) continue;
                if (hadVal) sub.SetValue("ShowBanner", oldVal, RegistryValueKind.DWord);
                else sub.DeleteValue("ShowBanner", false);
            }
            catch { }
        }
        _bannerBackups.Clear();
        _bannersMuted = false;
    }

    public static void TryActivateSourceApp(IslandNotificationItem item)
    {
        if (item.IsDemo) return;
        try
        {
            if (!string.IsNullOrWhiteSpace(item.AppUserModelId))
            {
                if (item.AppUserModelId.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
                    File.Exists(Environment.ExpandEnvironmentVariables(item.AppUserModelId)))
                {
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = Environment.ExpandEnvironmentVariables(item.AppUserModelId),
                        UseShellExecute = true
                    });
                    return;
                }

                Process.Start(new ProcessStartInfo
                {
                    FileName = $"shell:AppsFolder\\{item.AppUserModelId}",
                    UseShellExecute = true
                });
                return;
            }
        }
        catch { }

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "ms-actioncenter:",
                UseShellExecute = true
            });
        }
        catch { }
    }

    private static void LogError(string message)
    {
        try
        {
            var dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "DriftLight");
            Directory.CreateDirectory(dir);
            File.AppendAllText(Path.Combine(dir, "error.log"),
                $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {message}\r\n");
        }
        catch { }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        StopWpnDatabaseWatcher();
        if (_listener is not null)
        {
            try { _listener.NotificationChanged -= OnNotificationChanged; } catch { }
            _listener = null;
        }
        RestoreSystemBanners();
        _pollGate.Dispose();
    }
}
