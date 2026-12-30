using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Interop;
using System.Windows.Media.Imaging;

namespace DriftLight.Services;

/// <summary>
/// 微信自绘弹窗与任务栏闪烁无侵入监听器（纯 Win32 WinEvent + UI Automation，不注入 DLL、不读内存）。
/// 兼容旧版微信 (WeChat.exe) 与新版微信 (Weixin.exe)，在微信未走 Windows 通知中心时兜底推送到灵动岛。
/// </summary>
public sealed class WeChatNotificationWatcher : IDisposable
{
    private const uint EVENT_OBJECT_SHOW = 0x8002;
    private const uint WINEVENT_OUTOFCONTEXT = 0x0000;
    private const uint WINEVENT_SKIPOWNPROCESS = 0x0002;
    private const int OBJID_WINDOW = 0;
    private const int HSHELL_FLASH = 0x8006;

    private static readonly HashSet<string> WeChatProcessNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "WeChat",
        "Weixin"
    };

    private static readonly HashSet<string> IgnoredButtonTexts = new(StringComparer.OrdinalIgnoreCase)
    {
        "关闭", "忽略", "回复", "清空", "确定", "取消", "微信", "WeChat", "Weixin", "Close", "×", "X"
    };

    private delegate void WinEventDelegate(
        IntPtr hWinEventHook, uint eventType, IntPtr hwnd,
        int idObject, int idChild, uint dwEventThread, uint dwmsEventTime);

    [DllImport("user32.dll")]
    private static extern IntPtr SetWinEventHook(
        uint eventMin, uint eventMax, IntPtr hmodWinEventProc,
        WinEventDelegate lpfnWinEventProc, uint idProcess, uint idThread, uint dwFlags);

    [DllImport("user32.dll")]
    private static extern bool UnhookWinEvent(IntPtr hWinEventHook);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

    [DllImport("user32.dll")]
    private static extern bool RegisterShellHookWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool DeregisterShellHookWindow(IntPtr hwnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint RegisterWindowMessage(string lpString);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    private readonly WinEventDelegate _winEventProc;
    private IntPtr _showHook;
    private HwndSource? _shellHookHost;
    private uint _shellHookMsg;
    private bool _running;
    private bool _disposed;

    private uint _nextId = 0x7000_0000;
    private DateTime _lastEmitUtc = DateTime.MinValue;
    private DateTime _lastFlashEmitUtc = DateTime.MinValue;
    private DateTime _lastWeChatToastUtc = DateTime.MinValue;
    private string _lastDedupKey = string.Empty;
    private BitmapImage? _cachedIcon;
    private string? _cachedIconPath;
    private readonly object _gate = new();

    public event Action<IslandNotificationItem>? NotificationReceived;

    public WeChatNotificationWatcher()
    {
        _winEventProc = OnWinEvent;
    }

    /// <summary>记录微信刚走过原生 Windows Toast，短时间内抑制重复兜底提醒。</summary>
    public void NotifyNativeWeChatToastSeen()
    {
        lock (_gate)
        {
            _lastWeChatToastUtc = DateTime.UtcNow;
        }
    }

    public void Start()
    {
        if (_disposed || _running) return;
        _running = true;

        _showHook = SetWinEventHook(
            EVENT_OBJECT_SHOW, EVENT_OBJECT_SHOW,
            IntPtr.Zero, _winEventProc, 0, 0,
            WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS);

        try
        {
            var p = new HwndSourceParameters("DriftLightWeChatShellHook")
            {
                Width = 0,
                Height = 0,
                WindowStyle = 0
            };
            _shellHookHost = new HwndSource(p);
            _shellHookHost.AddHook(ShellHookWndProc);
            _shellHookMsg = RegisterWindowMessage("SHELLHOOK");
            RegisterShellHookWindow(_shellHookHost.Handle);
        }
        catch (Exception ex)
        {
            IslandTrace.Log($"WECHAT_WATCHER shell hook init failed: {ex.Message}");
        }

        IslandTrace.Log($"WECHAT_WATCHER started showHook=0x{_showHook.ToInt64():X}");
    }

    public void Stop()
    {
        if (!_running) return;
        _running = false;

        if (_showHook != IntPtr.Zero)
        {
            UnhookWinEvent(_showHook);
            _showHook = IntPtr.Zero;
        }

        if (_shellHookHost is not null)
        {
            try
            {
                DeregisterShellHookWindow(_shellHookHost.Handle);
                _shellHookHost.RemoveHook(ShellHookWndProc);
                _shellHookHost.Dispose();
            }
            catch { }
            _shellHookHost = null;
        }

        IslandTrace.Log("WECHAT_WATCHER stopped");
    }

    private IntPtr ShellHookWndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (_running && msg == (int)_shellHookMsg && wParam.ToInt32() == HSHELL_FLASH && lParam != IntPtr.Zero)
        {
            IntPtr flashedHwnd = lParam;
            _ = Task.Run(() => HandleTaskbarFlash(flashedHwnd));
        }
        return IntPtr.Zero;
    }

    private void OnWinEvent(
        IntPtr hWinEventHook, uint eventType, IntPtr hwnd,
        int idObject, int idChild, uint dwEventThread, uint dwmsEventTime)
    {
        if (!_running || idObject != OBJID_WINDOW || idChild != 0 || hwnd == IntPtr.Zero)
            return;

        if (!IsWindowVisible(hwnd)) return;

        if (!TryGetWeChatProcess(hwnd, out var exePath, out var pid))
            return;

        // 如果微信本身就在前台，不重复弹窗打扰
        if (IsProcessInForeground(pid))
            return;

        if (!GetWindowRect(hwnd, out var rect))
            return;

        int w = rect.Right - rect.Left;
        int h = rect.Bottom - rect.Top;

        // 过滤主窗口与极小控件：自绘通知弹窗一般宽 120~460、高 44~260
        if (w < 120 || w > 460 || h < 44 || h > 260)
            return;

        string className = GetWindowClassName(hwnd);
        if (className.Contains("MainWnd", StringComparison.OrdinalIgnoreCase) ||
            className.Contains("MainWindow", StringComparison.OrdinalIgnoreCase) ||
            className.Contains("Menu", StringComparison.OrdinalIgnoreCase) ||
            className.Contains("Shadow", StringComparison.OrdinalIgnoreCase))
            return;

        // 仅接受右下角附近弹出或明确带有通知/托盘特征的类名
        bool looksLikePopupClass =
            className.Contains("Tray", StringComparison.OrdinalIgnoreCase) ||
            className.Contains("Toast", StringComparison.OrdinalIgnoreCase) ||
            className.Contains("Notice", StringComparison.OrdinalIgnoreCase) ||
            className.Contains("Notify", StringComparison.OrdinalIgnoreCase) ||
            className.Contains("Qt", StringComparison.OrdinalIgnoreCase);

        if (!looksLikePopupClass && !IsNearBottomRight(rect))
            return;

        IslandTrace.Log($"WECHAT_POPUP detected class={className} rect={w}x{h} at ({rect.Left},{rect.Top})");

        _ = Task.Run(async () =>
        {
            try
            {
                // 等待自绘弹窗完成首帧文本布局
                await Task.Delay(90);
                var (title, body) = ExtractPopupText(hwnd);
                EmitWeChatNotification(exePath, IntPtr.Zero, title, body, sourceTag: $"popup:{className}");
            }
            catch (Exception ex)
            {
                IslandTrace.Log($"WECHAT_POPUP extract failed: {ex.Message}");
            }
        });
    }

    private void HandleTaskbarFlash(IntPtr hwnd)
    {
        if (!TryGetWeChatProcess(hwnd, out var exePath, out var pid))
            return;
        if (IsProcessInForeground(pid))
            return;

        // 稍微延后 220ms：如果微信同时弹出了自绘弹窗或 Windows Toast，让带正文的那条优先
        Thread.Sleep(220);
        lock (_gate)
        {
            var now = DateTime.UtcNow;
            if ((now - _lastWeChatToastUtc).TotalMilliseconds < 2500)
                return;
            // 若 1.5 秒内刚由弹窗链路发过，跳过本次闪烁
            if ((now - _lastEmitUtc).TotalMilliseconds < 1500)
                return;
        }

        // 尝试从微信主窗口 UIA 会话列表中读取未读发送人与摘要（微信在后台未最小化到托盘时可用）
        var (title, body, extracted) = TryExtractUnreadFromMainWindow(hwnd);

        // 若未提取到具体发送人（如微信最小化到托盘），对同一轮持续闪烁做 15 秒冷却，避免每 3 秒重复弹出
        if (!extracted)
        {
            lock (_gate)
            {
                if ((DateTime.UtcNow - _lastFlashEmitUtc).TotalSeconds < 15.0)
                    return;
                _lastFlashEmitUtc = DateTime.UtcNow;
            }
        }

        EmitWeChatNotification(
            exePath,
            hwnd,
            title,
            body,
            sourceTag: extracted ? "flash+uia" : "flash");
    }

    /// <summary>
    /// 无侵入读取微信会话列表中的未读条目（仅标准 UI Automation，不读内存/不注入）。
    /// 当微信仅在后台（未隐藏至托盘）时，可提取发送人及消息摘要。
    /// </summary>
    private static (string Title, string Body, bool Extracted) TryExtractUnreadFromMainWindow(IntPtr hwnd)
    {
        try
        {
            var root = AutomationElement.FromHandle(hwnd);
            if (root is null) return ("微信", "收到新消息（点击打开微信）", false);

            var cond = new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ListItem);
            var items = root.FindAll(TreeScope.Descendants, cond);
            int checkedCount = 0;

            foreach (AutomationElement item in items)
            {
                if (++checkedCount > 25) break;
                string name = (item.Current.Name ?? string.Empty).Trim();
                if (string.IsNullOrEmpty(name)) continue;

                // 微信 3.x / 4.x 未读会话项常见格式：
                // "张三 1条新消息 你好 15:48" / "张三 [2条] 你好" / "张三 1条未读"
                bool looksUnread =
                    name.Contains("条新消息", StringComparison.Ordinal) ||
                    name.Contains("条未读", StringComparison.Ordinal) ||
                    name.Contains("new message", StringComparison.OrdinalIgnoreCase) ||
                    System.Text.RegularExpressions.Regex.IsMatch(name, @"\[\d+条\]");

                if (!looksUnread) continue;

                // 优先收集子文本节点，通常按 [发送人, 时间, 摘要] 或 [发送人, 摘要] 排列
                var parts = new List<string>();
                var textCond = new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Text);
                var subTexts = item.FindAll(TreeScope.Descendants, textCond);
                foreach (AutomationElement sub in subTexts)
                {
                    string t = (sub.Current.Name ?? string.Empty).Trim();
                    if (!IsUsefulText(t) || IsTimestampLike(t) || IsUnreadCountOnly(t)) continue;
                    if (!parts.Contains(t)) parts.Add(t);
                    if (parts.Count >= 3) break;
                }

                if (parts.Count >= 2)
                    return (parts[0], parts[1], true);

                // 回退：直接拆分 ListItem.Name
                var cleaned = System.Text.RegularExpressions.Regex.Replace(
                    name, @"(\d+条新消息|\d+条未读|\[\d+条\]|\b\d{1,2}:\d{2}\b)", " ").Trim();
                var tokens = cleaned.Split([' ', '\n', '\r', '\t'], StringSplitOptions.RemoveEmptyEntries);
                if (tokens.Length >= 2)
                    return (tokens[0], string.Join(" ", tokens.Skip(1).Take(6)), true);
                if (tokens.Length == 1)
                    return (tokens[0], "发来一条微信消息", true);
            }
        }
        catch (Exception ex)
        {
            IslandTrace.Log($"WECHAT_UIA scan skipped: {ex.Message}");
        }

        return ("微信", "收到新消息（点击打开微信）", false);
    }

    private static bool IsTimestampLike(string s) =>
        System.Text.RegularExpressions.Regex.IsMatch(s, @"^(\d{1,2}:\d{2}|昨天|星期[一二三四五六日天]|\d{2,4}/\d{1,2}/\d{1,2})$");

    private static bool IsUnreadCountOnly(string s) =>
        System.Text.RegularExpressions.Regex.IsMatch(s, @"^(\d+|\d+\+|\d+条新消息|\d+条未读)$");

    private void EmitWeChatNotification(string exePath, IntPtr sourceHwnd, string title, string body, string sourceTag)
    {
        title = string.IsNullOrWhiteSpace(title) ? "微信" : title.Trim();
        body = string.IsNullOrWhiteSpace(body) ? "收到一条新微信消息" : body.Trim();
        string dedupKey = $"{title}|{body}";

        lock (_gate)
        {
            var now = DateTime.UtcNow;
            // 若刚捕获到原生 Windows Toast，避免重复弹窗
            if ((now - _lastWeChatToastUtc).TotalMilliseconds < 2500)
            {
                IslandTrace.Log($"WECHAT_SKIP suppressed by recent native toast ({sourceTag})");
                return;
            }
            // 同内容 3 秒内去重
            if (dedupKey == _lastDedupKey && (now - _lastEmitUtc).TotalMilliseconds < 3000)
                return;

            _lastEmitUtc = now;
            _lastDedupKey = dedupKey;
        }

        var icon = GetOrLoadWeChatIcon(exePath);
        uint id = unchecked(++_nextId);

        IslandTrace.Log($"WECHAT_EMIT source={sourceTag} title={title} bodyLen={body.Length}");

        NotificationReceived?.Invoke(new IslandNotificationItem
        {
            Id = id,
            AppName = "微信",
            AppUserModelId = exePath,
            SourceWindowHandle = sourceHwnd,
            Title = title,
            Body = body,
            AppIcon = icon
        });
    }

    private static (string Title, string Body) ExtractPopupText(IntPtr hwnd)
    {
        var texts = new List<string>();
        try
        {
            var root = AutomationElement.FromHandle(hwnd);
            if (root is not null)
            {
                var cond = new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Text);
                var nodes = root.FindAll(TreeScope.Descendants, cond);
                foreach (AutomationElement el in nodes)
                {
                    string name = (el.Current.Name ?? string.Empty).Trim();
                    if (IsUsefulText(name) && !texts.Contains(name))
                        texts.Add(name);
                    if (texts.Count >= 4) break;
                }

                if (texts.Count == 0)
                {
                    var all = root.FindAll(TreeScope.Descendants, System.Windows.Automation.Condition.TrueCondition);
                    foreach (AutomationElement el in all)
                    {
                        string name = (el.Current.Name ?? string.Empty).Trim();
                        if (IsUsefulText(name) && !texts.Contains(name))
                            texts.Add(name);
                        if (texts.Count >= 4) break;
                    }
                }
            }
        }
        catch { }

        if (texts.Count == 0)
        {
            string winTitle = GetWindowTitle(hwnd);
            if (IsUsefulText(winTitle))
                texts.Add(winTitle);
        }

        return texts.Count switch
        {
            0 => ("微信", "收到一条新微信消息"),
            1 => ("微信", texts[0]),
            _ => (texts[0], string.Join(" · ", texts.Skip(1).Take(2)))
        };
    }

    private static bool IsUsefulText(string text)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > 140) return false;
        if (IgnoredButtonTexts.Contains(text)) return false;
        return true;
    }

    private static bool TryGetWeChatProcess(IntPtr hwnd, out string exePath, out uint pid)
    {
        exePath = string.Empty;
        GetWindowThreadProcessId(hwnd, out pid);
        if (pid == 0) return false;
        try
        {
            using var proc = Process.GetProcessById((int)pid);
            if (!WeChatProcessNames.Contains(proc.ProcessName))
                return false;
            exePath = proc.MainModule?.FileName ?? string.Empty;
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static bool IsProcessInForeground(uint pid)
    {
        var fg = GetForegroundWindow();
        if (fg == IntPtr.Zero) return false;
        GetWindowThreadProcessId(fg, out uint fgPid);
        return fgPid == pid;
    }

    private static bool IsNearBottomRight(RECT rect)
    {
        try
        {
            var area = System.Windows.Forms.Screen.PrimaryScreen?.WorkingArea
                       ?? new System.Drawing.Rectangle(0, 0, 1920, 1080);
            return rect.Right >= area.Right - 140 && rect.Bottom >= area.Bottom - 160;
        }
        catch
        {
            return false;
        }
    }

    private static string GetWindowClassName(IntPtr hwnd)
    {
        var sb = new StringBuilder(128);
        return GetClassName(hwnd, sb, sb.Capacity) > 0 ? sb.ToString() : string.Empty;
    }

    private static string GetWindowTitle(IntPtr hwnd)
    {
        var sb = new StringBuilder(256);
        return GetWindowText(hwnd, sb, sb.Capacity) > 0 ? sb.ToString().Trim() : string.Empty;
    }

    private BitmapImage? GetOrLoadWeChatIcon(string exePath)
    {
        if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
            return _cachedIcon;

        lock (_gate)
        {
            if (_cachedIcon is not null && string.Equals(_cachedIconPath, exePath, StringComparison.OrdinalIgnoreCase))
                return _cachedIcon;
        }

        try
        {
            using var ico = System.Drawing.Icon.ExtractAssociatedIcon(exePath);
            if (ico is null) return null;
            using var bmp = ico.ToBitmap();
            using var ms = new MemoryStream();
            bmp.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
            var img = ImageHelper.DecodeThumbnail(ms.ToArray(), 64);
            lock (_gate)
            {
                _cachedIcon = img;
                _cachedIconPath = exePath;
            }
            return img;
        }
        catch
        {
            return null;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
    }
}
