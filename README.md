<p align="center">
  <img src="Assets/app.png" alt="Smart DE Logo" width="96" />
</p>

<h1 align="center">Smart DE</h1>

<p align="center">
  <strong>A modern, customizable Desktop Environment &amp; Shell Replacement for Windows 11 / 10</strong><br/>
  Top Bar • Animated Dock • Smart Desktop Stacks • Multi-Tab Terminal • Emoji Folder Icon • Flipper Login • Live HTML/Video Wallpapers
</p>

<p align="center">
  <img src="https://img.shields.io/badge/Version-18.9.0-38BDF8?style=flat-square" alt="Version 18.9.0" />
  <img src="https://img.shields.io/badge/Platform-Windows%2010%2F11%20x64-0EA5E9?style=flat-square" alt="Windows x64" />
  <img src="https://img.shields.io/badge/.NET-11.0%20WPF-6366F1?style=flat-square" alt=".NET 11 WPF" />
</p>

---

## Screenshots

### Desktop, Top Bar, Smart Stacks & Bundled Tools
![Smart DE Desktop Overview](docs/screenshots/desktop-overview.png)

### Top Bar Detail (Workspaces, Tray Icons, System Capsule & User Profile)
![Smart DE Top Bar](docs/screenshots/topbar.png)

---

## Key Features

- **Modern Top Bar & System Capsule**
  - Workspace switcher (`WS 1`, `WS 2`, `WS 3`) with per-workspace themes, **Workspace Snapshots** (save & restore open window layouts), and auto-tiling toggle.
  - Live CPU/RAM monitor, Weather, Media Now-Playing HUD, interactive Windows System Tray (with drag-to-reorder & show/hide settings), USB/Drives, Input Language, Bluetooth, Network Diagnostics (`Flush DNS`), Volume & Sound Mixer (with Mic Mute & per-device volume memory).
  - **Quick Tools Capsule:** Screenshot, Color Picker & Pixel Ruler, Searchable Clipboard History (with QR generator, Image OCR, and text transforms), File Drop Shelf, Markdown Scratchpad & Checklist, **Flipper Login**, Quick Settings (with 1-click Theme/Accent dots, Power Plans, Game Mode, Display Switcher, Night Light Warmth), Focus/DND, and Notification Center.
- **Animated macOS-Style Dock**
  - Neighbor hover magnification, live **DWM Window Thumbnail Previews** on hover, launch bounce, per-app **Jump Lists**, **Pin as Floating PiP**, Always-on-Top & Opacity toggles, and drag-and-drop pinning.
- **Smart Start Menu & Command Palette**
  - Categorized app grid + **Recent Apps** row, **System & Quick Access** (User Folder, Windows Settings, Control Panel, **Windows Tools**, God Mode, Resource Monitor, Smart DE Settings).
  - Instant Search Command Palette: calculator (`= 1920*1080`), unit/currency conversion (`100 usd to chf`), `uuid`, `ip`, `utc`, `#RRGGBB` → `rgb()`, `b64 <text>`, `qr <text>`, `json` formatter, `port <num>`, `kill <proc>`, and `> <script>`.
- **Smart Desktop Icons & Live Wallpapers**
  - Snap-to-grid Desktop icons, **Smart Category Stacks** with item count badges, per-workspace icon layouts, and connected/network drives.
  - **Picture, Video, Webpage, HTML & Live Canvas Preset Wallpapers** (*Matrix Rain*, *Starfield Warp*, *Neon Particle Mesh*, *Aurora Silk Waves*, *Minimal Live Clock*) with hardware-accelerated modern JS/CSS rendering.
- **Multi-Tab Dropdown Terminal (`Ctrl+` `)**
  - PowerShell, CMD, and **WSL (Fish/Bash)** tabs with ANSI color rendering, split pane, font `A-`/`A+`, custom colors, pinned command snippets, and file/folder drag-and-drop path pasting.
- **Bundled Power Tools**
  - **Emoji Folder Icon:** Apply custom multi-resolution emoji icons (`.ico` + `desktop.ini`) to any folder from Desktop right-click, Start Menu, or Settings.
  - **Flipper Login:** Live Flipper Zero / FIDO U2F USB detection, Credential Provider status check, and debounced **Lock Screen on Unplug**.
- **Windows Shell Replacement & First-Launch Setup**
  - Optional Windows startup & full Windows Shell Replacement mode (with one-click rollback in Settings → Tray & Shell), plus system-wide window styling (`Floating`, `Master-Stack`, `2-Column Split`, `Grid`, `Cascade`) and Mouse Hot Corners.

---

## Installation

1. Download **`SmartDE-v18.9.0-Setup.exe`** from the [Releases](../../releases/latest) page.
2. Run the installer and launch **Smart DE**.
3. On first launch, choose whether to **Start with Windows** and/or **Run as Windows Shell Replacement** (both can be changed anytime in Settings).

### Build from Source

```powershell
dotnet publish GrouvyaDesktop.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o publish/win-x64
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
