using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows.Forms;
using Microsoft.Win32;

namespace DriftLight.Daemon;

internal static class Program
{
    private const string DaemonMutexName = "Local\\DriftLight_Daemon_Mutex";
    private const string ShutdownEventName = "Local\\DriftLight_Shutdown_Event";
    private const string DaemonExitEventName = "Local\\DriftLight_DaemonExit_Event";
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string AutoStartValueName = "DriftLightDaemon";

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetProcessWorkingSetSize(IntPtr hProcess, IntPtr min, IntPtr max);

    [STAThread]
    private static void Main()
    {
        using var mutex = new Mutex(true, DaemonMutexName, out bool createdNew);
        if (!createdNew) return;

        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.Run(new DaemonContext());
    }

    private sealed class DaemonContext : ApplicationContext
    {
        private readonly NotifyIcon _trayIcon;
        private readonly ToolStripMenuItem _autoStartItem;
        private readonly System.Windows.Forms.Timer _pollTimer;
        private readonly EventWaitHandle _daemonExitEvent;
        private Process? _lyricsProcess;
        private int _spotifyMissingTicks;

        public DaemonContext()
        {
            var menu = new ContextMenuStrip();
            _autoStartItem = new ToolStripMenuItem("开机自动启动守护", null, (_, _) => ToggleAutoStart())
            {
                Checked = IsAutoStartEnabled()
            };

            menu.Items.Add("立即打开 浮光 (DriftLight)", null, (_, _) => LaunchLyricsApp(fromDaemon: false));
            menu.Items.Add(_autoStartItem);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("退出守护", null, (_, _) => ExitDaemon());

            _trayIcon = new NotifyIcon
            {
                Icon = LoadProjectIcon(),
                Text = "浮光 (DriftLight) 守护中",
                ContextMenuStrip = menu,
                Visible = true
            };

            _daemonExitEvent = new EventWaitHandle(false, EventResetMode.AutoReset, DaemonExitEventName);

            _pollTimer = new System.Windows.Forms.Timer
            {
                Interval = 2000
            };
            _pollTimer.Tick += PollTimer_Tick;
            _pollTimer.Start();

            // Check immediately on launch
            CheckSpotifyState();
            TrimMemory();
        }

        private void PollTimer_Tick(object? sender, EventArgs e)
        {
            CheckSpotifyState();
        }

        private void CheckSpotifyState()
        {
            if (_daemonExitEvent.WaitOne(0))
            {
                ExitDaemon();
                return;
            }

            bool keepAlwaysRunning = ShouldKeepMainAppAlwaysRunning();
            bool playerRunning = IsProcessRunning("Spotify") || IsProcessRunning("QQMusic") || IsProcessRunning("cloudmusic");
            bool lyricsRunning = IsLyricsRunning();

            if (keepAlwaysRunning || playerRunning)
            {
                _spotifyMissingTicks = 0;
                if (!lyricsRunning)
                {
                    LaunchLyricsApp(fromDaemon: !keepAlwaysRunning);
                }

                // Hide daemon tray icon while DriftLight main tray icon is active
                if (_trayIcon.Visible) _trayIcon.Visible = false;
            }
            else
            {
                if (lyricsRunning)
                {
                    _spotifyMissingTicks++;
                    if (_spotifyMissingTicks >= 2)
                    {
                        SignalLyricsShutdown();
                        _spotifyMissingTicks = 0;
                    }
                }
                else
                {
                    _spotifyMissingTicks = 0;
                    if (!_trayIcon.Visible)
                    {
                        _trayIcon.Visible = true;
                        TrimMemory();
                    }
                }
            }
        }

        private static bool ShouldKeepMainAppAlwaysRunning()
        {
            try
            {
                var path = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "DriftLight", "settings.json");
                if (!File.Exists(path)) return true;

                using var doc = JsonDocument.Parse(File.ReadAllText(path));
                bool autoExit = doc.RootElement.TryGetProperty("AutoExitWhenSpotifyCloses", out var ae) &&
                                ae.ValueKind == JsonValueKind.True;
                bool enableNotif = !doc.RootElement.TryGetProperty("EnableNotifications", out var en) ||
                                   en.ValueKind != JsonValueKind.False;
                return enableNotif || !autoExit;
            }
            catch
            {
                return true;
            }
        }

