<div align="center">

<img src="assets/icon.png" alt="DriftLight Logo" width="96" height="96" />

# DriftLight

**An airy, ultra-lightweight native Windows Dynamic Island lyrics utility.**

*Roadmap: evolving into a lightweight **Windows Dynamic Island notification popup**.*

[![License](https://img.shields.io/badge/License-Apache_2.0-blue.svg)](#license--copyright)
[![Platform](https://img.shields.io/badge/Platform-Windows_10%2F11_x64-0078D6.svg)](#)
[![Daemon](https://img.shields.io/badge/Daemon-Native_Win32-emerald.svg)](#key-features)
[![UI](https://img.shields.io/badge/UI-.NET_8_WPF-0EA5E9.svg)](#)

[简体中文](README.md) · **English**

</div>

---

## ✨ Overview

**DriftLight** (Chinese name: **浮光**) is a minimal, translucent, ad-free native Windows desktop app with **zero browser engine overhead** (no Electron).

The current release focuses on **pure lyrics display** for **Spotify, QQ Music, and NetEase Cloud Music**, offering only the **Dynamic Island** pill and **Fullscreen Lyrics**. It uses a **dual-process architecture** so background residency stays feather-light.

> **Roadmap**: While keeping its tiny memory footprint, DriftLight is planned to expand into a **Windows Dynamic Island notification popup** handling media, system status, and lightweight alerts.

---

## 🚀 Key Features

### 1. Two Pure Lyrics Modes
- **Dynamic Island**
  - A sleek, frosted capsule or top-edge liquid notch displaying mini album art and bilingual lyrics.
  - **Hover-to-Hide & Click-Through**: Automatically fades out and enables `WS_EX_TRANSPARENT` when hovered so it never blocks browser tabs or title bars; smoothly returns when the cursor leaves.
  - **Auto-Hide on Pause**: Hides while playback is paused or idle and reappears when music resumes.
  - **Fullscreen Yield**: Automatically tears down the island when Fullscreen Lyrics opens and restores it upon exit.
- **Fullscreen Lyrics**
  - Low-resolution Gaussian-blurred album art ambient background with smooth centered scrolling lyrics.
  - Click any line to seek, press `Space` to play/pause, `Esc` to exit, and fine-tune per-track timing offsets.
  - Toggle off the left album panel for a pure minimalist centered lyrics view.

### 2. Word-by-Word Karaoke Highlighting
- Prefers **NetEase Cloud Music native YRC** word-level timestamps down to the millisecond.
- Smoothly estimates word progression by character weight and line duration for LRC sources (QQ Music, LRCLIB), so **every song gets fluid highlighting**.
- Uses pre-frozen 17-step gradient brushes (zero per-frame allocations) and animates only the active line for minimal CPU/RAM usage.

### 3. Dual-Process Feather-Light Daemon
- **`DriftLight.Daemon.exe`** (native C++/Win32 daemon with a .NET WinForms fallback):
  - Detects when **Spotify / QQ Music / NetEase Cloud Music** launches → starts `DriftLight.exe` automatically and hides its own tray icon (no duplicate icons).
  - Detects when the player exits → signals a graceful shutdown to `DriftLight.exe`, releasing all UI memory immediately.
- Closing Fullscreen Lyrics or Settings destroys the window and trims the working set (`SetProcessWorkingSetSize`).

### 4. Login-Free SMTC + Multi-Source Lyrics + Auto Simplified Chinese
- **Windows SMTC**: Zero configuration, no login, no API keys required; includes high-precision local timeline interpolation (timer sleeps when paused).
- **Multi-Source Switching** (via tray menu or Settings, refreshes the current song immediately):
  - `Auto (QQ Music → NetEase → LRCLIB)`
  - `QQ Music`
  - `NetEase Cloud Music`
  - `LRCLIB`
- **Native Traditional-to-Simplified Conversion**: Uses Windows `LCMapStringEx` (automatically skipping Japanese tracks containing kana) with zero external dependencies.
- **Local Disk Cache**: Cached per source preference at `%LocalAppData%\DriftLight\cache\`.

### 5. Real-Time Settings Window
Right-click the system tray icon → **「设置...」** (Settings); every tweak previews live:
- **Dynamic Island**: Toggle on/off, top-edge drop mode, hover-to-hide, hide when paused, album art toggle, lock position, scale (`0.70x ~ 1.80x`), max width, font size, opacity, top margin.
- **Fullscreen Lyrics**: Album panel toggle, font size, background blur radius, background brightness.
- **General & Watcher**: Lyrics source, bilingual translation toggle, timing offset, auto-start daemon on login, auto-exit when player closes, clear cache, reset defaults.

---

## ⚡ Quick Start

1. Open the `dist\` folder and launch **`DriftLight.Daemon.exe`**.
2. Right-click the system tray icon and enable auto-start on login.
3. Open or close Spotify, QQ Music, or NetEase Cloud Music as usual — lyrics launch and exit automatically. Double-click the tray icon to toggle Fullscreen Lyrics.

---

## 🏗️ Repository Layout

```text
DriftLight/
├── DriftLight.slnx                      # .NET Solution
├── publish.ps1                          # One-click publish script (outputs to dist\)
├── assets/
│   ├── app.ico                          # Multi-size Windows icon
│   ├── icon.png                         # Main app logo image
│   └── donation/                        # Tip QR codes
├── dist/                                # Published binaries
│   ├── DriftLight.Daemon.exe            # Ultra-light background daemon
│   └── DriftLight.exe                   # Main lyrics app
└── src/
    ├── DriftLight.Daemon.Native/        # Native C++/Win32 daemon source
    │   ├── main.cpp
    │   └── app.rc
    ├── DriftLight.Daemon/               # .NET WinForms fallback daemon
    │   └── Program.cs
    └── DriftLight/                      # Main app source (WPF + WinRT SMTC)
        ├── App.xaml / App.xaml.cs       # Lifecycle, tray menu & view coordination
        ├── Models/
        │   ├── AppSettings.cs           # Settings persistence & auto-start
        │   └── MediaModels.cs           # Track, lyric line & word timing models
        ├── Services/
        │   ├── SmtcService.cs           # Windows SMTC listener & interpolation
        │   ├── LyricsProvider.cs        # QQ Music / NetEase (YRC) / LRCLIB + cache
        │   ├── LyricsTranslator.cs      # Bilingual translation backfill
        │   ├── LrcParser.cs             # YRC & LRC parser / word estimator
        │   ├── ChineseConverter.cs      # Win32 native TC-to-SC conversion
        │   ├── WordHighlightRenderer.cs # Zero-allocation karaoke renderer
        │   ├── Win32Helper.cs           # Click-through, cursor & memory trim
        │   ├── ImageHelper.cs           # Bounded cover art decoder
        │   └── TrayIconFactory.cs       # Tray icon loader & fallback
        └── Views/
            ├── DynamicIslandWindow.xaml(.cs)    # Dynamic Island pill
            ├── FullscreenLyricsWindow.xaml(.cs) # Fullscreen lyrics view
            └── SettingsWindow.xaml(.cs)         # Live settings window
```

---

## 🛠️ Build & Package

Requires Windows 10/11 and [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) (or newer). MSVC Build Tools are optional to compile the native C++/Win32 daemon (`publish.ps1` falls back to the .NET daemon automatically if MSVC is unavailable).

```powershell
# Build the solution
dotnet build .\DriftLight.slnx -c Release

# Publish binaries to dist\
powershell -ExecutionPolicy Bypass -File .\publish.ps1
```

---

## 🤝 Contributing

Contributions are warmly welcome! Feel free to open Issues, propose ideas (especially for the upcoming **Windows Dynamic Island notification popup**), and submit Pull Requests.

### Filing Issues
- When reporting a bug, please include your **Windows version**, **music player**, **steps to reproduce**, and relevant lines from `%LocalAppData%\DriftLight\error.log` (if present).
- For feature requests, describe the use case and desired interaction so we can design the lightest possible solution together.

### Submitting Pull Requests
1. Fork the repository and create a branch from `main` (e.g., `feat/xxx` or `fix/xxx`).
2. Keep changes **lean and focused**: avoid heavy third-party dependencies, and make sure windows/timers are disposed cleanly to preserve low memory usage.
3. Verify the build succeeds locally (`powershell -ExecutionPolicy Bypass -File .\publish.ps1`).
4. Write a clear commit message and PR description explaining the motivation and how you tested it.

If you find DriftLight helpful, please give it a ⭐ Star!

---

## 📄 License & Copyright

Copyright © 2026 **素曜 (Suyao)**. All rights reserved.

This project is licensed under the **Apache License 2.0**.

You are free to use, modify, and contribute. Redistribution or derivative works must retain the copyright attribution (**素曜 / Suyao**), and may not use the official "浮光 / DriftLight" brand name as the product title without prior authorization.

---

## 🍗 Support the Author

If DriftLight makes your listening experience a little nicer, consider buying the author a drumstick to support ongoing maintenance and the upcoming Windows Dynamic Island notification popup!

| WeChat | Alipay |
| :---: | :---: |
| <img src="assets/donation/reward-wx.png" alt="WeChat Tip QR" width="216"> | <img src="assets/donation/reward-alipay.jpg" alt="Alipay Tip QR" width="196"> |
