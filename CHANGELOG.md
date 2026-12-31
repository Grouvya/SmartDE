## What's new in 19.9.254

- Notification capture reads text in one snapshot and distinguishes consecutive messages that use the same Windows notification window.
- Window positioning retries temporary failures up to twice. Access-denied and invalid windows are skipped. Logs include the Windows error code.

## What's new in 19.9.253

- Terminal actions wrap within the window. Tabs scroll independently, long labels show their full text on hover, and Close stays visible beside the session status.

## What's new in 19.9.252

- The dock grows with pinned and running apps up to the available monitor width. Overflow scrolls by whole icons, and hover magnification stays inside the dock window.
- Duplicate Finder rechecks file identity and contents before cleanup and keeps an unchecked copy open during recycling. It skips drives without a local Recycle Bin.

## What's new in 19.9.251

- Secure Shred checks file identity, size and timestamps against the confirmed selection using the exclusive file handle before writing.
- Files saves separate copies without EXIF and reports how many succeeded. Originals retain their metadata. Image conversion, resize and rotation also refuse to overwrite existing output files.

## What's new in 19.9.250

- Files now completes folder copies and duplicates in a temporary folder before publishing them. Desktop, Files and Archive Browser use the same protection for folder extraction. A competing destination stays untouched if it appears during the operation.

## What's new in 19.9.249

- Fixed a desktop crash when clicking formatted text in the top bar. Added repeated checks for button labels, icons and text outside buttons.

## What's new in 19.9.248

- WSL Connector 19.9.248 matches the app version. Doctor can repair Wayland and handlers, queries use the local daemon when it is running, notification actions open allowed targets, and WSL Control can sync look, clipboard, logs, reveal, and file drop.
- Window rules match an app by its exact process name and move a matching window to the saved virtual desktop. Saving a rule records the desktop that is currently active. Per-app snap rules use the same exact match.
- Screenshot regions and annotations follow the real screen pixels. The color picker hides toasts before it reads the screen. The recording stop control appears on the monitor being recorded, and a pinned capture uses the window's display scale.
- Clipboard copy and paste report a busy clipboard, and paste restores a minimized target window. Drop shelf Drag All starts a real drag of files that still exist, and missing items are marked. Scratchpad saves keep an earlier desktop file and report a failed write.
- The built-in stress test covers these areas.

## What's new in 19.9.247

- Flipper Login registers the credential provider more reliably, keeps the stored login and USB or Bluetooth lock checks consistent, and reports diagnostics accurately.
- Power plans switch and restore correctly. Sleep, hibernate, restart, shutdown and the shutdown timer report failures.
- Hotkeys reject invalid shortcuts, pause while a new shortcut is recorded, and report combinations that Windows refused.
- Secondary monitors place the bar, dock, desktop icons and overlays with the correct scale and reserved edges.
- Quick Look opens the selected file, closes cleanly and keeps the details pane usable on a narrow window.
- Emoji folder icons apply, refresh and stay in place without leaving stale desktop icons.
- Hardware Info samples live readings, runs the quick benchmark and exports reports without stale values. Keyboard lighting applies the selected effect.
- The focus timer, focus dimmer and ambient sound start, pause and stop with the rest of the shell.
- Files shows the folder listing first and fills in icons afterward. A hidden Files window refreshes when it opens again.
- Windows keep their designed size, stay below the top bar and shrink to fit the current screen. Settings, the Start menu and Quick Look tighten their layout when the window is narrow.
- The built-in stress test covers these areas.

## What's new in 19.9.246

- Files: F2 rename, Tab navigation and the Windows Rename command work reliably. Split-view shortcuts act on the focused pane, search results survive sorting and refreshing, and undo tolerates creation-time changes.
- Dock: clicking the active app minimizes it. Unpinned apps keep a stable order, Store and Windows Terminal pins match their windows, and previews no longer overlap menus.
- Adaptive text reads picture, glass and translucent backgrounds accurately, avoids flicker and keeps status and accent colors readable.
- Terminal keeps output from quick commands, starts interactive WSL programs, preserves running shells when panes move and highlights search matches.
- Windows open at their final size and stay on screen. Widgets remember their saved size, and Files restores its previous position after maximizing.
- WSL Control reports diagnostics and memory correctly, keeps stopped distros stopped and preserves .wslconfig defaults. Connector 19.9.245 keeps existing GTK and KDE settings and backs up session files.
- Start menu: the Win key opens search, results rank by relevance, and shortcuts to apps that moved to a new version folder are resolved.
- Window management leaves fullscreen games alone and moves the bars behind them. Tiling, snapping, the window switcher and layout restore are more reliable.
- Top bar: audio ducking restores volume, tray reordering no longer pins every icon, and hot corners fire once per visit.
- Desktop icons update when files change, accept dropped files and keep their position after renaming. The weather widget refreshes automatically.
- Settings accepts number, arrow and numpad hotkeys, applies imported or reset profiles immediately and keeps a cleared wallpaper cleared.
- Deleting from locations without a Recycle Bin asks first. Failed extractions clean up, large archives ask for confirmation, and encryption covers every selected file.

## What's new in 19.9.245

- Batch Rename uses volume and file IDs for swaps and rollback so changes to creation timestamps no longer block undo.

- Files and Desktop finish writing ZIPs before publishing them. Missing sources, duplicate names and reparse points stop compression with an error. Existing archives are preserved.
- ZIP extraction now restores empty folders. Files includes empty folders when compressing a selection.
- Added archive regression checks and shell startup timings in test mode.

## What's new in 19.9.244

- Batch Rename checks the full plan before moving files, rolls back failed swaps and keeps blocked undo operations available for retry.
- Files verifies item identity before undo and checks file size and modification time before recycling a copy. Undoing a folder copy asks for confirmation.
- Batch Rename and Files reject reserved Windows names. Invalid regular expressions stop the rename.
- Startup loads the wallpaper once. Picture decoding runs in the background and ignores superseded requests.

## What's new in 19.9.243

- Workspace snapshots now match distinct windows by executable path from both the top bar and command palette. New snapshots skip minimized windows and empty saves preserve earlier layouts.
- Maximize rules leave maximized windows alone. Undo checks window ownership and restores maximized state. Window animations no longer remove newer animation requests.
- Dock scans use a dedicated worker. Window rules scan off the UI thread. Run, Batch Rename and Command Palette load on first use.
- Wi-Fi prevents overlapping scans, reports interrupted scans and preserves password entry during automatic refreshes.

## What's new in 19.9.242

- Embedded consoles release their output pipe after the client exits so the terminal can return to the prompt.
- Full-width terminal rows wrap on the next printable character. The bottom-right cell no longer scrolls dialogs off screen.
- Dock folder previews load in the background, stop when dismissed and distinguish empty folders from read errors. Tooltips use the latest window titles.

