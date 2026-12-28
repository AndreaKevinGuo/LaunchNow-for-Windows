<p align="center">
  <img width="128" height="128" alt="LaunchNow" src="Assets/LaunchNow.png" />
</p>

<h1 align="center">LaunchNow for Windows</h1>

<p align="center">
  A modern, minimalist, native Windows 10 / 11 Launchpad inspired by macOS Launchpad &amp; <a href="https://github.com/AndreaKevinGuo/LaunchNow">LaunchNow for macOS</a>.
</p>

<p align="center">
  <a href="https://github.com/AndreaKevinGuo/LaunchNow-for-Windows/blob/main/LICENSE"><img src="https://img.shields.io/github/license/AndreaKevinGuo/LaunchNow-for-Windows" alt="License" /></a>
  <a href="#"><img src="https://img.shields.io/badge/platform-Windows%2010%20%2F%2011%20(x64)-0078D6.svg" alt="Platform" /></a>
  <a href="#"><img src="https://img.shields.io/badge/stack-C%23%20%7C%20.NET%2010%20%7C%20WinUI%203-512BD4.svg" alt="Tech Stack" /></a>
  <a href="https://github.com/AndreaKevinGuo/LaunchNow-for-Windows/releases/latest"><img src="https://img.shields.io/github/v/release/AndreaKevinGuo/LaunchNow-for-Windows" alt="Latest Release" /></a>
  <a href="https://github.com/AndreaKevinGuo/LaunchNow-for-Windows/releases"><img src="https://img.shields.io/github/downloads/AndreaKevinGuo/LaunchNow-for-Windows/total" alt="Downloads" /></a>
</p>

<p align="center">
  <a href="#readme-en">English</a> · <a href="#readme-zh">简体中文</a>
</p>

---

<a id="readme-en"></a>

## Overview

**LaunchNow for Windows** is a lightweight, native Windows Launchpad application built with **C# (.NET 10)**, **WinUI 3 (Windows App SDK)**, **Fluent Design System**, and GPU-accelerated **Windows Composition animations**. Modeled closely after [LaunchNow v2.0.0 for macOS](https://github.com/AndreaKevinGuo/LaunchNow), it delivers a fast, fluid, and refined app launcher with both **Classic Fullscreen** and **Modern Windowed** modes.

### ✨ Features

- **🎨 Dual Interface Modes**
  - **Classic Fullscreen Mode**: True borderless, edge-to-edge translucent glass Launchpad over your desktop with centered search pill, smooth open/close transitions, and click-empty-space to dismiss.
  - **Modern Windowed Mode**: Centered floating glass window with large GPU anti-aliased rounded corners, 8-edge resizing with remembered dimensions, soft window shadow, and automatic hide on focus loss.
- **🪟 Native Windows 11 Fluent Materials & Seamless Glass Folders**
  - Supports **Acrylic Glass (Thin / Base)** and **Mica / Mica Alt** with live **Material Opacity** control and automatic Dark / Light theme adaptation.
  - Subtle GPU drop shadows on app icons and search bar for crisp visual separation.
  - Open folders share the exact same translucent glass surface as the main Launchpad without tinted overlays.
- **📦 Native Start Menu & Microsoft Store App Scanning**
  - Automatically scans Windows Start Menu Programs folders (`%ProgramData%\Microsoft\Windows\Start Menu\Programs` and `%AppData%\Microsoft\Windows\Start Menu\Programs`) **and** Windows Apps (`shell:AppsFolder`), seamlessly discovering Microsoft Store / UWP / MSIX apps (Microsoft Store, Calculator, Photos, Terminal, Settings, etc.).
  - Reads localized Windows display names (`IShellItem`), extracts crisp high-DPI icons (`IShellItemImageFactory`), filters uninstallers/help links by default, supports custom scan folders, and tracks changes live via `FileSystemWatcher`.
- **📁 Spring-Loaded Folder Management & Continuous Drag Engine**
  - Smooth GPU spring animations when reordering icons within or across pages.
  - Drag an app onto another app or folder to create/add; hover for **2 seconds** (with a smooth rounded-rectangle GPU progress ring) to automatically create/open the folder and continue dragging directly inside.
  - Drag an app out of an open folder seamlessly onto the outer grid without dropping it, with auto-scroll near top/bottom folder edges and inline folder renaming.
  - **Lock Mode (`Alt` key)**: Hold `Alt` while dragging to lock surrounding icons in place for effortless folder creation and grouping.
- **🔍 Smart Offline Instant Search & Full IME Support**
  - Incrementally cached, relevance-ranked instant search across all apps, folder names, and apps inside folders.
  - Supports localized names, executable/English names, acronyms (e.g. `vsc`), offline Chinese Pinyin full + initials (e.g. `wx` / `weixin`, `jsq` / `jisuanqi`), and native Windows IME input (Chinese / Japanese / Korean).
