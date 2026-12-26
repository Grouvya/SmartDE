# Smart DE — Changelog

## What's new in 19.8.4

A direction release: Smart DE stops trying to replace the Windows shell and
gets better at living alongside it.

- **Shell mode is REMOVED** — Smart DE can no longer register itself as the
  Windows shell, and the Settings controls for it are gone. It now always
  runs alongside the normal Explorer shell. If an older version had
  registered Smart DE as your shell, this build **restores the Windows
  shell automatically on first start** (you'll see a "SAFETY RESTORE" line
  in the log) and, if that session had booted without Explorer, starts
  Explorer once so the current session gets its taskbar and desktop back.
  Exiting Smart DE now always restores the Windows taskbar, in every mode.
- **Explorer is never auto-started anymore** — the old "Explorer companion"
  that Smart DE kept running in the background is gone, so no Explorer
  windows can pop open by themselves. When YOU want one, there's a
  guaranteed **File Explorer** entry in the Start Menu's system apps and an
  **Open File Explorer** item in the desktop right-click menu — a window
  opens only when you click.
- **First-run question: "Start Smart DE with Windows?"** — the first time
  you run Smart DE it asks whether to register its autostart service.
  "Yes, start with Windows" installs it (with the usual administrator
  prompt); "Not now" installs nothing and shows a reminder that
  "You can still do this in Settings later." Either way you're only asked
  once, and the choice can be changed any time in Settings → Tray & Shell →
  "Start with Windows (Service)". The service is only an autostart
  mechanism — it sets no shell settings.
- **Bluetooth actually works now** — the panel was limited by the old
  classic Bluetooth API, which cannot switch the radio or pair devices.
  The panel now uses the Windows WinRT Bluetooth APIs: the **radio switch
  works**, **scanning shows nearby devices live** (Classic and LE, with
  paired state), and devices can be **paired** (including PIN prompts),
  **unpaired** and **connected** right in the panel. One honest Windows
  limit remains: after pairing, Windows connects audio devices
  (headphones, speakers) itself — apps are not allowed to force that
  connection, and the panel says so instead of pretending.
- **New setting: "Block Windows key from opening the Windows Start menu"**
  (Settings → Tray & Shell, off by default). While it's on, a solo Windows
  key press is swallowed so the Windows menu can't pop up over Smart DE.
  Win+key combinations (Win+R, Win+E, …) keep working, and Smart DE's own
  hotkeys are unaffected. The block turns on and off live — no restart.
- **Wi-Fi radio switch hardened against error 87** — some drivers still
  refused the (already corrected) radio on/off command with
  ERROR_INVALID_PARAMETER. The toggle now retries the way picky drivers
  expect — one physical radio at a time — and logs the exact parameters
  and result of every attempt, so any remaining refusal is diagnosable
  from the log. The panel still offers the Windows Wi-Fi Settings page as
  a fallback whenever Windows refuses the change.

See CHANGELOG.md in the download for the full list.

## What's new in 19.8.3

A fix release from real-world testing of 19.8.2:

- **No more maximize flicker loop** — maximizing an app could set off a glitchy
  maximize → restore → maximize loop: the window guard was "fixing" maximized
  windows by moving them, which de-maximized them, so the app maximized again,
  forever. The guard now **never touches a maximized window**. If a maximized
  window lands outside the work area, Smart DE re-asserts its bar reservations
  so the *next* maximize lands correctly, and leaves the window alone.
- **Windows Settings opens again in shell mode** — Settings pages were launched
  as `ms-settings:` links through the shell, which is exactly the plumbing that
  is missing when Smart DE replaces Explorer. Settings is now activated
  directly (the way Windows itself opens it, page included), with fallbacks —
  from the Start Menu, the Wi-Fi/Bluetooth panels, the battery icon, the
  desktop right-click menu, everywhere.
- **Wi-Fi toggle and connect actually work** — the panel was calling the
  Windows Wi-Fi API with wrong command codes, so the radio switch silently did
  nothing (and the failure was ignored). Fixed, and the panel now reports real
  errors instead of failing quietly. Connecting also builds the Wi-Fi profile
  from the network's real security type and now waits for the actual result:
  you get a "Connected" or "Couldn't connect — <reason>" message instead of
  silence. If Windows refuses the radio switch, the panel offers the Windows
  Wi-Fi Settings page as a fallback.