## What's new in 19.9.241

- Fixed the Windows console attachment for interactive commands, WSL argument quoting, mouse releases and wheel input. Background sessions no longer interrupt the active console.
- Terminal restarts discard stale callbacks. Output reads accommodate Unicode characters split across buffers.
- Dock icon loading and tray window searches run in the background. The dock refreshes window titles without rebuilding every icon.
- Stress tests exercise a real embedded CMD console, shell restarts and split UTF-8 output.

## What's new in 19.9.240

- Terminal screen resizing preserves both buffers and saved cursors. Split screen switches are recognized and large scroll counts are bounded.
- Search prefers exact script names, supports negative temperatures and rejects invalid ports. QR codes no longer silently truncate text. File shares use shorter links.
- Dock refreshes avoid overlapping audio and Recycle Bin requests. Settings reads diagnostic history in the background.
- Tray menu detection considers Steam helpers in the same installation and session. App logging uses one shared writer.
- Expanded stress tests cover temporary terminal sessions, screen resizing, all Settings pages, simulated tray labels, search and QR limits.

## What's new in 19.9.239

- Tray clicks wait briefly for the Windows overflow icon to settle and check the target again before clicking.
- Window styling scans run in the background and discard stale results after a reset.
- Files avoids duplicate sidebar work at startup and on folder expansion. Late WSL results no longer duplicate sidebar entries after refresh.
- Settings reuses the watchdog state when building its health summary.

## What's new in 19.9.238

- Bluetooth discovery follows the radio state and retries briefly while the driver starts.
- Window styling and layout rules skip unnecessary icon loading.

## What's new in 19.9.237

- Native tray menu detection ignores shadows, tooltips and windows that were already visible before the click.
- Menu polling reuses the related process list and reports successful keyboard fallback in the log.

## What's new in 19.9.236

- Notification history reads in chunks without writing a temporary database. Stress tests use unique scratch directories.
- Log Viewer streams filtered lines, cancels outdated reads and confirms clearing the entire log. Launch errors follow the same user profile as the viewer.

## What's new in 19.9.235

- Tray clicks wait for hidden icons to appear, recheck app identity and cancel physical clicks when the target moves or becomes covered.
- Settings and Resources initialize when the desktop is idle. Terminal and other utilities load on first use. Settings scans the tray in the background only when the tray page is visible.
- Start and Dock can retry a failed launch through a matching original shortcut. The target and arguments must still match.
- Bluetooth rescans discard late results and allow devices that return to be resolved again.

## What's new in 19.9.234

- Launch failures identify the method and target without logging command arguments. Added native shortcut retries and a registered Windows app lookup for missing Store entries.
- Left and right tray clicks can open the hidden icons panel. Added AMD Software matching.
- WSL startup and connector packages no longer force desktop defaults. Changing defaults requires confirming a selected distribution.
- Repeated theme updates are combined. Bluetooth discovery skips repeated sightings of resolved devices and reports normal watcher shutdown correctly.

## What's new in 19.9.233

- Temporary file cleanup asks for confirmation in Resources and checks only standard user and Windows Temp folders. It skips recent files and linked folders and removes directories only when empty.
- Older storage scans can no longer overwrite newer results. Files checks whether Windows actually emptied the Recycle Bin.

## What's new in 19.9.232

- Command Palette confirms restart and permanent temp cleanup, prioritizes exact matches and ignores double-clicks on empty space.
- Destructive dialogs default to No or Cancel. Escape consistently cancels three-choice dialogs.
- Workspace Overview scans in the background and releases previous window previews on refresh and close.

## What's new in 19.9.231

- Settings no longer removes legacy Windows startup entries during status checks. Startup migration waits for a running watchdog.
- Watchdog operations run off the UI thread and conflicting service changes are blocked while they run.
- Window Switcher loads windows in the background and retains search input. Command Palette skips unused icon lookups.
- WSL connector status ignores stale responses after changing distributions.

## What's new in 19.9.230

- Dock scans skip Smart DE windows before requesting titles, stop retrying timed-out icon requests and honor forced refreshes.
- Slow dock logs distinguish worker queue delays, enumeration and UI dispatch.
- Smoke and stress tests use temporary settings and skip WSL setup, WSL startup commands, global hotkeys and desktop replacement.

## What's new in 19.9.229

- Files keeps the original beside the destination during Replace and attempts to restore it on transfer failure. Partial transfers are preserved under a separate name.
- Failed transfers show completed, failed and skipped counts. Files reports the backup path if recycling fails.

## What's new in 19.9.228

- Rapid desktop note and web shortcut creation keeps both files. Desktop and Files reserve new paste names before writing images or text.
- Desktop text drops report copy only after saving. Notes retain indentation and line breaks, including lists beginning with a URL.
- Files reports a name collision when creating a new file instead of selecting an existing file.

## What's new in 19.9.227

- Desktop mode restores the Windows taskbar after repeated unconfirmed watchdog checks, failed activation, or exit without a running watchdog.
- Turning desktop mode off cancels pending activation. Settings allows the elevated installer time to register the service before reporting a failure.

## What's new in 19.9.226

- Files and desktop paste now move items only for an explicit Cut on the current clipboard. Paste stops if the clipboard changes during the read.
- File transfers skip drive roots and handle folder paths ending in either slash.

## What's new in 19.9.225

- Files refuses to replace a folder containing the transfer source and avoids overwriting occupied destinations during Undo.
- The shredder skips linked and read-only files, uses the same file handle for overwriting and deletion, and reports partial failures.
- Splitting rejects empty files and stops on an unexpected end of input.

## What's new in 19.9.224

- Smart DE Files only cleans up ZIP files it created if compression fails.
- Added resize targets at all four corners and separated title-bar dragging from tabs, buttons and scrolling. A click alone no longer restores a maximized window.
- Fixed window positioning on monitors above the primary display.

## What's new in 19.9.223

- Added Repair desktop shortcuts to Tray & Shell for the selected WSL distribution. Matching legacy desktop links get updated arguments and individual backup files.

## What's new in 19.9.222

- Quote WSL shortcut arguments and base automatic sudo prompts on the executable. Correct GUI launches with environment overrides.
- Reject Windows device names and ambiguous ZIP paths. Publish each extracted file only after its full declared length has been read.

## What's new in 19.9.221

- Watchdog recovery uses process exit codes and checks the executable path before adopting a running instance. Removed shared restart configuration and exit marker files.
- Keep Run history local. Exclude it, WSL startup commands and shared environment values from profile exports. Report export errors in Settings.
- Omit command text from WSL launch failure logs.

## What's new in 19.9.220