- **🖱️ Hardware-Aware Precision Paging & Full Keyboard Navigation**
  - Win32 Raw Input (`WM_INPUT`) separates Windows Precision Touchpads (strictly 1 page per swipe with zero lockout on rapid consecutive swipes) from physical mouse wheels.
  - Full keyboard control: `Ctrl + F` (search), `Ctrl + ,` (Settings), `Ctrl + R` (rescan), `Ctrl + 1`–`9` (jump to page), `Tab` / `Shift+Tab`, Arrow keys, `Enter`, and `Esc`.
- **⚡ Lightweight Background Architecture & System Integration**
  - **Taskbar & System Tray Toggle**: Pin `LaunchNow` to the Windows Taskbar or use the optional System Tray icon — clicking toggles the window open/hidden instantly.
  - **Custom Global Hotkey Recorder**: Record any modifier + key combo or standalone Function key inside Settings.
  - **Launch at Login**: Native Windows startup integration with independent **Start silently in background** toggle.
  - Built for always-on low memory usage: disk PNG icon cache, warm first page with deferred neighbor realization, Reduce Motion support, and idle working-set trimming.
- **🛠️ Customization, Backup & Auto-Update**
  - Adjustable icon size, show/hide app names, scroll sensitivity, custom scanned folders, hidden apps manager (with icons & Pinyin search), pop-up modal confirmations, bilingual UI (`English` / `简体中文` / `Follow System`), portable JSON **Export / Import**, and built-in GitHub Releases update checker.

---

### 🚀 Getting Started

#### Option 1: Standalone Installer or Portable ZIP (Recommended)

