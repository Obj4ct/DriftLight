using System.Diagnostics;
using System.IO;
using System.Windows.Media.Imaging;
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

    private UserNotificationListener? _listener;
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

        try
        {
            _listener = UserNotificationListener.Current;
            var access = _listener.GetAccessStatus();
            if (access == UserNotificationListenerAccessStatus.Unspecified)
            {
                access = await _listener.RequestAccessAsync();
            }

            if (access != UserNotificationListenerAccessStatus.Allowed)
            {
                IsListening = false;
                StatusText = access == UserNotificationListenerAccessStatus.Denied
                    ? "未授权：请在系统设置中开启通知访问权限"
                    : "等待授权：请授予应用访问 Windows 通知的权限";
                GuidanceText =
                    "排查步骤：\n" +
                    "1. 点击下方「通知隐私权限」，开启「通知访问权限」和「允许应用访问通知」。\n" +
                    "2. 点击「系统通知设置」，确认 Windows 通知总开关及目标应用的通知已开启，且未开启勿扰模式。\n" +
                    "3. 设置完成后点击「重新检测连接」即可生效。";
                StatusChanged?.Invoke();
                return;
            }

            // Seed existing notification IDs so old notifications aren't replayed on startup
            await PollNotificationsAsync(emitNew: false);

            _listener.NotificationChanged -= OnNotificationChanged;
            _listener.NotificationChanged += OnNotificationChanged;
            IsListening = true;
            StatusText = "已连接 Windows 系统通知";
            GuidanceText = string.Empty;
            StatusChanged?.Invoke();
        }
        catch (Exception ex)
        {
            LogError($"NotificationService init failed: {ex.GetType().Name} (0x{ex.HResult:X8}) {ex.Message}");
            IsListening = false;
            if (ex.HResult == unchecked((int)0x80070490))
            {
                StatusText = "系统限制：独立便携版缺少 Windows 应用包身份 (0x80070490)";
                GuidanceText =
                    "为什么系统通知没有弹出？\n" +
                    "• Windows 10/11 要求调用 UserNotificationListener 必须具备应用包身份（MSIX / 稀疏包），当前直接运行便携 .exe 会返回 0x80070490。\n" +
                    "• 排查与解决建议：\n" +
                    "  1. 确认已勾选上方「启用全局系统通知灵动岛」与外观页的「启用灵动岛窗口」。\n" +
                    "  2. 点击下方「通知隐私权限」与「系统通知设置」，确认系统通知总开关已开启且未处于勿扰模式。\n" +
                    "  3. 可点击「预览通知效果」验证灵动岛本身是否正常显示，或点击「查看日志」排查详细错误码。";
            }
            else
            {
                StatusText = $"监听初始化失败 (0x{ex.HResult:X8})";
                GuidanceText =
                    "排查步骤：\n" +
                    "1. 点击下方「通知隐私权限」，确认已开启「通知访问权限」。\n" +
                    "2. 点击「系统通知设置」，检查 Windows 通知总开关是否开启、是否开启了专注助手/勿扰模式。\n" +
                    "3. 点击「重新检测连接」重试，或点击「查看日志」查看详细原因。";
            }
            StatusChanged?.Invoke();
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
        if (_listener is not null)
        {
            try { _listener.NotificationChanged -= OnNotificationChanged; } catch { }
            _listener = null;
        }
        RestoreSystemBanners();
        _pollGate.Dispose();
    }
}
