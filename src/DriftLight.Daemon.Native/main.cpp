#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <shellapi.h>
#include <tlhelp32.h>
#include <wchar.h>
#include <string.h>

#pragma comment(lib, "user32.lib")
#pragma comment(lib, "gdi32.lib")
#pragma comment(lib, "shell32.lib")
#pragma comment(lib, "advapi32.lib")

namespace {

constexpr wchar_t kDaemonMutexName[]   = L"Local\\DriftLight_Daemon_Mutex";
constexpr wchar_t kShutdownEventName[] = L"Local\\DriftLight_Shutdown_Event";
constexpr wchar_t kDaemonExitEvent[]   = L"Local\\DriftLight_DaemonExit_Event";
constexpr wchar_t kRunKeyPath[]        = L"Software\\Microsoft\\Windows\\CurrentVersion\\Run";
constexpr wchar_t kAutoStartValue[]    = L"DriftLightDaemon";
constexpr wchar_t kWindowClass[]       = L"DriftLightDaemonHiddenWnd";

constexpr UINT kTrayMsg        = WM_APP + 1;
constexpr UINT_PTR kPollTimer  = 1;
constexpr UINT kCmdOpenNow     = 1001;
constexpr UINT kCmdAutoStart   = 1002;
constexpr UINT kCmdExit        = 1003;

NOTIFYICONDATAW g_nid{};
bool g_trayVisible = false;
int g_spotifyMissingTicks = 0;
HICON g_standbyIcon = nullptr;
HANDLE g_daemonExitEvent = nullptr;
HWND g_mainHwnd = nullptr;

void TrimMemory() {
    SetProcessWorkingSetSize(GetCurrentProcess(), static_cast<SIZE_T>(-1), static_cast<SIZE_T>(-1));
}

bool IsProcessRunning(const wchar_t* exeName) {
    HANDLE snap = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
    if (snap == INVALID_HANDLE_VALUE) return false;

    PROCESSENTRY32W pe{};
    pe.dwSize = sizeof(pe);
    bool found = false;

    if (Process32FirstW(snap, &pe)) {
        do {
            if (_wcsicmp(pe.szExeFile, exeName) == 0) {
                found = true;
                break;
            }
        } while (Process32NextW(snap, &pe));
    }

    CloseHandle(snap);
    return found;
}

bool GetSelfExePath(wchar_t* outBuf, DWORD cap) {
    DWORD len = GetModuleFileNameW(nullptr, outBuf, cap);
    return len > 0 && len < cap;
}

bool GetMainExePath(wchar_t* outBuf, DWORD cap) {
    if (!GetSelfExePath(outBuf, cap)) return false;
    wchar_t* slash = wcsrchr(outBuf, L'\\');
    if (!slash) return false;
    *(slash + 1) = L'\0';
    if (wcslen(outBuf) + wcslen(L"DriftLight.exe") + 1 > cap) return false;
    wcscat_s(outBuf, cap, L"DriftLight.exe");
    return GetFileAttributesW(outBuf) != INVALID_FILE_ATTRIBUTES;
}

void LaunchLyricsApp(bool fromDaemon) {
    wchar_t exePath[MAX_PATH]{};
    if (!GetMainExePath(exePath, MAX_PATH)) return;

    wchar_t workDir[MAX_PATH]{};
    wcscpy_s(workDir, exePath);
    if (wchar_t* slash = wcsrchr(workDir, L'\\')) *slash = L'\0';

    wchar_t cmdLine[MAX_PATH + 32]{};
    if (fromDaemon)
        swprintf_s(cmdLine, L"\"%s\" --from-daemon", exePath);
    else
        swprintf_s(cmdLine, L"\"%s\"", exePath);

    STARTUPINFOW si{};
    si.cb = sizeof(si);
    PROCESS_INFORMATION pi{};
    if (CreateProcessW(exePath, cmdLine, nullptr, nullptr, FALSE, 0, nullptr, workDir, &si, &pi)) {
        CloseHandle(pi.hThread);
        CloseHandle(pi.hProcess);
    }
}

void SignalLyricsShutdown() {
    HANDLE evt = OpenEventW(EVENT_MODIFY_STATE, FALSE, kShutdownEventName);
    if (evt) {
        SetEvent(evt);
        CloseHandle(evt);
    }
    TrimMemory();
}

bool IsAutoStartEnabled() {
    HKEY key = nullptr;
    if (RegOpenKeyExW(HKEY_CURRENT_USER, kRunKeyPath, 0, KEY_READ, &key) != ERROR_SUCCESS)
        return false;

    wchar_t val[MAX_PATH]{};
    DWORD size = sizeof(val);
    DWORD type = 0;
    bool enabled = (RegQueryValueExW(key, kAutoStartValue, nullptr, &type, reinterpret_cast<LPBYTE>(val), &size) == ERROR_SUCCESS) &&
                   (type == REG_SZ) && val[0] != L'\0';
    RegCloseKey(key);
    return enabled;
}

void ToggleAutoStart() {
    bool enable = !IsAutoStartEnabled();
    HKEY key = nullptr;
    if (RegOpenKeyExW(HKEY_CURRENT_USER, kRunKeyPath, 0, KEY_SET_VALUE, &key) != ERROR_SUCCESS)
        return;

    if (enable) {
        wchar_t selfPath[MAX_PATH]{};
        if (GetSelfExePath(selfPath, MAX_PATH)) {
            wchar_t quoted[MAX_PATH + 4]{};
            swprintf_s(quoted, L"\"%s\"", selfPath);
            RegSetValueExW(key, kAutoStartValue, 0, REG_SZ,
                           reinterpret_cast<const BYTE*>(quoted),
                           static_cast<DWORD>((wcslen(quoted) + 1) * sizeof(wchar_t)));
        }
    } else {
        RegDeleteValueW(key, kAutoStartValue);
    }
    RegCloseKey(key);
}

HICON LoadProjectIcon(HINSTANCE hInst) {
    int cx = GetSystemMetrics(SM_CXSMICON);
    int cy = GetSystemMetrics(SM_CYSMICON);
    HICON icon = static_cast<HICON>(LoadImageW(hInst, MAKEINTRESOURCEW(1), IMAGE_ICON, cx, cy, LR_DEFAULTCOLOR));
    if (!icon) {
        icon = LoadIconW(hInst, MAKEINTRESOURCEW(1));
    }
    return icon;
}

bool ShouldKeepMainAppAlwaysRunning() {
    wchar_t localAppData[MAX_PATH]{};
    DWORD len = GetEnvironmentVariableW(L"LOCALAPPDATA", localAppData, MAX_PATH);
    if (len == 0 || len >= MAX_PATH) return true;

    wchar_t path[MAX_PATH]{};
    swprintf_s(path, L"%s\\DriftLight\\settings.json", localAppData);

    HANDLE file = CreateFileW(path, GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE, nullptr, OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL, nullptr);
    if (file == INVALID_HANDLE_VALUE) return true;

    char buf[8192]{};
    DWORD read = 0;
    BOOL ok = ReadFile(file, buf, sizeof(buf) - 1, &read, nullptr);
    CloseHandle(file);
    if (!ok || read == 0) return true;
    buf[read] = '\0';

    bool autoExit = strstr(buf, "\"AutoExitWhenSpotifyCloses\": true") != nullptr ||
                    strstr(buf, "\"AutoExitWhenSpotifyCloses\":true") != nullptr;
    bool notifDisabled = strstr(buf, "\"EnableNotifications\": false") != nullptr ||
                         strstr(buf, "\"EnableNotifications\":false") != nullptr;
    return !notifDisabled || !autoExit;
}

void SetTrayVisible(bool visible) {
    if (g_trayVisible == visible) return;
    g_trayVisible = visible;
    if (visible) {
        Shell_NotifyIconW(NIM_ADD, &g_nid);
    } else {
        Shell_NotifyIconW(NIM_DELETE, &g_nid);
    }
}

bool IsSupportedPlayerRunning() {
    HANDLE snap = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
    if (snap == INVALID_HANDLE_VALUE) return false;

    PROCESSENTRY32W pe{};
    pe.dwSize = sizeof(pe);
    bool found = false;

    if (Process32FirstW(snap, &pe)) {
        do {
            if (_wcsicmp(pe.szExeFile, L"Spotify.exe") == 0 ||
                _wcsicmp(pe.szExeFile, L"QQMusic.exe") == 0 ||
                _wcsicmp(pe.szExeFile, L"cloudmusic.exe") == 0) {
                found = true;
                break;
            }
        } while (Process32NextW(snap, &pe));
    }

    CloseHandle(snap);
    return found;
}

void CheckSpotifyState() {
    if (g_daemonExitEvent && WaitForSingleObject(g_daemonExitEvent, 0) == WAIT_OBJECT_0) {
        if (g_mainHwnd) DestroyWindow(g_mainHwnd);
        return;
    }

    bool keepAlwaysRunning = ShouldKeepMainAppAlwaysRunning();
    bool playerRunning = IsSupportedPlayerRunning();
    bool lyricsRunning = IsProcessRunning(L"DriftLight.exe");

    if (keepAlwaysRunning || playerRunning) {
        g_spotifyMissingTicks = 0;
        if (!lyricsRunning) {
            LaunchLyricsApp(!keepAlwaysRunning);
        }
        SetTrayVisible(false);
    } else {
        if (lyricsRunning) {
            g_spotifyMissingTicks++;
            if (g_spotifyMissingTicks >= 2) {
                SignalLyricsShutdown();
                g_spotifyMissingTicks = 0;
            }
        } else {
            g_spotifyMissingTicks = 0;
            if (!g_trayVisible) {
                SetTrayVisible(true);
                TrimMemory();
            }
        }
    }
}

void ShowContextMenu(HWND hwnd) {
    HMENU menu = CreatePopupMenu();
    if (!menu) return;

    AppendMenuW(menu, MF_STRING, kCmdOpenNow, L"立即打开 浮光 (DriftLight)");
    AppendMenuW(menu, MF_STRING | (IsAutoStartEnabled() ? MF_CHECKED : MF_UNCHECKED), kCmdAutoStart, L"开机自动启动守护");
    AppendMenuW(menu, MF_SEPARATOR, 0, nullptr);
    AppendMenuW(menu, MF_STRING, kCmdExit, L"退出守护");

    POINT pt{};
    GetCursorPos(&pt);
    SetForegroundWindow(hwnd);
    TrackPopupMenu(menu, TPM_RIGHTBUTTON | TPM_BOTTOMALIGN, pt.x, pt.y, 0, hwnd, nullptr);
    PostMessageW(hwnd, WM_NULL, 0, 0);
    DestroyMenu(menu);
}

LRESULT CALLBACK WndProc(HWND hwnd, UINT msg, WPARAM wp, LPARAM lp) {
    switch (msg) {
        case WM_TIMER:
            if (wp == kPollTimer) CheckSpotifyState();
            return 0;

        case kTrayMsg:
            if (lp == WM_RBUTTONUP || lp == WM_CONTEXTMENU) {
                ShowContextMenu(hwnd);
            } else if (lp == WM_LBUTTONDBLCLK) {
                LaunchLyricsApp(false);
            }
            return 0;

        case WM_COMMAND:
            switch (LOWORD(wp)) {
                case kCmdOpenNow:
                    LaunchLyricsApp(false);
                    break;
                case kCmdAutoStart:
                    ToggleAutoStart();
                    break;
                case kCmdExit:
                    DestroyWindow(hwnd);
                    break;
            }
            return 0;

        case WM_DESTROY:
            KillTimer(hwnd, kPollTimer);
            SetTrayVisible(false);
            PostQuitMessage(0);
            return 0;
    }
    return DefWindowProcW(hwnd, msg, wp, lp);
}

} // namespace