        private void LaunchLyricsApp(bool fromDaemon)
        {
            try
            {
                var exePath = FindMainExePath();
                if (string.IsNullOrEmpty(exePath)) return;

                var psi = new ProcessStartInfo
                {
                    FileName = exePath,
                    Arguments = fromDaemon ? "--from-daemon" : string.Empty,
                    UseShellExecute = false,
                    WorkingDirectory = Path.GetDirectoryName(exePath) ?? AppContext.BaseDirectory
                };
                _lyricsProcess = Process.Start(psi);
            }
            catch { }
        }

        private void SignalLyricsShutdown()
        {
            try
            {
                if (EventWaitHandle.TryOpenExisting(ShutdownEventName, out var evt))
                {
                    using (evt)
                    {
                        evt.Set();
                    }
                }
            }
            catch { }

            if (_lyricsProcess is not null)
            {
                try
                {
                    if (!_lyricsProcess.HasExited)
                    {
                        _lyricsProcess.WaitForExit(1500);
                    }
                }
                catch { }
                _lyricsProcess.Dispose();
                _lyricsProcess = null;
            }

            TrimMemory();
        }

        private bool IsLyricsRunning()
        {
            if (_lyricsProcess is not null)
            {
                try
                {
                    if (!_lyricsProcess.HasExited) return true;
                }
                catch { }
                _lyricsProcess.Dispose();
                _lyricsProcess = null;
            }

            return IsProcessRunning("DriftLight");
        }

        private static bool IsProcessRunning(string name)
        {
            var procs = Process.GetProcessesByName(name);
            bool any = procs.Length > 0;
            foreach (var p in procs) p.Dispose();
            return any;
        }

        private static string? FindMainExePath()
        {
            var baseDir = AppContext.BaseDirectory;
            var sameDir = Path.Combine(baseDir, "DriftLight.exe");
            if (File.Exists(sameDir)) return sameDir;

            // Dev layout fallback
            var dir = new DirectoryInfo(baseDir);
            while (dir != null)
            {
                if (dir.Name.Equals("src", StringComparison.OrdinalIgnoreCase))
                {
                    var candidate = Directory.EnumerateFiles(
                        Path.Combine(dir.FullName, "DriftLight"),
                        "DriftLight.exe",
                        SearchOption.AllDirectories).FirstOrDefault();
                    if (candidate != null) return candidate;
                    break;
                }
                dir = dir.Parent;
            }

            return null;
        }

        private bool IsAutoStartEnabled()
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, false);
                return key?.GetValue(AutoStartValueName) is string s && !string.IsNullOrWhiteSpace(s);
            }
            catch { return false; }
        }

        private void ToggleAutoStart()
        {
            bool enable = !IsAutoStartEnabled();
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, true);
                if (key is null) return;
                if (enable)
                {
                    var exe = Environment.ProcessPath;
                    if (!string.IsNullOrEmpty(exe))
                        key.SetValue(AutoStartValueName, $"\"{exe}\"");
                }
                else
                {
                    key.DeleteValue(AutoStartValueName, false);
                }
            }
            catch { }

            _autoStartItem.Checked = IsAutoStartEnabled();
        }

        private void ExitDaemon()
        {
            _pollTimer.Stop();
            _pollTimer.Dispose();
            _daemonExitEvent.Dispose();
            _trayIcon.Visible = false;
            _trayIcon.Dispose();
            ExitThread();
        }

        private static void TrimMemory()
        {
            try
            {
                GC.Collect(GC.MaxGeneration, GCCollectionMode.Optimized, false);
                using var proc = Process.GetCurrentProcess();
                SetProcessWorkingSetSize(proc.Handle, new IntPtr(-1), new IntPtr(-1));
            }
            catch { }
        }

        private static Icon LoadProjectIcon()
        {
            if (!string.IsNullOrEmpty(Environment.ProcessPath))
            {
                try
                {
                    var associated = Icon.ExtractAssociatedIcon(Environment.ProcessPath);
                    if (associated is not null) return associated;
                }
                catch { }
            }

            return (Icon)SystemIcons.Application.Clone();
        }
    }
}
