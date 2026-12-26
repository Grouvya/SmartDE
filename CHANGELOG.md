# Smart DE — Changelog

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