- **More apps launch, including plain installed programs** — shortcuts are now
  resolved *with their arguments* everywhere (apps installed per-user, like
  Discord/Spotify-style launchers that need their start argument, silently did
  nothing before); programs start in their own folder (some apps need that);
  programs that live inside a Windows Store package folder are activated
  properly instead of being executed directly; and `%ENVVAR%` paths are
  expanded. Remaining launch failures are logged with the exact error code.
- **Top Bar is always two rows now** — no more dynamic growing/shrinking. The
  capsules are distributed across both rows (row 1: menu/workspaces, media,
  monitors, clock & weather, user; row 2: tray, tools + quick apps, status)
  and each row is a real grid with one capsule per cell, so icons **cannot**
  overlap each other anymore — a cell can shrink or scroll, never spill into
  its neighbour.
- **Desktop icons start below the Top Bar** — the icon layer (app icons,
  stacks and the drive icons on the right) now offsets by the full two-row
  bar height, so the first row of icons is never hidden under the bar.
  Desktop widgets got the same offset.

---

## What's new in 19.8.2

A fix release from real-world use:

- **Fixed the "Class not registered" error when opening some apps** — Microsoft Store
  (packaged) apps are now started through Windows' app activation manager on a
  dedicated thread, the way Windows itself does it, instead of through the shell
  shortcut that depended on Explorer. If activation still fails, Smart DE starts its
  Explorer companion and retries, then falls back to Explorer directly — and if an app
  genuinely can't open, you now get Smart DE's own "Couldn't open …" notification
  instead of a raw Windows error dialog. The exact failure is written to the log.
- **Top Bar grows a second row instead of overlapping** — when the Top Bar's capsules
  (tray icons, clock, media, …) no longer fit on one row — many tray icons, high DPI
  scaling, smaller screens — the bar now automatically doubles its height and moves
  the extra capsules to a second row. Maximized windows respect the taller bar, and
  the bar shrinks back to one row as soon as everything fits again.
- **Windows can't slide under the Top Bar anymore** — the window guard now also
  checks windows that were already open when Smart DE started, windows the moment
  they appear or come to the front, and re-checks every few seconds. Borderless apps
  that maximize over the whole screen (Chrome, Electron apps) are now correctly
  told apart from true fullscreen games/video, which are still left alone.
- **New app icons** — Smart DE's own icons (app + settings) were redrawn as crisp
  vector artwork with proper transparency and every Windows size from 16 px to
  256 px, so they stay sharp in the taskbar, Alt-Tab, shortcuts and Settings.
- **A face in the About card** — Settings → About Me now shows the developer's
  photo as a round avatar next to the bio.

---

## What's new in 19.8.1

A fix release for shell-replacement mode. If you use Smart DE **as your Windows shell**,
Windows Settings, most Store apps and the Windows WiFi UI could stop working — because
explorer.exe normally starts the Windows components those apps depend on, and it never
runs when Smart DE is the shell. Smart DE now does those jobs itself:

- **Shell Compatibility layer** — in shell-replacement mode Smart DE now starts the
  Windows experience hosts (Shell Experience Host, Start Menu Experience Host, Search,
  Text Input Host) at sign-in and quietly restarts them if they exit, so Windows
  Settings, Store apps and the WiFi / network flyouts work again.
- **Explorer companion** — new setting **Settings → Tray & Shell → "Keep Explorer
  running for compatibility"** (on by default): explorer.exe stays resident in the
  background purely as a file manager — no taskbar appears, Smart DE stays your
  shell — which fixes the apps that simply need Explorer to exist.
- **Your startup programs run again** — Smart DE now processes the Run / RunOnce
  registry keys and both Startup folders at sign-in, exactly like Explorer does
  (new setting, on by default).
- **Self-healing launches** — if opening Windows Settings or a Store app still fails
  in shell mode, Smart DE brings the Windows hosts up and retries once automatically,
  and logs what happened instead of failing silently.

