<p align="center">
  <img src="Assets/app.png" alt="Smart DE Logo" width="96" />
</p>

<h1 align="center">Smart DE (Alpha)</h1>

<p align="center">
  <strong>A modern, customizable Desktop Environment, File Manager &amp; WSL Integration Shell for Windows 11 / 10</strong><br/>
  Top Bar • Animated Dock • Built-in File Manager • WSL Desktop Environment • Multi-Tab Terminal • Desktop Fences • Live Wallpapers
</p>

<p align="center">
  <img src="https://img.shields.io/badge/Version-19.9.88--alpha-F59E0B?style=flat-square" alt="Version 19.9.88 Alpha" />
  <img src="https://img.shields.io/badge/Status-Alpha-EF4444?style=flat-square" alt="Alpha Release" />
  <img src="https://img.shields.io/badge/Platform-Windows%2010%2F11%20x64-0EA5E9?style=flat-square" alt="Windows x64" />
  <img src="https://img.shields.io/badge/.NET-11.0%20WPF-6366F1?style=flat-square" alt=".NET 11 WPF" />
</p>

> [!WARNING]
> **Alpha Software (`v19.9.88-alpha`)**: Smart DE is currently in **Alpha**. Features are actively evolving and may change between builds. Always run the installer/app with Administrator privileges (required for system-wide shell, WSL connector, and disk/service operations).

---

## Screenshots

### Desktop, Top Bar, Smart Stacks & Bundled Tools
![Smart DE Desktop Overview](docs/screenshots/desktop-overview.png)

### Top Bar Detail (Workspaces, Tray Icons, System Capsule & User Profile)
![Smart DE Top Bar](docs/screenshots/topbar.png)

### Settings, Themes & Classic/Modern Layouts
![Smart DE Settings and Themes](docs/screenshots/settings-themes.jpg)

---

## App Functions & Features

### 1. Built-in File Manager (`Smart DE Files`) & Windows Explorer Replacement
- Optional full **Windows Explorer Replacement** (`Replace Windows Explorer with Built-in File Manager` in Settings → Tray & Shell).
- Movable, resizable, maximizable, TopBar/Dock-aware window with **Nano Banana** glossy transparent icons.
- **Browsing & Productivity**: Tabs, Dual-Pane Split View, Quick Access pinning for folders & files, single-click select + double-click open, multi-select `SelectionBar`, inline rename, breadcrumb navigation (including `\\wsl.localhost\...` UNC paths), and full right-click context menu.
- **Built-in Power Tools**: QuickLook Preview (`Space`), `::ZIP::` archive browser, `::TAG::` file tagging, `::SMART::` smart filters, `::RECYCLE_BIN::`, Git branch/status badges, SHA-256 verifier, File Split/Merge, ISO mount, Line Diff, and Wi-Fi QR share.
- **WSL File Integration**: Installed WSL distros appear in the sidebar (`WSL: <distro>`), plus **Open in WSL Terminal**, **Open in WSL Linux App**, and **Link Folder into WSL (`~`)** in context menus.

### 2. WSL Desktop Environment & Linux Connector (`smartde-wsl-connector`)
- **`.deb` & `.rpm` Linux Connector Packages** (bundled in the Windows installer and installable as `root` from **Settings → Tray & Shell** or `--install-wsl-connector`):
  - Forces **`SmartDE`** as the default Linux Desktop Environment (`/etc/environment`, `/etc/environment.d/99-smartde.conf`, `/etc/profile.d/smartde-wsl.sh`, `/usr/share/xsessions/smartde.desktop`, `~/.dmrc`, and `systemd --user`).
  - Syncs Smart DE's Dark/Light mode and Accent colors to **GTK 3 / GTK 4** and **KDE / Qt**, keeping Minimize/Maximize/Close window controls visible.
  - Bridges Linux `notify-send` / `smartde-wsl-connector notify` notifications into Smart DE's Notification Center and forwards Linux URLs/paths to Windows via `smartde-wsl-open`.
