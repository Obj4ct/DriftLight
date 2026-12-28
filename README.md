<div align="center">

<img src="assets/icon.png" alt="浮光 DriftLight Logo" width="96" height="96" />

# 浮光（DriftLight）

**轻盈通透、超低内存占用的 Windows 原生灵动岛歌词工具**

*后续将持续演进为轻盈的 **Windows 灵动岛通知弹窗** 桌面组件*

[![License](https://img.shields.io/badge/License-Apache_2.0-blue.svg)](#开源协议与版权声明)
[![Platform](https://img.shields.io/badge/Platform-Windows_10%2F11_x64-0078D6.svg)](#)
[![Daemon](https://img.shields.io/badge/Daemon-Native_Win32-emerald.svg)](#核心特性)
[![UI](https://img.shields.io/badge/UI-.NET_8_WPF-0EA5E9.svg)](#)

**简体中文** · [English](README.en.md)

</div>

---

## ✨ 产品定位

**浮光（DriftLight）** 是一款为 Windows 打造的极简、轻盈、无广告、零浏览器内核（非 Electron）的原生桌面工具。

当前版本聚焦于 **音乐歌词体验**——支持 **Spotify / QQ 音乐 / 网易云音乐**，仅保留最纯粹的 **灵动词岛** 与 **全屏歌词**；架构上采用**双进程分离设计**，确保常驻后台轻若浮光。

> **演进路线图**：在保持极致轻盈与低内存的前提下，浮光（DriftLight）计划逐步升级为 **Windows 灵动岛通知弹窗**，承接音乐播放、系统状态与轻量通知提示。

---

## 🚀 核心特性

### 1. 纯粹的两种歌词形态
- **灵动词岛（Dynamic Island）**
  - 屏幕顶部居中黑色磨砂胶囊 / 贴顶液态刘海雨滴形态，显示专辑小封面与双语歌词。
  - **仿 Lyricify 悬浮隐藏**：鼠标移入灵动词岛区域自动平滑隐藏并开启点击穿透（`WS_EX_TRANSPARENT`），不遮挡浏览器标签页与窗口标题栏；移开自动恢复。
  - **暂停自动隐藏**：播放器暂停或未播放时自动隐藏，恢复播放自动显示。
  - **全屏自动避让**：打开全屏歌词时自动销毁灵动词岛，退出全屏后自动恢复。
- **全屏歌词（Fullscreen Lyrics）**
  - 低分辨率高斯模糊专辑封面氛围背景 + 平滑居中滚动歌词。
  - 支持点击任意歌词行跳转播放进度、空格键播放/暂停、`Esc` 快速退出，以及单曲时间轴偏移微调。
  - 支持关闭左侧专辑面板，切换为极简纯文字居中模式。

### 2. 逐字歌词（卡拉 OK 式高亮推进）
- 优先拉取**网易云音乐原生逐字时间戳（YRC）**，精确到每个字的起止毫秒。
- 对 QQ 音乐、LRCLIB 等逐行 LRC 歌词，自动按字符权重与行间隔生成平滑逐字推进，**所有歌曲均支持逐字高亮**。
- 采用预冻结 17 级渐变画刷（运行时零对象分配），仅对当前活跃行逐字渲染，保持极低内存与 CPU 占用。

### 3. 双进程极轻守护架构
- **`DriftLight.Daemon.exe`**（原生 C++ / Win32 后台守护，亦提供 .NET WinForms 回退版本）：
  - 检测到 **Spotify / QQ 音乐 / 网易云音乐** 启动 → 自动拉起 `DriftLight.exe` 并隐藏自身托盘图标（避免双图标）。
  - 检测到播放器关闭 → 发送优雅退出信号关闭 `DriftLight.exe`，彻底释放全部 UI 内存，切回待机状态。
- 关闭全屏歌词或设置窗口时直接销毁窗口并裁剪工作集内存（`SetProcessWorkingSetSize`）。

### 4. 免登录 SMTC + 多源歌词 + 自动简体中文
- **Windows SMTC**：零配置、免登录、免申请 API Key，内置高精度本地时间轴插值（暂停时自动休眠定时器）。
- **多源一键切换**（托盘菜单 / 设置窗口均可切换并立即刷新当前歌曲）：
  - `自动 (QQ音乐 → 网易云 → LRCLIB)`
  - `QQ 音乐`
  - `网易云音乐`
  - `LRCLIB`
- **原生繁转简**：调用 Windows 系统 `LCMapStringEx` 自动将中文歌词与翻译转为简体中文（自动跳过含假名的日语歌曲），零第三方依赖。
- **本地磁盘缓存**：已获取歌词按音源分别缓存至 `%LocalAppData%\DriftLight\cache\`。

### 5. 实时设置窗口
右键系统托盘图标 → **「设置...」**，所有调节实时预览生效：
- **灵动词岛**：启用开关、贴顶雨滴模式、悬浮隐藏、暂停隐藏、专辑封面显示、锁定位置、整体大小缩放（`0.70x ~ 1.80x`）、最大宽度、字号、背景不透明度、顶部边距。
- **全屏歌词**：左侧封面控制栏开关、歌词字号、背景模糊强度、背景封面亮度。
- **通用与监听**：歌词源切换、双语翻译开关、歌词时间轴偏移、开机自启守护、播放器关闭自动退出、清空歌词缓存、恢复默认设置。

---

## ⚡ 快速开始

1. 进入 `dist\` 目录，双击运行 **`DriftLight.Daemon.exe`**。
2. 右键系统托盘图标，勾选 **「开机自动启动守护」**。
3. 正常打开/关闭 Spotify、QQ 音乐或网易云音乐，即可自动显示与退出歌词；双击托盘图标可快速打开/关闭全屏歌词。

---

## 🏗️ 项目结构

```text
DriftLight/
├── DriftLight.slnx                      # .NET 解决方案
├── publish.ps1                          # 一键编译发布脚本（输出到 dist\）
├── assets/
│   ├── app.ico                          # 应用图标（多尺寸 ICO）
│   ├── icon.png                         # 应用主视觉图标
│   └── donation/                        # 赞赏二维码
├── dist/                                # 编译发布产物
│   ├── DriftLight.Daemon.exe            # 超轻量后台守护进程
│   └── DriftLight.exe                   # 浮光主程序
└── src/
    ├── DriftLight.Daemon.Native/        # 原生 C++/Win32 守护进程源码
    │   ├── main.cpp
    │   └── app.rc
    ├── DriftLight.Daemon/               # 守护进程 .NET 回退实现（WinForms）
    │   └── Program.cs
    └── DriftLight/                      # 主程序源码（WPF + WinRT SMTC）
        ├── App.xaml / App.xaml.cs       # 应用生命周期、托盘菜单与视图调度
        ├── Models/
        │   ├── AppSettings.cs           # 配置持久化与开机自启
        │   └── MediaModels.cs           # 曲目、歌词行与逐字时间模型
        ├── Services/
        │   ├── SmtcService.cs           # Windows SMTC 监听与时间插值
        │   ├── LyricsProvider.cs        # QQ音乐 / 网易云(YRC) / LRCLIB 聚合与缓存
        │   ├── LyricsTranslator.cs      # 双语翻译补充
        │   ├── LrcParser.cs             # YRC 逐字解析与 LRC 解析/逐字估算
        │   ├── ChineseConverter.cs      # Win32 原生繁转简
        │   ├── WordHighlightRenderer.cs # 零分配逐字高亮渲染器
        │   ├── Win32Helper.cs           # 窗口穿透、鼠标检测与内存裁剪
        │   ├── ImageHelper.cs           # 限尺寸封面解码
        │   └── TrayIconFactory.cs       # 托盘图标加载与回退生成
        └── Views/
            ├── DynamicIslandWindow.xaml(.cs)    # 灵动词岛
            ├── FullscreenLyricsWindow.xaml(.cs) # 全屏歌词
            └── SettingsWindow.xaml(.cs)         # 实时设置窗口
```

---

## 🛠️ 构建与打包

环境要求：Windows 10/11 + [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)（或更高版本）。如需编译原生 C++/Win32 守护进程，还需安装 MSVC Build Tools（未检测到时脚本会自动回退至 .NET 版守护进程）。

```powershell
# 编译解决方案
dotnet build .\DriftLight.slnx -c Release

# 一键发布到 dist\ 目录
powershell -ExecutionPolicy Bypass -File .\publish.ps1
```

---

## 🤝 贡献指南

非常欢迎大家一起把 **浮光（DriftLight）** 打磨得更轻盈、更好用！欢迎提交 Issue、建议新功能（特别是 Windows 灵动岛通知弹窗相关创意）与 Pull Request。

### 提交 Issue
- 反馈 Bug 时，请尽量附上：**Windows 版本**、**使用的播放器**、**复现步骤**，以及 `%LocalAppData%\DriftLight\error.log` 中的相关日志（如有）。
- 功能建议可直接描述使用场景与期望交互，便于一起讨论最优的轻量化实现。

### 提交 Pull Request
1. Fork 本仓库并从主分支创建特性分支（如 `feat/xxx` 或 `fix/xxx`）。
2. 保持改动**克制、轻盈**：尽量避免引入重量级第三方依赖，新增 UI/定时器时注意关闭销毁与内存回收。
3. 在本地确认编译通过且运行正常（`powershell -ExecutionPolicy Bypass -File .\publish.ps1`）。
4. 提交清晰的 Commit 信息与 PR 说明，阐述改动动机与测试情况。

如果这个项目对你有帮助，欢迎点一个 ⭐ Star！

---

## 📄 开源协议与版权声明

Copyright © 2026 **素曜 (Suyao)**. All rights reserved.

本项目采用 **Apache License 2.0** 开源协议发布。

欢迎使用、修改与贡献；二次开发或分发时请保留版权声明（**素曜 (Suyao)**），且未经授权不得使用“浮光 / DriftLight”官方商标名称作为产品标题。

---

## 🍗 给作者加鸡腿

如果浮光（DriftLight）陪伴了你的日常听歌时光，欢迎请作者吃个鸡腿，鼓励持续维护与升级 Windows 灵动岛通知弹窗！

| 微信 | 支付宝 |
| :---: | :---: |
| <img src="assets/donation/reward-wx.png" alt="微信赞赏码" width="216"> | <img src="assets/donation/reward-alipay.jpg" alt="支付宝赞赏码" width="196"> |