- Terminal opens a separate administrator shell on request. Open Window uses the current privilege level.
- Flipper Login opens its own elevated window. Retry the protected action there.
- Restart from Settings closes the desktop normally and waits for its instance lock without terminating other windows by process name.
- Omit raw launch arguments from startup and launch failure logs.

## What's new in 19.9.219

- Keep local WSL startup commands, environment settings and integration preferences during profile imports. Roll back failed imports and preserve recovery backups across failed saves.
- Resolve recognized elevated Windows tools to absolute system paths, including Windows PowerShell and Registry Editor.
- Isolate ZIP previews and enforce size limits for preview and selected extraction. Reject single-file destinations outside the target folder or naming alternate data streams.

## What's new in 19.9.218

### WSL desktop-entry command safety
- Parse WSL desktop-entry commands into bounded arguments and shell-quote each argument before launching. Malformed entries are refused, and elevation-required commands fail closed without the sudo prompt path.

## What's new in 19.9.217

### Archive extraction path validation
- Route archive-browser folder and file destinations through the shared root-contained path validator, rejecting invalid path components and alternate data stream names as well as traversal.

## What's new in 19.9.216

### Archive extraction security
- Reject reparse-point directories and file targets during extraction and archive preview, preventing junctions from redirecting writes outside the selected folder.
- Check declared archive sizes without integer overflow before extraction.

## What's new in 19.9.215

### UAC service actions
- Pass the original user data folders to elevated service commands so diagnostics and fallback configuration stay tied to the initiating user.
- First-run startup setup now reports success only after the watchdog service starts; it surfaces start failures instead of claiming startup is enabled.

## What's new in 19.9.214

### UAC startup handoff
- Centralize user-data argument handling in the pre-WPF startup path, so settings and crash logging use the preserved profile before any UI initialization.

## What's new in 19.9.213

### UAC restart and settings continuity
- Read and validate original user data-folder arguments before configuration or logs load, preventing elevated restarts from switching to a different profile's settings.
- Route Terminal's Elevate Session action through the same controlled restart flow as Flipper Login, preserving service tracking and taskbar handoff.

## What's new in 19.9.212

### WSL connector install reliability
- Allow up to two minutes for dpkg's existing lock owner and the connector package transaction to finish. The installer still leaves package-manager lock files untouched.

## What's new in 19.9.211

### Dock refresh performance
- Shorten each cross-process window-icon probe timeout so one slow app cannot add up to 75 ms to dock enumeration; executable icons remain the fallback.

## What's new in 19.9.210

### Native tray input
- Fall back to the center of a visible tray icon's UI Automation bounds when Windows does not provide a clickable point. This keeps native left- and right-click forwarding available for those tray providers.

## What's new in 19.9.209

### File manager and diagnostics stability
- Resolve legacy or missing file-manager icon names to a known embedded icon. This prevents the Settings → View Log window from crashing the app when an older surface requests an icon that is no longer packaged.

## What's new in 19.9.208

### WSL connector install reporting
- Verify that `smartde-wsl-connector` is present after package commands finish, so dependency repair success cannot be mistaken for a successful connector install.

## What's new in 19.9.207

### Startup and tray reliability
- Retry WSL connector installation briefly when first-boot package setup holds dpkg's lock; do not remove or bypass package-manager locks.
- When taskbar replacement hides Explorer, temporarily restore the native taskbar for Windows 11 tray context-menu input and hide it again after the menu closes.

## What's new in 19.9.206

### Copyright attribution
- Added "Copyright: Grouvya! 2026" to the About page, application metadata, and installer metadata.

## What's new in 19.9.205

### Terminal keyboard navigation
- Track the terminal's application-cursor-key mode and send the matching arrow-key sequences to WSL dialogs and embedded interactive programs, fixing arrow-key navigation in ncurses screens such as Debian keyboard configuration.

## What's new in 19.9.204

### Terminal TUI sizing
- Kept at least 24 rows in the raw WSL Interact virtual screen so full-screen configuration dialogs retain their footer and action buttons at common terminal sizes.

## What's new in 19.9.203

### Terminal raw-input rendering
- Rendered WSL text UI output in a dedicated virtual terminal screen during Interact mode, hiding the plain transcript so redraws no longer stack into duplicated, misaligned dialogs.
- Routed mouse interaction to the visible terminal screen and restored the transcript cleanly when Interact mode ends.

## What's new in 19.9.202

### Terminal stability
- Stopped an active embedded interactive console when restarting its shell, changing shell type, or switching WSL distributions so the old ConPTY process cannot remain attached to a different shell session.
- Refreshed split panes when switching terminal tabs and cleaned up saved split-pane state when tabs close.

## What's new in 19.9.201

### Terminal build cleanup
- Marked coalesced ConPTY redraw dispatch as intentionally fire-and-forget to keep the terminal build warning-free for that path.

## What's new in 19.9.200

### Terminal validation
- Restored a missing WPF imaging namespace import in the embedded Emoji Folder module so the full app builds with current source.

## What's new in 19.9.199

### Terminal stability
- Batched and bounded persistent-shell and split-pane output so high-volume commands cannot flood the WPF dispatcher queue.
- Coalesced ConPTY screen redraws to one pending UI refresh while continuing to consume terminal output.
- Kept interactive consoles associated with their originating tab when switching tabs and stopped them cleanly when that tab is closed.

## What's new in 19.9.198

### Terminal fixes
- Prevented bracketed paste from wrapping ordinary typed text and double-wrapping pasted text in WSL raw-input and ConPTY interaction modes.
- Kept rejected or failed commands in the command field, and changed clipboard paste to insert at the caret or replace the current selection.
- Removed a duplicate hard-coded history shortcut so the configured binding is used consistently.
- Tracked command elapsed time per shell session so switching tabs no longer shows another tab's timer.
- Preserved split-pane font size and working folders when reopening a recently closed terminal tab.
- Kept Up and Down available for cursor movement in multiline terminal commands.

## What's new in 19.9.197

### Readability and layout
- Increased literal UI font sizes by 25% across the main app and built-in modules, including text in code-created windows.
- Scaled terminal, split-terminal, and sticky-note text while preserving each user's saved size preference.
- Raised shared control minimum heights and added a larger inherited fallback size so controls make room for the new text.

## What's new in 19.9.196

### Readability
- Added contrast-checked accent, success, warning, danger, info, sky, and purple text brushes so status and accent labels remain readable across themes.
- Fixed check-box and combo-box content styles to inherit the shared theme foreground and text shadow.
- Applied the readable accent text brush to XAML labels that previously used the raw accent color as foreground.

## What's new in 19.9.195

