<p align="center">
  <img src="Assets/app.png" alt="Smart DE Logo" width="96" />
</p>

<h1 align="center">Smart DE (Alpha)</h1>

<p align="center">
  <strong>A modern, customizable Desktop Environment, File Manager &amp; WSL Integration Shell for Windows 11 / 10</strong><br/>
  Top Bar • Animated Dock • Built-in File Manager • WSL Desktop Environment • Multi-Tab Terminal • Desktop Fences • Live Wallpapers
</p>

<p align="center">
  <img src="https://img.shields.io/badge/Version-19.9.246-6366F1?style=flat-square" alt="Version 19.9.246" />
  <img src="https://img.shields.io/badge/Status-Alpha-EF4444?style=flat-square" alt="Alpha Release" />
  <img src="https://img.shields.io/badge/Platform-Windows%2010%2F11%20x64-0EA5E9?style=flat-square" alt="Windows x64" />
  <img src="https://img.shields.io/badge/.NET-11.0%20WPF-6366F1?style=flat-square" alt=".NET 11 WPF" />
  <img src="https://img.shields.io/badge/Graphics-Direct3D%20GPU%20Accelerated-10B981?style=flat-square" alt="Direct3D GPU Accelerated" />
</p>

> [!WARNING]
> **Alpha Software (`v19.9.246`)**: Smart DE is currently in **Alpha**. Features are actively evolving and may change between builds. The installer requests administrator approval for installation. Smart DE itself runs with your normal account privileges and requests elevation for actions that need it, such as installing the watchdog service or launching an app as administrator. Setup also offers an optional clean-start task that removes Smart DE settings and saved customizations for the current user.

---

## Watch Smart DE in action