- **WSL Control Center (`WSL` Pill in Top Bar)**:
  - Live WSLg diagnostics (`GPU`, `Audio`, `Wayland`), IPv4 address, RAM/Load, and `ext4.vhdx` disk size.
  - Start/Stop/Restart/Shutdown WSL distros, launch normal or **Root Shell**, **Backup `.tar`**, **Clone**, **Move Drive**, **Unregister**, and **Compact VHDX** (`fstrim` + `diskpart`).
  - **Listening Ports** (`localhost:<port>`), **Docker / Podman** container controls, **Systemd** service toggles, **USB (`usbipd`)** attach/detach, **Package Installer/Updater/Cleaner** (`apt`/`dnf`/`pacman`), **Startup Commands**, **Shared Env Vars**, **Default User Switcher**, **Top Linux Processes (`kill -9`)**, and **System Logs (`journalctl`/`dmesg`)**.
- **WSL App Menu & Resize Assist**: Discovers Linux `.desktop` apps in the App Menu, supports pinning/creating Desktop `.lnk` shortcuts, applies per-distro color-coded window borders, and enables smooth mouse edge/corner resizing (`WslgResizeAssistService`).

### 3. Multi-Tab Dropdown Terminal (`Ctrl+` `)
- **PowerShell**, **CMD**, and **WSL** (`Auto`, `bash`, `zsh`, `fish`, `tmux` presets) with `python3` PTY allocation across Ubuntu and Fedora Remix.
- **`Tab` Autocomplete** for commands, Windows/WSL paths, and history.
- **Persistent History** (`terminal_history.json`) with **`Ctrl+R`** / **History** search popup, masked **`PasswordBox`** input for `sudo`/password prompts, split pane, and **`Ctrl+Shift+V`** / drag-and-drop Windows-to-WSL path translation.

### 4. Modern Top Bar, Animated Dock & Start Menu
- **2-Row Top Bar**: Workspaces (`WS 1–3`) with snapshots, auto-tiling, CPU/RAM/Net Speed monitor, Weather, Media HUD, Timer, Ambient Focus Sound Generator, System Tray, Bluetooth, Wi-Fi, Volume/Mixer, Quick Tools (Screenshot, Color Picker, Clipboard History with OCR & QR, File Drop Shelf, Scratchpad, Flipper Login), Quick Settings, Focus/DND, and Notification Center.
- **Animated Dock**: Hover magnification, live DWM window thumbnails, launch bounce, Jump Lists, Always-on-Top & Opacity toggles, and drag-and-drop pinning.
- **Start Menu & Spotlight Search**: Categorized apps + Recent Apps, unit/currency/math/base64/hash/QR/port/process quick actions, plus `wsl:`, `apt:`, `dnf:`, and `wslfind:` Linux commands.

### 5. Themes, Classic Retro Mode & Desktop Fences
- Multiple curated palettes + custom colors, **Modern** and **Classic Retro** (Light & Dark) window layouts, **Desktop Fences**, **Emoji Folder Icon**, **AES-256 File Vault**, and **Live Canvas / HTML / Video Wallpapers**.

---

## Installation (Alpha)

1. Download **`SmartDE-v19.9.88-Setup.exe`** from the [Releases](../../releases) page.
2. Run the installer (runs elevated as Administrator) and optionally check **Install Smart DE WSL Connector (.deb / .rpm) into WSL distros**.
3. Launch **Smart DE** (runs as Administrator).

### Build from Source

```powershell
dotnet restore -r win-x64
dotnet publish GrouvyaDesktop.csproj -c Release -r win-x64 --self-contained true --no-restore -p:PublishSingleFile=true -p:IncludeAllContentForSelfExtract=true -o publish/win-x64-v19.9.88
```

To compile the Inno Setup installer:

```powershell
iscc installer.iss
```

---

## Author & Links

Created by **Grouvya!** (Lucerne, Switzerland)  
- Website, apps & music: https://grouvya.site  
- Donate: https://www.revolut.me/grouvya