### Readability
- Fixed theme text contrast selection to target at least 4.5:1 against the effective theme background, including secondary text.
- Added a subtle adaptive text edge shadow for shared text styles. Windows High Contrast disables the shadow and retains system colors.

## What's new in 19.9.194

### Terminal
- Added configurable shortcuts for command execution, focus, history, output search, tab management, copying, interrupt, and WSL raw-input mode. The shortcut help reflects saved bindings.
- Added selective crash recovery for tabs, scrollback, and the staged command.
- Added profile rename and delete actions.
- Added elapsed completion status and clear messaging when an exit code is unavailable from the persistent shell host.
- Added risk categories to destructive-command confirmations.

## What's new in 19.9.193

### Terminal
- Added **Interact** mode for WSL programs that open a keyboard-driven terminal dialog from the regular shell. It forwards text, common keys, paste, and supported mouse events; F7 returns to command entry.
- Added command history metadata, pinning, and filters by tab or shell, while retaining migration from the previous string-only history file.
- Added reusable tab profiles with shell, distro, working folders, split layout, and split font size.
- Added periodic atomic workspace snapshots and a crash-recovery notice. Scrollback and unsent command recovery remain separately opt-in.
- Added a terminal shortcut and accessibility reference.
- Expanded destructive-command confirmations to explain the detected risk.

## What's new in 19.9.192

### Cleanup
- Removed the duplicate restart action from the shell-exited banner; the toolbar restart action remains the single restart control.
- Removed the second arbitrary-folder browser entry from the quick-jump menu. Quick Jump now contains shortcuts; Working Folder owns custom folder selection.
- Consolidated current and split-pane directory-change parsing into one resolver so both shell contexts handle `cd`, `pushd`, and PowerShell location commands consistently.
- Removed the legacy Windows Terminal launch path for WSL TUIs, which are now routed through the embedded interactive console.

## What's new in 19.9.191

### Terminal
- Added embedded ConPTY support for interactive full-screen console programs, with keyboard input, paste, mouse tracking, resize, and interrupt handling.
- Added `interactive <command>` to start a command inside the embedded console. Known WSL TUI programs now use the embedded path.
- Added elapsed command status, waiting-for-input status, and a confirmation prompt for commands detected as potentially destructive.
- Expanded output search across captured tabs with error and warning filters and a copy-context action.
- Added split shell swap and move-to-tab actions, plus per-pane font size and working-folder persistence.
- Added opt-in local persistence for scrollback and the staged command. It is disabled by default because console output can include sensitive text.

## What's new in 19.9.190
- Hardened saved terminal working-folder restore to avoid probing offline UNC paths, and preserved WSL working folders as distro paths across restarts.

## What's new in 19.9.189
- Added terminal workspace restore, per-tab split shell and sizing, launch review, output result navigation, clickable file locations with editor line jumps, command status and cancellation, and command-copy controls.

## What's new in 19.9.188
- Added per-tab shell/distro labels and working folders, a recent-tab reopen action, close confirmation for active sessions, output find and pause controls, optional copy-on-selection, clickable output URLs and paths, keyboard shortcuts, and a draggable split pane.

## What's new in 19.9.187
- Added a themed new terminal tab picker for PowerShell, Command Prompt, and installed WSL distributions while keeping the existing one-click current-shell action.

# Smart DE — Changelog

## What's new in 19.9.186
- Re-enabled input on virtualized Start Menu rows so grouped app tiles and their icons can receive clicks and launch.

## What's new in 19.9.185
- Folder icon lookup now decodes UTF-8, UTF-16 with or without a BOM, and the current Windows ANSI code page; oversized desktop.ini files are skipped safely.

## What's new in 19.9.184
- Duplicate Finder now caps file enumeration and hashing work, and clearly reports partial results instead of risking excessive memory, I/O, or a misleading clean scan.

## What's new in 19.9.183
- Start Menu helper shells and elevated WSL maintenance tools now use absolute Windows system paths, preventing executable lookup from falling through to the working directory or PATH.

## What's new in 19.9.182
- Folder Compare now catches folder access, enumeration, and UI errors and reports them in the app instead of letting the handler throw.

## What's new in 19.9.181
- Made Start Menu app tile activation handle icon clicks before the virtualized list can consume the pointer event.
- Added clearer, theme-aware empty and unavailable states for WSL, File Manager search, and other Ember surfaces.
- Added the current WSL default user to the user and cron section.

## What's new in 19.9.180
- Extended the Ember visual system through Smart DE tools and built-in modules: warm neutral typography, charcoal surfaces, inset input wells, adaptive theme colors, and the Figma-sized windows for Terminal, Settings, WSL, Hardware Info, QuickLook, and system monitoring.
- Redesigned Batch Rename into a rules-and-preview workspace, added WSL section navigation, and aligned the Resources dashboard to four live cards with real per-drive capacity data.
- Fixed watchdog installation rejecting the standard read-and-execute ACL on Program Files. The LocalSystem image-path check now tests only primitive write rights, preserving its protected-install-path requirement without treating read-only access as writable.

## What's new in 19.9.179
- Applied the Ember mockup proportions and labels to the Start menu and desktop widgets panel. The widget panel now opens on weather, focus, tasks, and notes, with a warm note card and theme-aware text contrast.
- Updated only the untouched factory widget layout during config migration; custom ordering and visibility remain in place.

## What's new in 19.9.178
- Added the Ember palette from the Figma concept, with ember, mint, charcoal, and warm neutral tokens. New profiles use Ember; the untouched prior default migrates to Ember while other saved themes remain.
- Shared UI fonts now prefer Inter and IBM Plex Mono when installed, with Windows font fallbacks.

## What's new in 19.9.177
- Settings and backup files are now limited to 16 MiB during startup recovery; oversized files are preserved without being copied or fully loaded.

## What's new in 19.9.176
- AI terminal response limits now compile with the required `System.IO` import; v19.9.175 was not buildable.

## What's new in 19.9.175
- AI terminal command generation now caps Ollama success and error responses at 1 MiB before JSON parsing or display.

## What's new in 19.9.174
- File Manager startup and This PC no longer query readiness or disk space on mapped network drives. Network shares stay listed in the Network section, avoiding stalls from disconnected shares.

## What's new in 19.9.173
- Smart DE updater now caps release metadata at 2 MiB and checksum files at 1 MiB, and validates the release page URL before Settings opens it.

## What's new in 19.9.172
- App catalog refreshes no longer hold the shared cache lock while scanning Start Menu, Store, and WSL apps, so Start can read the previous catalog snapshot without waiting for a slow refresh.

## What's new in 19.9.171
- Flipper Login caps GitHub release metadata at 2 MiB and validates the release page URL before opening it.