Note: Smart DE's own WiFi panel (Top Bar → network) never depended on the Windows
shell and keeps working either way.

---

## What's new in 19.8.0

Smart DE 19.8.0 is the biggest update yet — it closes the gaps between Smart DE and the
Windows shell it replaces:

- **Microsoft Store apps everywhere** — Store apps (Calculator, Spotify, WhatsApp, …) now
  appear in the Start Menu and on the Desktop, right next to your regular apps, and they
  actually launch. Don't want them? There's a setting for that (on by default).
- **Windows Settings just works** — the Settings app and every Settings page link inside
  Smart DE (Personalize, Display Settings, Quick Settings shortcuts…) open the real thing.
- **Your windows respect the bars** — maximized windows now stop at the Top Bar and the
  Dock, and a new window guard gently pushes back any window that tries to sneak
  underneath them. Fullscreen games and videos are never touched.
- **Run as a Windows service** — an optional watchdog service starts Smart DE when you
  sign in and restarts it if it ever crashes. While service mode is in charge, the
  Windows taskbar stays hidden and "Exit & Restore Windows Taskbar" is disabled —
  turn the service off and everything goes back to normal.
- **WiFi & Bluetooth panels** — connect to WiFi networks (with password prompt),
  disconnect, forget networks, flip the WiFi radio, and browse your Bluetooth devices
  without leaving Smart DE.
- **Run dialog** — press Win+R (or find "Run..." in the Start Menu, the desktop
  right-click menu, or the Command Palette) for a classic Run box with history.
- **A full UI polish pass** — the Top Bar is reorganised into tidy capsule groups
  (monitors, tray, status, clock, profile), desktop stack labels no longer clip or
  overlap, drives show a capacity bar, panels size themselves to their content, and
  everything shares one button style, one hover highlight and one animation.

---

## Full changelog

### Shell Compatibility (19.8.1)
- New **Shell Compatibility layer**, active only in shell-replacement mode
  (Shell Service Mode, watchdog-service launches, or the Winlogon shell registry
  value pointing at Smart DE). In normal mode nothing changes — Explorer is the
  shell and already does all of this.
- **Experience hosts**: Shell Experience Host, Start Menu Experience Host,
  Search Host and Text Input Host are activated at shell start via the Windows
  packaged-app activation API, and a watchdog (every 30 s, rate-limited)
  relaunches any that exit. This is what makes Windows Settings, Store-app
  activation and the Windows WiFi / network flyouts work without Explorer.
- **Explorer companion**: explorer.exe is kept resident as a COM server
  (`/factory … -Embedding`) — it hosts file-manager functionality for other
  apps but creates no taskbar while Smart DE is the registered shell.
  New setting: **"Keep Explorer running for compatibility (fixes Settings &
  Store apps)"**, on by default.
- **Startup items**: HKCU/HKLM Run keys (including the 32-bit views), RunOnce
  keys (values deleted with normal Windows semantics) and the per-user and
  common Startup folders are processed once at shell start. Entries pointing
  at explorer.exe or Smart DE itself are skipped. New setting: **"Run startup
  programs in Shell Mode"**, on by default.
- **Launch retry**: a failed Windows Settings / Store-app launch in shell mode
  now ensures the experience hosts are running and retries once; every failure
  is written to the log (`%AppData%\GrouvyaDesktop\app.log`).
- Smart DE does not stop or disable any Windows service (including WLAN) —
  the Windows network UI recovers through the experience hosts above, and
  Smart DE's own WiFi panel works independently of the shell as before.

### Apps & Start Menu
- Microsoft Store / packaged apps are discovered automatically and merged into the
  Start Menu app list (deduplicated against your shortcuts) and onto the Desktop
  under a "Microsoft Store" category, with real icons.
- New setting: **Settings → Desktop & Dock → "Show Microsoft Store Apps in Start Menu
  & on Desktop"** (enabled by default).
- Store apps launch properly from the Start Menu, Desktop icons and Dock pins
  (via their Windows app IDs — no fragile exe paths), and failed launches are now
  logged instead of failing silently.