int WINAPI wWinMain(HINSTANCE hInst, HINSTANCE, PWSTR, int) {
    HANDLE mutex = CreateMutexW(nullptr, TRUE, kDaemonMutexName);
    if (!mutex || GetLastError() == ERROR_ALREADY_EXISTS) {
        if (mutex) CloseHandle(mutex);
        return 0;
    }

    WNDCLASSW wc{};
    wc.lpfnWndProc = WndProc;
    wc.hInstance = hInst;
    wc.lpszClassName = kWindowClass;
    RegisterClassW(&wc);

    HWND hwnd = CreateWindowExW(0, kWindowClass, L"DriftLight.Daemon", 0, 0, 0, 0, 0, HWND_MESSAGE, nullptr, hInst, nullptr);
    if (!hwnd) {
        ReleaseMutex(mutex);
        CloseHandle(mutex);
        return 1;
    }
    g_mainHwnd = hwnd;
    g_daemonExitEvent = CreateEventW(nullptr, FALSE, FALSE, kDaemonExitEvent);

    g_standbyIcon = LoadProjectIcon(hInst);

    g_nid.cbSize = sizeof(g_nid);
    g_nid.hWnd = hwnd;
    g_nid.uID = 1;
    g_nid.uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP;
    g_nid.uCallbackMessage = kTrayMsg;
    g_nid.hIcon = g_standbyIcon;
    wcscpy_s(g_nid.szTip, L"浮光 (DriftLight) 守护中");

    SetTrayVisible(true);
    CheckSpotifyState();
    SetTimer(hwnd, kPollTimer, 2000, nullptr);
    TrimMemory();

    MSG msg{};
    while (GetMessageW(&msg, nullptr, 0, 0) > 0) {
        TranslateMessage(&msg);
        DispatchMessageW(&msg);
    }

    if (g_daemonExitEvent) CloseHandle(g_daemonExitEvent);
    if (g_standbyIcon) DestroyIcon(g_standbyIcon);
    ReleaseMutex(mutex);
    CloseHandle(mutex);
    return 0;
}