## What's new in 19.9.170
- Flipper Login updater now streams installers with a 512 MiB cap, bounds checksum downloads, verifies the Windows executable header, and uses a unique create-new temporary path before SHA-256 verification.

## What's new in 19.9.169
- Watchdog logs now live in a protected SYSTEM/Administrators directory. Logging rejects reparse points, non-admin-owned files, and multi-link files before the LocalSystem service appends to them.

## What's new in 19.9.168
- Profile import now reads at most 8 MiB before JSON deserialization. Oversized profiles are rejected before allocation and UI parsing work can grow without bound.

## What's new in 19.9.167
- Flipper Login now validates ownership and reparse points for its machine-wide config, registered-key, and DPAPI vault paths. Admin operations secure their ACLs and refuse to trust machine data pre-created by a standard user.

## What's new in 19.9.166
- Online icon metadata, SVG, and image responses are streamed with a 16 MiB maximum, limiting memory and cache growth if a remote icon source returns an unexpectedly large payload.

## What's new in 19.9.165
- Elevated launches of built-in Windows commands now resolve through explicit System32 paths, preventing ShellExecute from selecting a same-named executable in the current directory.

## What's new in 19.9.164
- Flipper Login now checks credential-provider DLL ownership, ACLs, and reparse points before copying a bundled DLL into System32 and registering it for Windows logon.

## What's new in 19.9.163
- The updater now rejects the installer if Authenticode verification throws or cannot complete. Signature-check exceptions no longer count as a valid result.

## What's new in 19.9.162
- Battery Health Report now uses a unique output file and checks `powercfg` timeout, exit code, and file creation before opening it. Failures now show a toast instead of opening a stale report silently.

## What's new in 19.9.161
- ISO mount and unmount now wait for the helper to finish, report its actual error, enforce a timeout, and verify the requested attached state before showing success.

## What's new in 19.9.160
- File Manager shortcut creation now checks helper startup, timeout, exit code, and the resulting `.lnk` file before reporting success.

## What's new in 19.9.159
- Watchdog now checks `CreateEnvironmentBlock` before launching the signed-in user's Smart DE process. On failure it logs the Windows error and skips launch instead of starting with the service's LocalSystem environment.

## What's new in 19.9.158
- File Manager junction creation no longer interpolates folder paths into `cmd.exe`; it passes them as process environment values to a fixed PowerShell command.

## What's new in 19.9.157
- Imported custom widget and scheduled-task commands are paused until reviewed and explicitly allowed. Existing commands from older settings files are paused once during schema migration, and the import screen reports how many commands need review.
- Profile imports are limited to eight custom widgets and 32 scheduled commands, matching the supported UI limits and bounding automatic process creation.

## What's new in 19.9.156
- Watchdog service installation now refuses executable paths outside Program Files and checks the executable plus its parent directory ACLs for standard-user write access or reparse points before registering a LocalSystem service image.
- Existing watchdog service image-path updates now fail when SCM cannot confirm the secure path update instead of reporting success.

## What's new in 19.9.155
- File Manager transfers now distinguish successful, skipped, failed, and cancelled work in their status instead of reporting caught copy errors as successful transfers. Starting a new transfer also prevents an older cancelled operation from hiding its progress UI.
- Replacing a file or folder first sends the old destination to the Recycle Bin. File moves and their undo path use the shell file operation so moving between drives can work instead of failing on a cross-volume rename.
- Git status checks now drain both process streams asynchronously and enforce a timeout, so a stalled Git process cannot leave detection waiting indefinitely.

## What's new in 19.9.154
- Watchdog stop now waits for the Windows service to reach `STOPPED`, and retries the stop request if SCM is still starting the service. Installer cleanup can no longer race a merely accepted stop request.
- Watchdog start waits for `RUNNING` and reports timeout or early service exit instead of treating a queued start request as success.
- Service uninstall now waits for the watchdog to stop before deleting its registration. Install, start, stop, and removal command modes return nonzero exit codes on failure, so callers can detect errors.

## What's new in 19.9.153
- Dock pins now recognize open windows launched through Squirrel `Update.exe --processStart` shortcuts and packaged app IDs, so clicking the pin focuses the existing app instead of starting duplicates.
- Dock activation rebinds stale window handles, and checks empty pinned entries for an already-open app, with a background scan that skips expensive icon extraction; the window cache lock no longer covers slow enumeration or per-app icon requests.
- Restoring a minimized maximized app from the dock preserves its maximized state. Dragging an icon no longer also activates the app, and the dock context menu exposes Maximize/Restore.
- Setup adds an optional, unchecked clean-start task. It stops the Smart DE watchdog and removes the current user's Smart DE settings and customization profile before applying the fresh install.

## What's new in 19.9.152
- Reworked the widgets window into a configurable dashboard with reorderable and hideable cards, saved layouts, compact sizing, and focus, weather, hardware, storage, battery, workspace, task, note, media, and custom-command widgets.
- Added left and right widget docking inside the Windows working area. Icon-phobic mode reserves desktop space for the panel and clamps desktop icons, fences, and dropped icons away from it.
- Fixed tray activation on Windows 11 by opening the hidden tray overflow before matching app icons, then forwarding native left and right click gestures to the located icon.
- Corrected Pomodoro transitions so long breaks follow every fourth completed focus session.

## What's new in 19.9.151
- Smart DE Files now asks the Windows shell for a folder's icon after parsing `desktop.ini` and before using its generic folder artwork, preserving icons the shell recognizes when direct extraction fails.

## What's new in 19.9.150
- Resource Monitor hardware polling now runs off the UI thread, skips overlapping samples, and logs sampling failures instead of freezing the window.
- Desktop icon and drive discovery now runs in a coalesced background scan, so slow shell icon lookups and disconnected network paths do not block the desktop.
- Packaged-app activation waits for WindowsApps-to-AUMID lookup in the background; Store app enumeration no longer blocks desktop or launch requests.
- File Manager creates symbolic links and junctions in the background instead of waiting on `mklink` on the UI thread.
- Power plan discovery now uses a one-minute cache and a timed background `powercfg` query, so opening the power flyout does not wait on the process.
- Settings normalization drops malformed null entries and repairs missing fields before app timers and views consume them.

## What's new in 19.9.149
- Dock activation now validates window handles at click time, refreshes stale app entries, and reopens launchable pinned apps when their previous window has closed.
- Dock refresh snapshots track icon availability and process identity; missing or transparent icons now use a visible fallback and update when a real icon arrives. Secondary docks honor custom pin icons and use the same fallback.
- Smart DE Files now uses folder icons assigned through `desktop.ini` (`IconResource`, `IconFile`, and `IconIndex`) before its themed generic folder icon.
- Windows 11 tray right-click now tries an actual right-button gesture on the matched native tray item, then uses the context-menu key only if no popup appeared. Diagnostics record unmatched UIA tray items and failed forwarding attempts.