[![Watch the Smart DE preview video on YouTube](https://img.youtube.com/vi/dgKOror8O0Q/maxresdefault.jpg)](https://www.youtube.com/watch?v=dgKOror8O0Q)

## Screenshots

### Desktop, Top Bar, Smart Stacks & Today Widgets
![Smart DE Desktop Overview](docs/screenshots/desktop-overview.png)

### Smart DE Files & AI Abstract Animated Background
![Smart DE File Manager](docs/screenshots/file-manager.png)

### Top Bar Detail (Workspaces, Tray Icons, System Capsule & User Profile)
![Smart DE Top Bar](docs/screenshots/topbar.png)

### All 20 Themes (WCAG Verified · OKLab Background-Aware Adaptive Text)
![Smart DE All 20 Themes](docs/screenshots/all-themes.png)
![Smart DE Ember Themes](docs/screenshots/ember-themes.png)

### What's new in v19.9.246

- Files has more reliable renaming, split-view shortcuts, undo and ZIP handling. Deleting from drives without a Recycle Bin asks first.
- The dock minimizes the active app on click, keeps icons in a stable order and matches Store apps to their pins.
- The terminal keeps output from quick commands and starts interactive WSL programs. WSL Control reports diagnostics correctly.
- Adaptive text, window sizing, the Start menu, window management, the top bar, desktop icons and Settings received many fixes.

[Download the Windows x64 installer](https://github.com/Grouvya/SmartDE/releases/download/v19.9.246/SmartDE-v19.9.246-Setup-Ember.exe) · [Full changelog](CHANGELOG.md)

### What's New in `v19.9.221`
- **Real-Time Background-Aware Text (`AdaptiveTextService`)**: Automatically adapts foreground colors across windows, cards, buttons, popups, tooltips, and **`RichTextBox` terminal output** using exact WCAG luminance (`<= 0.179`) crossover, gentle OKLab chroma inversion, `DrawingBrush` theme base resolution, `Brush.Opacity` handling, double-buffered screen sampling, and font preservation for monospace/icon/emoji fonts.
- **File Manager Cross-Process Persistence**: Tags, tab presets, folder emojis, smart filters, network shares, and Quick Access pins now persist atomically in `%APPDATA%\GrouvyaDesktop\filemanager_state.json` with `OrdinalIgnoreCase` lookups and trailing-slash normalization—so standalone File Manager and the main shell never overwrite each other.
- **Terminal TUI & Scheme Cleanup**: Auto-switches WSL `debconf`/`whiptail`/`dialog` programs into the upgraded `VirtualTerminalScreen` (DEC Special Graphics box-drawing, `VPA`/`HPA`/`DECSTBM`/`IL`/`DL`, `>= 80` cols, blinking `█` cursor, manual **F7** override). Removed redundant terminal color schemes in favor of unified `ThemeEngine` + `AdaptiveTextService` styling.
- **WSL Connector `19.9.221`**: Switched installer to `sh -s` over `stdin` (fixing `dash` `exit=2` on paths with spaces in Ubuntu/Kali), fixed `RunConnectorCommand` and `/etc/wsl.conf` stdout/stderr redirection, fixed `.deb` `smartde-wsl-open` `$1` escaping, hardened `WslPickerBridgeService` (request-ID validation, `SemaphoreSlim` queueing, atomic writes), synced `ConnectorVersion = "19.9.221"` to eliminate redundant startup reinstalls, and verified `exit=0` across `Ubuntu`, `kali-linux`, and `fedoraremix`.
- **Stability & Crash Fixes**: Guarded `FindAncestor<T>`, `FindAncestorScrollViewer`, `CollectChildText`, `IndexSettingControls`, and `ApplyCompactSettingsLayout` against non-visual `ContentElement`/`Run` inputs; guarded `BtnWslPill.PointToScreen` and `_wslControlWindow` reuse; fixed `flyoutClockTimer` and `ToastBannerWindow` timer leaks; added missing `catch` in `AniviaKM180Light.RefreshDevices`; fixed `QuickLookWindow` SHA-256 toast filename capture; fixed `App.xaml` `CheckBox`/`MenuItem` `Background="Transparent"` (fixing WPF `Aero2` black-text regression).
- **Stress Test Verified**: Built-in `--stress-test` suite passed with exit code `0` (`13.4 s`, `244` apps indexed, WinRT WiFi `Allowed`, 0 crashes).

### Terminal Improvements
- Fixed arrow-key navigation in WSL text dialogs by honoring the terminal's application cursor-key mode and auto-switching into the virtual terminal screen with a blinking block cursor.
- Embedded ConPTY mode for interactive console applications. WSL programs such as `vim`, `nano`, `htop`, and `tmux` can run inside the app; prefix a command with `interactive` to request the embedded console.
- Interactive keyboard, paste, mouse tracking, terminal resize, and interrupt support.
- Search captured output across tabs, filter for errors or warnings, and copy matching context.
- Split panes can swap shells, move into a new tab, use independent working folders, and remember their font size.
- Running command elapsed status, waiting-for-input status, and a review prompt for commands recognized as potentially destructive.
- Optional local restore of scrollback and the unsent command. This stays off unless enabled because terminal text can contain sensitive information.
- Raw WSL interaction mode for interactive dialogs launched from a regular shell, including keyboard layout and package configuration screens. Use **Interact** while the WSL command is running; press **F7** to return to command entry.
- Pinned command history with filters for the current tab and shell, reusable terminal profiles, and periodic crash recovery snapshots.
- A keyboard shortcut and accessibility reference is available from the terminal footer. Smart DE already follows Windows reduced-motion preferences and supports High Contrast.

### Built-In Concept Wallpapers (16:9, 4K, 16:10, 21:9 & 4:3)
![Smart DE 16:9 Concept Wallpaper](docs/screenshots/concept-wallpaper-16x9.png)
![Smart DE 21:9 Ultrawide Concept Wallpaper](docs/screenshots/concept-wallpaper-21x9.png)

---

## App Functions & Features

### 1. Built-in File Manager (`Smart DE Files`) & Windows Explorer Replacement
- Optional full **Windows Explorer Replacement** (`Replace Windows Explorer with Built-in File Manager` in Settings → Tray & Shell).
- Movable, resizable, maximizable, TopBar/Dock-aware window with **Nano Banana** glossy transparent icons.
- **Browsing & Productivity**: Tabs, Dual-Pane Split View, Quick Access pinning for folders & files, single-click select + double-click open, multi-select `SelectionBar`, inline rename, breadcrumb navigation (including `\\wsl.localhost\...` UNC paths), and **unified native Windows Explorer + Smart DE right-click menus** (with all shell extensions like 7-Zip, WinRAR, Git, Visual Studio, Defender, Send To, Open With, and Properties merged directly alongside Smart DE tools).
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
- **WSL App Menu, Live Auto-Discovery & Sudo Prompt Bar**: Fast native WSL `.desktop` discovery (~80 ms per distro with local `.png` icon caching) automatically adds newly installed Windows, Microsoft Store, and WSL Linux apps to Start Menu without waking stopped distros. Linux apps requiring `sudo` / `pkexec` automatically open Smart DE's **WSL Sudo Authentication Prompt Bar**, and right-clicking any WSL app in Start Menu offers **Run with sudo (WSL Password)...**.
- **WSLg Stability & GPU Acceleration**: Clean Wayland/WSLg portal routing (`smartde-portals.conf`), on-demand `Alt + Right-Drag` window resize assist (`WslgResizeAssistService`), and optional Direct3D 12 GPU adapter routing (`MESA_D3D12_DEFAULT_ADAPTER_NAME`) for hardware-accelerated Linux GUI apps.

### 3. Multi-Tab Dropdown Terminal (`Ctrl+` `)
- **PowerShell**, **CMD**, and **WSL** (`Auto`, `bash`, `zsh`, `fish`, `tmux` presets) with `python3` PTY allocation across Ubuntu and Fedora Remix.
- **`Tab` Autocomplete** for commands, common subcommands and parameters, Windows/WSL paths, and full command lines from history.
- Pressing **Enter** runs the typed command, the selected autocomplete completion, or the selected command-history result.
- **AI command drafts**: describe a task in plain language and have a local Ollama model draft a PowerShell, CMD, or WSL command. Review and edit the draft before sending; it is never run automatically. Default model: `qwen2.5-coder:3b`.
- **Setup**: install Ollama, run `ollama pull qwen2.5-coder:3b`, and keep Ollama running to use Ask AI. The model runs locally; no hosted AI key is needed.
- **Persistent History** (`terminal_history.json`) with **`Ctrl+R`** / **History** search popup, masked **`PasswordBox`** input for `sudo`/password prompts, split pane, and **`Ctrl+Shift+V`** / drag-and-drop Windows-to-WSL path translation.

### 4. Modern Top Bar, Animated Dock & Start Menu
- **2-Row Top Bar**: Workspaces (`WS 1–3`) with snapshots, auto-tiling, CPU/RAM/Net Speed monitor, Weather, Media HUD, Timer, Ambient Focus Sound Generator, **Native Windows System Tray forwarding** (left-click opens the app and right-click opens only its native Windows tray menu; middle-click opens Smart DE tray controls), Bluetooth, Wi-Fi, Volume/Mixer, Quick Tools (Screenshot, Color Picker, Clipboard History with OCR & QR, File Drop Shelf, Scratchpad, Flipper Login), Quick Settings, Focus/DND, and Notification Center.
- **Animated Dock**: Hover magnification, live DWM window thumbnails, launch bounce, Jump Lists, Always-on-Top & Opacity toggles, and drag-and-drop pinning.
- **Start Menu & Spotlight Search**: Categorized, keyboard-accessible, virtualized app catalog with Recent Apps + live auto-discovery for newly installed Windows & WSL apps, unit/currency/math/base64/hash/QR/port/process quick actions, plus `wsl:`, `apt:`, `dnf:`, and `wslfind:` Linux commands.

### 5. GPU Acceleration, Content-Aware UI, Themes & Desktop Fences
- **Direct3D / DXGI GPU Acceleration (`Settings → Windows & Tiling`)**: Full Direct3D Tier 2 hardware rendering, DXGI 1.1 64-bit VRAM adapter detection, DPI-aware transient GPU texture caching (`BitmapCache`) for smooth animations & wallpapers, native monitor refresh rate matching (`60–240 Hz`), Windows per-app GPU adapter routing (`Auto` / `High Performance dGPU` / `Power Saving iGPU`), and WSLg D3D12 GPU acceleration.
- **Content-Aware GUI**: Automatic monitor work-area clamping, wrapping `CheckBox` / `WrapPanel` layouts, and scroll-safe panels across Smart DE windows so controls never stretch or clip off-screen.
- **Desktop, Ember Themes & AI Abstract Backgrounds**: Unified native Windows Desktop + Smart DE right-click menu (`Display settings`, `Personalise`, `New`, `Git`, `Fences`, `Live Wallpapers`), **20 WCAG-verified palettes** (including **Ember**, **Ember Light**, **Ember Hearth**, **Ember Mint**, **Ember Dusk**, **Ember Frost**, and **Ember Obsidian**), **AI Abstract Animated UI Background** (11 styles, dual-layer overlay + mix slider, anti-banding film grain, lens bokeh, twinkling constellations with wrapped seams, theme sync, time-of-day tint, custom 3-color palette, global mouse parallax, favorite swatches, auto-cycle, FPS cap, CPU-reactive speed, fullscreen/battery pause), **5 built-in concept wallpapers** (`16:9`, `4K`, `16:10`, `21:9`, `4:3`) with thumbnail gallery, **Modern** and **Classic Retro** layouts, **Desktop Fences**, **Emoji Folder Icon**, **AES-256 File Vault**, and **Live Canvas / HTML / Video Wallpapers**.
- **Native Transparent Ember Icons**: Custom 32-bit RGBA transparent icons across the shell, File Manager, Settings, Resource Monitor, Hot Corners, Top Bar flyouts, and embedded modules (`EmojiFolderIcon`, `FlipperLogin`, `AniviaKM180Light`, `HardwareInfo`).
- **Ember Installer**: Styled Inno Setup wizard with custom icons, automatic previous-version stop/delete verification before installing, and silent automatic launch via the watchdog service.

---

## Installation (Alpha)

1. Download the latest published **Smart DE Setup** from the [Releases](../../releases) page.
2. Run the installer (runs elevated as Administrator) and optionally check **Install Smart DE WSL Connector (.deb / .rpm) into WSL distros**.
3. Launch **Smart DE**. It runs with your normal account privileges and requests elevation only for actions that need it.

### Build from Source

```powershell
dotnet restore -r win-x64
dotnet publish GrouvyaDesktop.csproj -c Release -r win-x64 --self-contained true --no-restore -p:PublishSingleFile=true -p:IncludeAllContentForSelfExtract=true -o publish/win-x64-v19.9.246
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