- **Sign Out** added to the Start Menu power row (it was only in the Power Overlay).
- Windows Settings is always present in the Start Menu, and all `ms-settings:` links
  across the app were verified to open the real Settings pages.

### Top Bar & Dock
- The Dock now reserves its screen space like the Top Bar does: with auto-hide off,
  maximized windows stop above it; with auto-hide on, it behaves like an auto-hidden
  Windows taskbar and slides over windows.
- Fixed the Top Bar's compact mode leaving a wrong-sized gap under the bar.
- New **window guard**: if a program's window still overlaps the Top Bar or Dock
  (some apps ignore the reserved space), it is clamped back into the free area —
  except fullscreen games/video, popups, and Smart DE's own windows.
- The bars now re-assert their space reservation after Explorer restarts and
  display/DPI changes.
- Top Bar reorganised into capsule groups: media, system monitors, tray apps,
  tools, status (USB · language · Bluetooth · network · **battery** · volume),
  clock & weather (slightly larger), and your profile. A battery indicator joins
  the status capsule on laptops (hidden on desktops without a battery).
- Tray icons sit on a subtle shared chip, so colourful and monochrome icons look
  like one family; every bar and dock item shares the same soft hover highlight.

### Windows Service
- Optional **Smart DE Watchdog Service**: install it from
  **Settings → Tray & Shell → "Windows Service (Boot Watchdog)"** (needs one UAC
  approval, never installed automatically).
- The service starts Smart DE at sign-in and restarts the UI after a crash —
  but never after you deliberately exit. A "Service keeps Smart DE running"
  toggle controls the restart behaviour.
- In service mode the Windows taskbar is hidden and the "Exit & Restore Windows
  Taskbar" actions are disabled; stop or uninstall the service and they come back.

### WiFi & Bluetooth
- New WiFi panel (network capsule or Quick Settings tile): current connection,
  network list with signal strength, Connect (password prompt for new secured
  networks), Disconnect, Forget, WiFi on/off, plus the existing IP/DNS diagnostics
  and Flush DNS.
- New Bluetooth panel: paired device list with unpair, nearby device scan, and a
  shortcut into Windows Bluetooth Settings for pairing and the radio switch
  (Windows only exposes those to its own settings UI).

### Desktop
- **Run...** dialog with history (last 15 commands), Browse button and
  environment-variable expansion — Win+R, Start Menu, desktop right-click menu
  and Command Palette.
- Desktop right-click menu completed: **Personalize**, **Display Settings** and
  **Open Terminal Here** join the existing entries.
- Stack tiles have a fixed height and tidy two-line labels — no more clipped or
  overlapping text; hover any tile to see the full name.
- Drive icons get the same glass tile style as the stacks, with a **capacity bar**
  (used/total, turns red above 90%) and a "free of total" tooltip.
- Desktop icon labels sit on a stronger dark backing, and stack/drive tiles use a
  layered glass background, so text stays readable over bright wallpapers.

### Look & Feel
- One design system everywhere: shared spacing, corner radii and text sizes;
  one Primary (accent) and one Secondary (ghost) button style — stray one-off
  button colours are gone, and primary buttons always follow your theme accent.
- Panels (Flipper Login, Quick Settings, WiFi/Bluetooth, Start Menu…) open with
  the same gentle fade-and-slide animation, and the Flipper Login panel no longer
  has a big empty gap — panels size to their content.
- Panel backgrounds got a readability pass: themed panels are never overly
  transparent, and a subtle dark layer under blended wallpapers keeps text crisp.
- Settings sections now use the same card style as the rest of the app.

### Notes & known limits
- Space reservation (Top Bar / Dock) applies to the **primary monitor**;
  secondary-monitor bars don't reserve space yet.
- The Bluetooth radio switch and pairing live in Windows Settings (Windows API
  limit) — the Bluetooth panel links straight there.
- Enterprise (802.1X) WiFi networks still connect through Windows Wi-Fi Settings.
- Store apps pinned to the Dock launch fine, but their running windows are matched
  to the app window list, not to the pinned icon.