## What's new in 19.9.148
- Dock icons now use another app window or the app's executable icon when one window handle returns no icon; a generic Smart DE icon keeps every item visible as a fallback.
- Fully transparent window icons are rejected so the app icon fallback can be used instead of rendering a blank tile.
- Dock snapshots include process identity and icon readiness, so an icon that becomes available after startup replaces its placeholder without requiring a window state change.
- Pinned icon paths are included in refreshes and are now used when resolving Dock icons.

## What's new in 19.9.147
- Terminal Enter now submits commands through a handled-events preview hook; Shift+Enter explicitly inserts a multiline break.
- Tray right-click now sends one native callback at a time, confirms a menu appeared before stopping, and falls back to the Windows 11 tray route when the classic callback does not open one.
- Tray context menus opened through the classic callback are repositioned below the Smart DE Top Bar, and tray tiles refresh their captured process identity after an app restarts.
- Config normalization now repairs null startup-critical strings and drops invalid tray shortcut and desktop-fence entries instead of discarding the whole loaded configuration.
- Added a Settings action to restore the built-in Smart DE wallpaper after clearing or changing it.
- Setup now reuses the existing install identity and directory for in-place reinstall; Windows Restart Manager force-closes Smart DE before replacing its executable and does not relaunch the old build.

## What's new in 19.9.145
- Added a 2560×1600 Smart DE concept wallpaper as the first-run desktop default, with a theme-aware color tint and a lower-right “Made with ❤️ by Grouvya!” watermark. Existing wallpaper choices are preserved, and clearing or replacing the wallpaper remains respected.

## What's new in 19.9.144
- Added two hidden terminal Easter eggs with a celebratory trans flag window and a playful anti-violence reply.

## What's new in 19.9.143
- Right-clicking a tray icon now opens only its native Windows app menu; Smart DE's tray controls remain on middle-click. If the native menu cannot be found, Smart DE logs the failure instead of substituting its own menu.
- Enter now runs the selected terminal autocomplete completion or command-history result. Typed commands still run directly with Enter, and Start Menu / Settings Enter actions use the latest search query even if results were still debouncing.

## What's new in 19.9.142
- Tray activation verifies the cached process start time and executable path before sending callbacks or focusing a window, preventing stale PID reuse from targeting another app.
- Keeps distinct registered tray icons from the same executable and refuses ambiguous native Windows tray matches. Classic tray matching uses the toolbar label when one process owns multiple icons.
- Writes rate-limited tray discovery failures to `app.log`; hiding or restoring a tray icon now offers an Undo action.
- After three consecutive fast startup crashes, the watchdog makes one safe recovery launch that restores the native Windows taskbar and disables desktop replacement. If that recovery launch also exits within five seconds, automatic launch pauses until the next sign-in or unlock.
- Settings now keep the active page title visible, offer a saved compact-spacing option, and derive screen-reader names from control tooltips or visible text.

## What's new in 19.9.141
- Tray activation now sends the native tray icon's default action before considering process windows, so minimized-to-tray apps can restore through their own callback.
- Filters hidden helper, tool, and tiny windows out of tray activation and minimizes; clicking an icon no longer surfaces a blank utility window.
- Logs which tray fallback path was used when a native callback or real app window cannot be found.

## What's new in 19.9.140
- Replaced the Start Menu's eager tile tree with a recycling virtualized app list, retaining category headers, favorites, recents, keyboard launch, drag, and context actions.
- Bounded icon caching with least-recently-used eviction and safe negative entries; large catalogs no longer flush the full cache or repeatedly retry missing icons.
- Added versioned settings normalization and a last-known-good `config.json.bak`; a corrupt primary settings file now recovers from the backup before falling back to defaults.
- Made the watchdog's shared config atomic, added increasing retry delays after crashes, and exposed recent restart history, process uptime, and settings health in Settings and diagnostics.
- Rebuilds secondary bars and docks after monitor changes, and reasserts shell surfaces after resume from sleep.
- Standardized the new health and recovery actions on shared Fluent button styles.
- Kept Recent Apps in one Start Menu location and prevented a drag-and-drop gesture from also launching the app.

## What's new in 19.9.139
- Kept embedded module toast surfaces on Windows system colors in High Contrast mode.

## What's new in 19.9.138
- Removed the Start Menu's 160-app cap; all discovered apps now render in cancellable UI batches, with an explicit empty state.
- Cached Settings search metadata and debounced queries instead of traversing the full visual tree for each keystroke.
- Added a consent-based diagnostics ZIP with app/watchdog logs and basic system state, plus a bounded recent watchdog event in Settings.
- Expanded first-run guidance to explain optional desktop integration recovery and local-only AI command drafting.
- Recorded slow Dock scans, Start Menu batches, and Settings searches in the local app log.

## What's new in 19.9.137
- Rendered Start Menu tiles in small dispatcher batches so large app lists don’t block one long UI update; stale batches stop when a new search replaces them.

## What's new in 19.9.136
- Extended Windows high-contrast colors to embedded module theme snapshots and refreshed the active resource brushes when accessibility preferences change.
- Made Start Menu app tiles reachable and launchable from the keyboard with screen-reader names.
- Settings search now shows an explicit empty state when no controls match.

## What's new in 19.9.135
- Moved Dock window enumeration off the UI thread and prevented overlapping scans; scan failures are logged.
- Settings search now shows ranked matching controls with their section, supports keyboard selection, and focuses the chosen setting.
- Added Windows high-contrast system colors and removed glass/transparent surfaces while that mode is active.
- Added a confirmed one-click Windows shell restore action and clear desktop/watchdog recovery status in Settings.

## What's new in 19.9.134
- Added visible keyboard focus indicators and tooltip-derived accessible names to shared controls.

## What's new in 19.9.133
- Made shell exit cleanup resilient to an individual service failure so remaining recovery and shutdown steps still run.
- Added visible keyboard focus to shared buttons, toggles, text fields, and combo boxes.
- Reduced redundant work while typing in Start and scanning windows for the dock.

## What's new in 19.9.132
- Added terminal AI command drafting through a local Ollama model. Users describe a task, review or edit the generated command, then choose whether to send it.
- Improved Tab completion for full command lines from history and common subcommands/parameters; unrelated path matches no longer crowd those suggestions.
- Terminal input supports reviewed multi-line command drafts with Shift+Enter for a line break.

## What's new in 19.9.131
- Made Smart DE desktop integration a required installer task; setup cannot continue with it unchecked.