1. Download either package from the [Releases page](https://github.com/AndreaKevinGuo/LaunchNow-for-Windows/releases/latest):
   - **Standalone Installer**: `LaunchNow_Setup_1.0.2_x64.exe` (one-click install / upgrade)
   - **Portable ZIP**: `LaunchNow_Portable_1.0.2_x64.zip` (unzip and run `LaunchNow\LaunchNow.exe` directly)
2. Both packages are **completely self-contained** (no need to separately install .NET 10 or Windows App Runtime).
3. Launch **LaunchNow** — pin it to your Taskbar, or configure **Launch at Login**, **Start silently in background**, and a **Global Hotkey** inside Settings (`Ctrl + ,`).

#### Option 2: Build from Source

**Requirements:**
- Windows 10 (build 19041+) or Windows 11 (x64)
- [.NET 10 SDK](https://dotnet.microsoft.com/)
- [Windows App Runtime 2.x](https://learn.microsoft.com/windows/apps/windows-app-sdk/downloads) (only needed for framework-dependent dev builds)

```powershell
# Restore & build Release x64
dotnet restore LaunchNow.csproj -r win-x64
dotnet build LaunchNow.csproj -c Release -p:Platform=x64

# Run directly (pass --background to start silently in the background)
.\bin\x64\Release\net10.0-windows10.0.22621.0\LaunchNow.exe
```

#### Build the Release Packages (Installer + Portable ZIP)

Requires [Inno Setup 6](https://jrsoftware.org/isinfo.php) (`winget install JRSoftware.InnoSetup`):

```powershell
powershell -ExecutionPolicy Bypass -File .\Installer\BuildInstaller.ps1
```

Both self-contained packages will be generated in `Release\`:
- `Release\LaunchNow_Setup_1.0.2_x64.exe` (Standalone Installer)
- `Release\LaunchNow_Portable_1.0.2_x64.zip` (Portable ZIP)

---

### ⌨️ Quick Usage

| Action | How |
|---|---|
| **Open / Toggle Launchpad** | Click the pinned Taskbar icon, System Tray icon, or press your Global Hotkey |
| **Launch an app** | Click the app icon or press `Enter` |
| **Rearrange icons** | Drag an app to a new slot or to the left/right page edge |
| **Create / Add to folder** | Drag one app onto another app or folder (hold **2s** to spring-open and place inside) |
| **Remove from folder** | Open the folder and drag the app outside, or right-click → Remove from Folder |
| **Lock Mode** | Hold `Alt` while dragging to keep surrounding icons locked in place |
| **Search** | Type directly (or `Ctrl + F`) — supports localized names, English, acronyms & Pinyin |
| **Turn pages** | Swipe touchpad, scroll mouse wheel, click page dots, `Tab` / `Shift+Tab`, or `Ctrl + 1`–`9` |
| **Keyboard navigation** | Arrow keys to move selection, `Enter` to launch |
| **Settings / Rescan** | `Ctrl + ,` opens Settings; `Ctrl + R` rescans installed apps |
| **Clear Search / Hide** | Press `Esc` (clears search first; press again to close folder or hide window) |

---

### 🗂️ Project Structure

```text
LaunchNow/
├── Assets/        # App icon (.ico / .png)
├── Helpers/       # GPU Composition animations, Raw Input page scroll, backdrop & window mode helpers
├── Installer/     # Inno Setup 6 script (LaunchNow.iss), Chinese locale, & one-click BuildInstaller.ps1
├── Models/        # AppItem, FolderItem, LaunchpadItem, AppSettings, LayoutSnapshot
├── Native/        # Win32 P/Invoke, Shell/AppsFolder interop, System Tray & single-instance IPC host
├── Services/      # App scanner, icon cache, Pinyin/instant search, store, persistence, localization, updater
└── Views/         # MainWindow, LaunchpadPage, LaunchpadTileControl, FolderOverlay, SettingsOverlay, WelcomeOverlay
```

---

<a id="readme-zh"></a>

## 简体中文简介

**LaunchNow for Windows** 是一款现代、简约、轻量的 Windows 10 / 11 原生类 macOS Launchpad 应用启动器，使用 **C# (.NET 10)**、**WinUI 3 (Windows App SDK)**、**Fluent Design System** 与 GPU 加速的 **Windows Composition 动画引擎**原生开发。应用在功能、交互与动画上深度对标 [macOS 版 LaunchNow v2.0.0](https://github.com/AndreaKevinGuo/LaunchNow)，并提供**经典全屏模式**与**现代窗口模式**两种形态。

### ✨ 核心特性

- **🎨 双模式界面**：支持**经典全屏模式**（真正无白边贴边全屏毛玻璃）与**现代窗口模式**（大圆角半透明悬浮窗口、八向自由缩放并记忆尺寸、窗口阴影与失焦自动隐藏）。
- **🪟 原生 Windows 11 材质与纯粹玻璃文件夹**：支持 **Acrylic 亚克力（Thin / Base）** 与 **Mica / Mica Alt** 材质、实时调节背景透明度、自动适配深色/浅色主题，图标与搜索框带有柔和立体阴影；展开的文件夹直接延续主窗口半透明毛玻璃背景。
- **📦 原生开始菜单 + Microsoft Store 应用扫描**：默认扫描 Windows 原生开始菜单程序目录及 `shell:AppsFolder`（完整覆盖 Microsoft Store、计算器、照片、终端、设置等 UWP / MSIX 应用），支持在设置中自定义扫描目录或开关 Store 应用扫描，自动提取高分图标与本地化名称，并实时监听安装/卸载变化。
- **📁 弹簧文件夹与连续拖拽引擎**：支持页内及跨页流畅排序；将应用拖到另一应用或文件夹上悬停 **2 秒**（带圆角矩形 GPU 进度环）自动新建/打开文件夹并继续在内部拖拽定位；支持将应用拖出文件夹继续放置到外层网格，按住 `Alt` 键可启用**锁定模式**方便归类整理。
- **🔍 离线即时搜索与完整中文输入法支持**：支持本地化名称、英文名/可执行文件名、首字母缩写（如 `vsc`）、离线中文全拼与拼音首字母（如 `wx` / `weixin`、`jsq`），原生兼容微软拼音等中文输入法（IME）。
- **🖱️ 硬件级精准翻页与全键盘操作**：基于 Win32 Raw Input 区分精准触控板与物理鼠标滚轮，实现单次滑动严格翻一页且连续快滑无卡顿；支持 `Ctrl+F` 搜索、`Ctrl+,` 设置、`Ctrl+R` 重新扫描、`Ctrl+1~9` 跳页、方向键选择与 `Enter` 启动。
- **⚡ 轻量后台常驻与系统集成**：支持固定到任务栏点击切换显示/隐藏、系统托盘图标、自定义全局快捷键录制器、原生开机自启与静默后台启动；内置磁盘图标缓存、首页常驻预热与闲置内存整理。
- **🛠️ 深度定制、备份与自动检查更新**：支持图标大小调节、隐藏应用管理、自定义扫描文件夹、居中弹窗反馈、中英双语界面、JSON 布局配置导出/导入以及 GitHub Releases 更新检查。

### 🚀 安装与使用

1. **直接安装或绿色便携版（推荐）**：前往 [Releases 页面](https://github.com/AndreaKevinGuo/LaunchNow-for-Windows/releases/latest) 下载：
   - **独立安装包**：`LaunchNow_Setup_1.0.2_x64.exe`（双击一键安装/覆盖升级）
   - **绿色便携版**：`LaunchNow_Portable_1.0.2_x64.zip`（解压后直接运行 `LaunchNow\LaunchNow.exe`）
   两种包均已内置独立运行时，无需额外安装 .NET 或 Windows App Runtime。
2. **源码编译与打包**：
   - 环境要求：Windows 10 (19041+) / Windows 11 (x64)、[.NET 10 SDK](https://dotnet.microsoft.com/)。
   - 命令行构建：`dotnet build LaunchNow.csproj -c Release -p:Platform=x64`
   - 一键构建安装包与绿色便携 ZIP（需安装 [Inno Setup 6](https://jrsoftware.org/isinfo.php)）：`powershell -ExecutionPolicy Bypass -File .\Installer\BuildInstaller.ps1`

---

### 🔗 Related Project

- macOS version: [AndreaKevinGuo/LaunchNow](https://github.com/AndreaKevinGuo/LaunchNow)

### 📄 License

This project is licensed under the **GNU General Public License v3.0** — see the [LICENSE](LICENSE) file for details.