## What's new in 19.9.130
- Installer can enable the Smart DE desktop, taskbar, and Start menu with an optional checkbox and installs the watchdog when selected.
- Uninstaller stops the watchdog and restores the native taskbar, Windows file manager, and shell settings.

## What's new in 19.9.129
- Window grow motion now runs on each focus activation, with a debounce for the initial show. Jelly movement strength increased about fivefold.

## What's new in 19.9.128
- Keep the Windows taskbar hidden while Smart DE desktop replacement is active during shutdown, avoiding a taskbar flash on elevated restart; the watchdog owns crash recovery.

## What's new in 19.9.127
- Strengthened jelly dragging with elastic scale, skew, and rotation spring-back.

## What's new in 19.9.126
- Centralized window motion: windows grow from their center when shown, shrink away when closed, and flex briefly while moved. Individual entrance animations no longer stack on global motion.

## What's new in 19.9.124
- Reduced background polling in the Top Bar and dock to lower recurring system queries while keeping status updates responsive.

## What's new in 19.9.122
- Removed the redundant standalone Windows taskbar replacement toggle. The Smart DE desktop, taskbar, and Start menu setting now owns that behavior.
- Existing configurations with standalone taskbar replacement enabled migrate to the combined desktop setting and drop the obsolete setting on save.

## What's new in 19.9.121
- Flipper Login's elevated restart now carries the original user's roaming, local, and profile paths, so the elevated app reads the same settings and reapplies the configured taskbar mode.
- Desktop replacement re-hides the Windows taskbar immediately after loading the saved setting and validating the watchdog, reducing the visible taskbar gap during relaunch.
- Failed or corrupt config loads now preserve the original settings file instead of replacing it with defaults; save failures remain available through `ConfigService.LastSaveError` and the app log.
- Consolidated module launchers in the Start Menu. Removed duplicate Flipper Login, Anivia, and Hardware Info launch buttons from the Top Bar, duplicate emoji/renamer shortcuts, and the matching Command Palette launch entries.
- Removed the redundant Files button from Shell settings and repeated Settings entries from Top Bar context menus. Start Menu is the primary built-in launcher.
- Centralized Start Menu app launching so Enter, tile clicks, and the context menu share one dispatch path.
- Window entrances now reject stale queued animations, avoid transient bitmap-cache toggles, and clear transforms after completion. Dock motion no longer toggles bitmap caching, reducing flicker on repeat opens.

## What's new in 19.9.120
- Desktop image pastes and screenshot or recording captures now choose unique filenames, so a second save in the same second cannot overwrite the previous file.
- Temp cleanup skips files modified in the last 24 hours and skips directory trees containing recent files or reparse points, reducing the chance of deleting active app data or following a junction.

## What's new in 19.9.119
- Tray app close now verifies the saved window handle still belongs to the exact process before sending WM_CLOSE, preventing a stale handle from closing an unrelated app.
- Wallpaper file serving no longer grants every web origin cross-origin access, and large wallpaper assets stream from disk instead of loading fully into memory.
- Update downloads now accept only Smart DE GitHub release assets and trusted GitHub download redirects, enforce an installer size limit, and clean up incomplete downloads.
- Flipper Login no longer treats any same-named System32 DLL as its provider; status requires the bundled DLL or a registered provider at the expected path.

## What's new in 19.9.118
- Taskbar replacement now requires a running watchdog, prevents watchdog removal while active, and restores Windows taskbar and desktop surfaces if the watchdog stops.
- WSL settings now preserve unrelated .wslconfig and /etc/wsl.conf values.
- Moving a WSL distro now checks the destination before unregistering and attempts to restore the original distro if import fails; failed recovery exports are kept for manual recovery.
- ZIP folder extraction rejects archive paths outside its destination.
- Split operations no longer overwrite existing parts; merge reports missing parts instead of silently producing truncated output.
- WSL clone checks destination collisions and keeps the source distro version.

## What's new in 19.9.117
- Dispatcher failures now exit with a failure status so the watchdog can restart the app. Taskbar restoration is guaranteed during cleanup even if an earlier shutdown step fails.
- The watchdog adopts replacement UI processes before interpreting the old process exit and clears stale per-session handles on disconnect.
- Empty Recycle Bin now asks for confirmation in the dock and resource monitor.
- Folder copy and move operations reject destinations inside the source folder; cancelling a transfer no longer races task scheduling and leaves the progress UI stuck.
- Desktop ZIP operations use new destination names instead of overwriting existing archives or extraction folders.
- File encryption and decryption now create unique outputs and never truncate an existing output file.

## What's new in 19.9.116
- Smart DE desktop mode now requires its watchdog service, which is installed or started after confirmation and UAC approval as needed. It restarts the desktop after a crash and restores the Windows taskbar before relaunch.
- Exit and restore-taskbar actions are disabled while Smart DE desktop mode is active. Disabling that mode restores the Windows taskbar and makes exit available again.
- Removed duplicate system and power shortcuts from Settings and the top-bar user menu; the Start menu is the primary location for common launch and power actions. The extra power panel now contains only Task Manager, hibernate, and shutdown timer controls.
- Removed the duplicate per-user startup toggle; the watchdog service is the single Start with Windows control and also provides crash recovery.
- The desktop app and Windows startup now run with the signed-in user's normal token. Administrator approval is requested only for actions that need it, and the installer starts the app as the original user after setup.

## What's new in 19.9.115

- **Hardware Info layout** — removed the redundant Smart DE theme selector from the embedded title bar and sidebar. Hardware Info continues to receive and display its host theme.

## What's new in 19.9.114

- **Smart DE shell surfaces** — optional desktop, taskbar, and Start menu replacement. Explorer and Windows shell services stay running; this does not replace the Winlogon shell. Solo Windows-key and Ctrl+Esc presses open Smart DE Start, while Win+key shortcuts and Ctrl+Shift+Esc continue to work.
- **Desktop icon restoration** — Explorer's desktop icon view is hidden only while the mode is active and its prior visibility is restored when the mode is turned off or Smart DE exits.
- **Safer shell cleanup** — taskbar state is restored after Smart DE exits even when the watchdog service is installed; closing a hosted WSL app restores the target window's original styles before requesting close.

## What's new in 19.9.2

Fence dragging, fixed properly:

- **Drag icons inside fences** — you can now rearrange icons within
  a fence: drag an icon to a different spot inside its fence and it
  stays there (the order is saved). Dragging in from the desktop and
  dragging back out work as before, in both desktop modes.
- **No more accidental launches while dragging** — clicking an icon
  once and then quickly dragging it no longer opens the app
  mid-drag; double-clicking still opens it, as you'd expect.
- **Locked fences now say so** — if fences are locked, trying to drag
  an icon in or out tells you (and a note is written to the app log)
  instead of silently doing nothing. Every fence drag outcome —
  accepted, refused, dropped — is in the app log now, so any future
  drag problem can be diagnosed from the log alone.
- **Config safety** — if your settings file ever gets corrupted,
  Smart DE now keeps a copy (`config.json.bad`) before falling back
  to defaults, and a failed settings save is written to the app log
  instead of being lost silently.

## What's new in 19.9.1

Fixes for the two 19.9.0 features that didn't work, plus a tidy-up:

- **Fences work in Stacks mode too** — in 19.9.0, fences only existed
  on the free-icon desktop: if your icons were grouped into Smart
  Category Stacks, "New Fence" silently did nothing. Fences now
  appear in both desktop modes; in Stacks mode, right-click an icon
  inside a stack → "Add to Fence" (or drag it onto the fence).
  Creating a fence is now logged, and if creation ever fails you'll
  get a message instead of silence.
- **Icon Tint actually tints** — the tint is now blended straight
  into the icon pixels, so the colour and strength you pick in
  Settings → Appearance are exactly what you see, in menus and on the
  desktop. 100% is unmistakable; 0% is untouched icons, as before.
- **Duplicate buttons removed** — Settings had two "About Me" buttons
  (the sidebar one is the keeper) and two Emoji Folder Icon buttons;
  the Start Menu listed User Folder / Windows Settings / Control
  Panel twice (they stay in the Quick System strip at the top); and
  the Wi-Fi/Bluetooth panels could show two buttons for the same
  Windows Settings page (the panel footer's button is the keeper).
  Nothing was the only way to reach a feature — every action is still
  exactly where you'd expect it.

## What's new in 19.9.0

The big visual release — four new themes, a smoother dock, desktop
fences, and search that looks inside your groups:

- **Four new themes** — Aurora (teal-to-violet glass), Midnight
  (true-black with a neon accent), Blush (warm rose-gold) and Sage
  (calm green-grey), next to the existing light and dark themes in
  Settings → Appearance. Each theme also tunes how strongly your
  wallpaper is dimmed behind panels, and Midnight suggests its neon
  accent when you switch to it.
- **Dock, menu & terminal polish** — the dock now magnifies smoothly as
  your cursor moves across it (with a subtle icon reflection), the
  Start Menu opens with a soft staggered fade, has a Places column and
  a glowing search box, and the terminal gets its own colour schemes
  (Grouvya Dark / Grouvya Light), pill-shaped tabs, adjustable
  transparency and a springy dropdown.
- **Desktop Fences** — right-click the desktop → "New Fence" to create
  a titled container; drag icons in and out, rename it, resize it,
  organise it, and lock all fences from Settings when they're just
  right. Discarding a fence returns its icons to the desktop.
- **Icon Tint** — one Appearance setting washes the icons in Smart DE's
  menus AND on the desktop (fences included) with a colour of your
  choice, at the strength you choose. 0% = untouched icons.
- **Search inside groups** — Start Menu search now also finds icons
  that live inside a Fence or a Stack, and tells you where they live
  ("in Fence: Games"). Collapsed groups are searched too.
- **Widget pinning** — the desktop widgets panel can be pinned in place
  (pin button in its header) so it never gets dragged by accident; its
  position is now remembered, and the old collapse button is gone.
- **Tray quit & kill** — right-click a tray icon in the Top Bar to quit
  that app gracefully, or force-kill it if it won't close (with a
  confirmation). System processes are protected and can't be touched.
- **Window-shake fix** — windows no longer jitter or fight the Top Bar
  and Dock when they're dragged or snapped near the screen edges.

## What's new in 19.8.7

A bug-fix release:

- **Fixed the Dock deforming when auto-hide is turned off** — with
  "Auto-Hide Bottom Dock" disabled, the dock could collapse into a flat,
  squashed strip with clipped icons. The dock now always keeps its full
  height and layout in both modes; auto-hide only changes whether it
  slides away, nothing else.
- **Under-the-hood hardening** — a full code review pass: the Resource
  Monitor's storage scans can no longer leave the window stuck on
  "Scanning…" if a scan fails, and your settings file is now saved
  atomically, so Smart DE being closed at the wrong moment can no longer
  corrupt it and reset everything to defaults.

## What's new in 19.8.6

Three fixes from real-world testing: a new rule for the taskbar-restore
button, a rebuilt Wi-Fi engine, and a Bluetooth scan that actually finds
devices.

- **"Restore Windows Taskbar & Exit" is now disabled while the Smart DE
  service is installed** — greyed out in Settings and in the Top Bar user
  menu, with a short note explaining why. The moment you uninstall the
  service (Settings → Windows Service), the button comes back — no app
  restart needed. While the service is installed, closing Smart DE also
  leaves the Windows taskbar as it is. Plain behaviour is otherwise
  unchanged: with no service installed, exit restores the taskbar as
  before.
- **Wi-Fi rebuilt on the modern Windows Wi-Fi engine** — the same
  Windows radio technology that works reliably for Bluetooth on your PC
  now runs the Wi-Fi panel too: radio on/off, scanning, connecting with
  a password, disconnecting. Connect results are real (Windows reports
  success or exactly why not — wrong password, out of range, timed
  out), and if Windows refuses the modern engine, the panel explains
  why and falls back to the classic engine instead of failing quietly.
- **Bluetooth discovery fixed** — the old scan could only ever list
  devices Windows already knew, so new devices never appeared. The scan
  now combines four sources (paired devices, unpaired classic and LE
  discovery, LE advertisements, and a classic Windows inquiry), each
  device labelled with how it was found, plus a Rescan button. Pairing
  works from the discovered list, and if Windows is blocking app access
  to Bluetooth, the panel says so and offers a button to the right
  Settings page.

## What's new in 19.8.5

A startup-reliability fix.

- **Fixed: the app could fail to start at all in 19.8.4** — on some
  machines double-clicking the exe did literally nothing: no window, no
  error. Startup is now protected end to end, and the packaging is back
  to exactly the 19.8.3 recipe that started reliably (the 19.8.4 build
  had quietly changed how the single-file exe is packed, in the same
  release that added the Bluetooth support).
- **If it ever fails to start again, it now leaves a
  `startup-crash.txt`** — next to the exe (and a copy in the Windows
  temp folder). The file records every launch and the full text of any
  startup error, so a failed start is never invisible again: send us
  that file and we can see exactly what happened.
- **Bluetooth stays, but loads later** — the Windows Bluetooth support
  added in 19.8.4 is now only loaded when you actually open the
  Bluetooth panel, never while the app is starting.

Everything else is unchanged from 19.8.4 (shell mode removed, Explorer
never auto-started, first-run autostart question, Win-key block toggle,
Wi-Fi and Bluetooth panels).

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
