# Smart DE bug and security audit — v19.9.155

**Date:** 2026-12-28  
**Review type:** Static source review  
**Status:** Initial findings snapshot; follow-up dispositions are recorded below.

## Follow-up security patch as of v19.9.218

- **SEC-14 (High, conditional on an attacker-controlled reparse point in the destination):** Fixed in source. Archive extraction and archive preview now reject reparse-point destination directories and target files, use the shared root-contained validator for archive-browser destinations, and check declared sizes without overflow. This closes the gap where lexical Zip Slip validation alone could still traverse a junction during an elevated extraction.
- **SEC-15 (High, WSL app entry command injection):** Fixed in source. WSL app Exec commands are now parsed into bounded arguments and individually shell-quoted before launch, including the sudo path; malformed input is rejected.

## Follow-up status as of v19.9.180

- **SEC-01:** Fixed in source in v19.9.156. Watchdog registration now checks the service image path and removes an existing unsafe registration when it can.
- **SEC-02:** Fixed in source in v19.9.157. Imported widget and scheduled commands require per-command approval; older settings are migrated to the paused state.
- **SEC-03:** Fixed in source in v19.9.158. Junction creation no longer interpolates paths into `cmd.exe`.
- **SEC-04:** Fixed in source in v19.9.164. Flipper Login checks the provider DLL source before registering it for Windows logon.
- **SEC-05:** Fixed in source in v19.9.163. Authenticode-verification exceptions now reject the installer instead of allowing it.
- **SEC-06:** Fixed in source in v19.9.165. Elevated launches of built-in Windows commands now use explicit System32 paths.
- **SEC-07:** Fixed in source in v19.9.166. Online icon responses are streamed with a 16 MiB cap.
- **SEC-08:** Fixed in source in v19.9.167. Flipper Login now validates and secures machine-wide authentication data before elevated use.
- **REL-06:** Fixed in source in v19.9.168. Configuration imports are capped at 8 MiB before deserialization.
- **SEC-09:** Fixed in source in v19.9.169. LocalSystem watchdog logging uses a separately ACL-protected directory and rejects reparse/hard links.
- **SEC-10:** Fixed in source in v19.9.170. Flipper Login update downloads are streamed with size limits into unique temp files.
- **SEC-11:** Fixed in source in v19.9.171. Flipper Login bounds GitHub release metadata and validates the release page URL before opening it.
- **REL-07:** Fixed in source in v19.9.172. App discovery serializes scans with a separate lock and keeps cache reads short for UI callers.
- **SEC-12:** Fixed in source in v19.9.173. Smart DE updater bounds release and checksum responses and validates release page URLs.
- **REL-08:** Fixed in source in v19.9.174. File Manager startup no longer probes mapped network drive readiness and capacity synchronously.
- **SEC-13:** Fixed in source in v19.9.176. AI terminal success and error bodies are capped at 1 MiB before parsing or display.
- **REL-09:** Fixed in source in v19.9.177. Config and backup reads are capped at 16 MiB, and oversized corrupt input is not copied during recovery.
- **REL-10:** Fixed in source in v19.9.180. The watchdog's Program Files ACL check no longer mistakes standard read-and-execute entries for writable permissions.
- **REL-01:** Fixed alongside SEC-01: an existing-service image-path update now checks SCM's result and fails closed.
- **REL-02:** Retracted after checking Microsoft documentation; see the correction below.
- **REL-03:** Fixed in source in v19.9.159.
- **REL-04:** Fixed in source in v19.9.160.
- **REL-05:** Fixed in source in v19.9.161.
- **Follow-up scan:** Battery Health Report stale-file success was fixed in source in v19.9.162.

These changes were compile-verified. The installer has not been rebuilt, so the fixes are not yet deployed to an installed copy.

## Executive summary

This pass found two high-impact security issues that needed priority review, plus reliability defects in service repair, process-launch status reporting, and service-launched user environments. No confirmed critical-severity issue was established from source review alone.

The most serious issue is conditional: if the watchdog service points to an executable or containing directory that a standard user can modify, the service can later launch that modified file as LocalSystem. The default installer path is under Program Files, which is normally protected, but setup permits a different install directory and the service installer does not check its ACL.

Importing an untrusted Smart DE profile can also install custom widget commands that run as the signed-in user when the Widgets window is opened and on later refreshes. That is arbitrary code execution with the importing user's permissions; the import flow does not warn about executable widget content.

## Findings

### SEC-01 — Watchdog may run a user-writable executable as LocalSystem

**Severity:** High, conditional privilege escalation  
**Confidence:** High for the execution chain; installed-directory exposure depends on ACLs  
**Location:** [ServiceManager.cs:248](../../Services/ServiceManager.cs#L248), [ServiceManager.cs:257](../../Services/ServiceManager.cs#L257), [installer.iss:9](../../installer.iss#L9), [installer.iss:10](../../installer.iss#L10)

`ServiceManager.Install()` registers the current executable as the auto-start service image and passes `null` for the service account. Microsoft documents that a null `lpServiceStartName` makes `CreateService` use LocalSystem. The service later starts that image for its watchdog work.

If the executable or any parent directory is writable by a standard user, that user can replace the service image and gain LocalSystem execution on service start. The default `{autopf}` location is usually ACL-protected, but `UsePreviousAppDir` and the installer directory picker allow installations elsewhere. The code does not reject a user-writable path or verify its ACL before installing/updating the service.

**Suggested direction:** Before registering or updating the service, verify that the executable and containing directory are not writable by non-admin users. Prefer a protected service-host copy in a machine-protected location and refuse service installation when that invariant cannot be guaranteed. Check existing service image and ACLs during upgrades too.

Reference: [Microsoft Learn: CreateServiceW](https://learn.microsoft.com/en-us/windows/win32/api/winsvc/nf-winsvc-createservicew) documents the LocalSystem default when `lpServiceStartName` is null.

### SEC-02 — Importing an untrusted profile can execute custom widget commands

**Severity:** High for untrusted profiles; requires the user to import the profile and show Widgets  
**Confidence:** High  
**Location:** [SettingsWindow.xaml.cs:2558](../../Views/SettingsWindow.xaml.cs#L2558), [ConfigService.cs:154](../../Services/ConfigService.cs#L154), [ConfigService.cs:290](../../Services/ConfigService.cs#L290), [DesktopWidgetsWindow.xaml.cs:196](../../Views/DesktopWidgetsWindow.xaml.cs#L196), [DesktopWidgetsWindow.xaml.cs:1258](../../Views/DesktopWidgetsWindow.xaml.cs#L1258), [DesktopWidgetsWindow.xaml.cs:1293](../../Views/DesktopWidgetsWindow.xaml.cs#L1293)

Profile import deserializes and saves the full configuration, including `CustomWidgets.Command`. When the Widgets window becomes visible, it force-refreshes custom widgets. Each widget command is then started through `cmd.exe /c` or PowerShell `-EncodedCommand`, with the current user's permissions. Later visible-window refreshes execute it again according to its configured interval. The import dialog does not identify or ask approval for executable widget commands.

The same path permits an imported profile to contain an arbitrarily large number of custom widgets. A forced refresh runs all due commands concurrently, so a crafted profile can also create a process and resource-exhaustion spike.

**Suggested direction:** Treat imported commands as executable content: show the commands and require explicit approval, or disable/strip commands on import until the user enables them. Cap widget count and concurrent processes, and retain per-command timeouts.

### REL-01 — Service reinstall can report success while leaving a stale service image

**Severity:** Medium  
**Confidence:** High  
**Location:** [ServiceManager.cs:264](../../Services/ServiceManager.cs#L264), [ServiceManager.cs:270](../../Services/ServiceManager.cs#L270)

When the service already exists, the code attempts `OpenService`, `ChangeServiceConfig`, and `ChangeServiceConfig2`, but ignores their return values. Even if opening the existing service fails or the binary-path update fails, the method returns `(true, "")`. After an upgrade or move, the watchdog can continue pointing at an old or missing executable while the UI reports successful installation.

**Suggested direction:** Check every native API result and return the corresponding Win32 error. Read back the service configuration after an update and verify the registered image path.

### REL-02 — Retracted: desktop cut-and-paste across volumes

The earlier claim that `File.Move(srcFull, dest)` necessarily fails across volumes was incorrect. Microsoft documents that cross-volume `File.Move` is equivalent to copying and deleting after a successful copy. No code change is warranted for this finding. [Microsoft Learn: File.Move](https://learn.microsoft.com/en-us/dotnet/api/system.io.file.move?view=net-10.0)

### REL-03 — Service launch ignores failure to create the user's environment block

**Severity:** Medium-low  
**Confidence:** High for the unchecked result; impact is conditional  
**Location:** [SmartDeServiceHost.cs:409](../../Services/SmartDeServiceHost.cs#L409), [SmartDeServiceHost.cs:417](../../Services/SmartDeServiceHost.cs#L417)

`CreateEnvironmentBlock` returns a success flag, but the result is ignored. The code then calls `CreateProcessAsUser` with `CREATE_UNICODE_ENVIRONMENT` and whatever pointer was returned. If environment creation fails, the UI may start with the service process's environment instead of the signed-in user's environment, which can produce incorrect profile paths or startup behavior.

**Suggested direction:** Check the return value, log the Win32 error, and either retry/fail safely or use a documented fallback environment. Add an explicit health event so a failed user-session launch is distinguishable from a UI crash.

### REL-04 — Shortcut creation reports/selects a shortcut even after failure or timeout

**Severity:** Low  
**Confidence:** High  
**Location:** [FileManagerWindow.xaml.cs:2290](../../Views/FileManagerWindow.xaml.cs#L2290), [FileManagerWindow.xaml.cs:2306](../../Views/FileManagerWindow.xaml.cs#L2306)

The PowerShell process result is ignored. `WaitForExit(3000)` can return false or the process can exit nonzero, but the code still refreshes the folder and selects the expected `.lnk` path. This leaves the UI implying success when no shortcut exists, and a timed-out child may remain running.

**Suggested direction:** Treat timeout and nonzero exit as failure, stop a timed-out process, and only refresh/select after verifying the `.lnk` exists.

### REL-05 — ISO mount/unmount reports success without checking PowerShell result

**Severity:** Low to medium  
**Confidence:** High  
**Location:** [FileManagerWindow.xaml.cs:5923](../../Views/FileManagerWindow.xaml.cs#L5923), [FileManagerWindow.xaml.cs:5931](../../Views/FileManagerWindow.xaml.cs#L5931)

The code waits up to five seconds but ignores both the timeout result and the PowerShell exit code. It then refreshes the sidebar and always shows a toast saying the image was mounted or unmounted. Failed permissions, invalid image state, or a timed-out operation can therefore be reported as success.

**Suggested direction:** Capture and check the exit code and timeout result, then show success only after verifying the image's actual mount state.

### SEC-03 — Junction creation passes paths through `cmd.exe`; injection is not confirmed

**Severity:** Low security hardening / reliability concern  
**Confidence:** Medium that valid percent-containing paths can be altered; command injection not proven in this review  
**Location:** [FileManagerWindow.xaml.cs:5621](../../Views/FileManagerWindow.xaml.cs#L5621)

The junction path and target are interpolated into a `cmd.exe /c` command. Quoting does not prevent `cmd.exe` environment-variable expansion, so a valid path containing a `%NAME%` sequence can be changed before `mklink` receives it. This can create the wrong link or make an operation fail. I did not establish a reliable arbitrary-command execution exploit from the current code, so this is not reported as confirmed RCE.

**Suggested direction:** Avoid shell command construction. Use a native junction API or a dedicated helper that passes paths without `cmd.exe` parsing.

## Additional security findings from follow-up scan

### SEC-04 — Flipper credential-provider registration could elevate a mutable DLL

**Severity:** High, conditional local privilege escalation  
**Confidence:** High for the copy-and-register chain; exposure depends on the source directory ACL  
**Location:** [CredentialProviderRegistrar.cs:105](../../Modules/FlipperLogin/Core/Security/CredentialProviderRegistrar.cs#L105), [CredentialProviderRegistrar.cs:110](../../Modules/FlipperLogin/Core/Security/CredentialProviderRegistrar.cs#L110), [CredentialProviderRegistrar.cs:117](../../Modules/FlipperLogin/Core/Security/CredentialProviderRegistrar.cs#L117)

The elevated registrar selected a bundled DLL from beside the app or its assets, copied it into System32, and registered it as a Windows Credential Provider. A standard-user-writable source could therefore be replaced before the elevated copy, after which Windows would load that DLL in the logon process. The registrar now rejects sources outside Program Files and checks the file and its parent ACLs, ownership, and reparse points before copying or registering.

### SEC-05 — Authenticode-verification exceptions failed open in the updater

**Severity:** Medium  
**Confidence:** High  
**Location:** [UpdateCheckerService.cs:248](../../Services/UpdateCheckerService.cs#L248), [UpdateCheckerService.cs:292](../../Services/UpdateCheckerService.cs#L292)

The updater accepted an installer when Authenticode verification threw an exception. That could bypass signature validation if the verification API failed. The catch now logs the error and rejects the installer; the caller reports that verification failed or could not complete.

### SEC-06 — Elevated built-in commands could resolve from the current directory

**Severity:** Medium, conditional local privilege escalation through an elevation prompt  
**Confidence:** High for the search order and the affected launch path  
**Location:** [Win32ShellService.cs](../../Services/Win32ShellService.cs)

Admin actions passed bare names such as `powershell.exe` to `ShellExecuteEx`. Microsoft documents that executable lookup checks the current working directory before the Windows and System32 directories. If Smart DE was started with an attacker-controlled working directory containing a same-named executable, an admin launch could run that file after the user accepted UAC. The launch service now maps common built-in Windows commands to explicit files under the system directory before invoking ShellExecuteEx.

Reference: [Microsoft Learn: Application Registration — Finding an Application Executable](https://learn.microsoft.com/en-us/windows/win32/shell/app-registration)

### SEC-07 — Online icon responses were buffered without a size limit

**Severity:** Low, remote resource exhaustion  
**Confidence:** High  
**Location:** [OnlineIconService.cs](../../Modules/EmojiFolderIcon/Core/OnlineIconService.cs)

The online icon service read metadata, SVG, and image responses fully into memory and then cached them without checking their size. A broken or compromised upstream could return a very large payload and cause memory or cache exhaustion. Responses now use header-first streaming, reject an announced size above 16 MiB, and enforce the same cap while reading chunked responses.

### SEC-08 — Flipper Login machine-wide authentication data could be pre-created by a standard user

**Severity:** High, conditional local credential-provider trust abuse  
**Confidence:** High for the writable ProgramData creation path and missing source validation; native provider impact is based on the documented data flow and cannot be fully confirmed without its source  
**Location:** [ConfigStore.cs](../../Modules/FlipperLogin/Core/Security/ConfigStore.cs), [DpapiVault.cs](../../Modules/FlipperLogin/Core/Security/DpapiVault.cs), [CredentialProviderRegistrar.cs](../../Modules/FlipperLogin/Core/Security/CredentialProviderRegistrar.cs)

Flipper Login stores registered public keys and provider configuration under `%ProgramData%\FlipperLogin`. Standard users can create application folders beneath ProgramData, while the original store code did not verify ownership or reparse points before elevated operations trusted files there. A user could pre-create the store and seed authentication data before an administrator enabled the provider. Elevated reads and writes now validate the store owner and path, reset the store and file ACLs to SYSTEM/Administrators control with user read access, and refuse files or directories owned by a non-admin account or routed through reparse points. The DPAPI vault applies the same checks and retains its stricter SYSTEM/Administrators-only ACL.

### REL-06 — Large profile imports could exhaust memory and stall Settings

**Severity:** Low  
**Confidence:** High  
**Location:** [ConfigService.cs](../../Services/ConfigService.cs)

Profile import read the selected JSON file fully into memory and deserialized it without a size limit. An oversized profile could allocate large memory and block the Settings UI. Imports now copy at most 8 MiB into a bounded buffer and reject larger files before deserialization.

### SEC-09 — LocalSystem watchdog logging followed a user-writable path

**Severity:** High, conditional privileged file-write primitive  
**Confidence:** High for the write boundary and lack of path validation; exploitability depends on the filesystem link target  
**Location:** [ServiceManager.cs](../../Services/ServiceManager.cs)

The watchdog ran as LocalSystem and appended to `%ProgramData%\GrouvyaDesktop\service.log`. The UI creates the parent directory in the standard-user session, and the service did not check the log path for reparse points or hard links before appending. A pre-created link could redirect privileged logging to another file. Logs now use the separate `%ProgramData%\GrouvyaDesktopWatchdogLogs` directory, which standard users cannot replace after creation; the service rejects reparse-point paths, non-admin-owned files, and files with more than one hard link before writing.

### SEC-10 — Flipper Login updater buffered an unbounded installer into a predictable path

**Severity:** Low, remote resource exhaustion and temp-file collision  
**Confidence:** High  
**Location:** [MainWindow.xaml.cs](../../Modules/FlipperLogin/UI/Views/MainWindow.xaml.cs)

The standalone Flipper Login updater buffered its installer and checksum file fully in memory and used the release-provided installer filename directly under the temp directory. A large or malformed release response could exhaust memory, and repeated downloads reused a predictable filename. Downloads now stream with a 512 MiB installer cap and 1 MiB checksum cap, validate the PE header, hash while writing to a unique `CreateNew` temp file, and delete the file on failed validation.

### SEC-11 — Flipper Login release metadata was unbounded and its page URL was trusted

**Severity:** Low, remote resource exhaustion and URL validation gap  
**Confidence:** High for unbounded response allocation; the URL risk depended on an unexpected or compromised API response  
**Location:** [MainWindow.xaml.cs](../../Modules/FlipperLogin/UI/Views/MainWindow.xaml.cs)

The standalone Flipper Login updater read the GitHub release JSON response fully into memory and opened its `html_url` without validating the destination. Release metadata is now streamed with a 2 MiB limit. Before the release page is handed to Windows, the URL must use HTTPS on `github.com` and point to the expected Flipper Login release path.

### REL-07 — App discovery refresh could block the Start menu while scanning

**Severity:** Medium, intermittent UI stall  
**Confidence:** High for lock contention; duration depended on installed apps, icon extraction, WSL state, and filesystem responsiveness  
**Location:** [AppDiscoveryService.cs](../../Services/AppDiscoveryService.cs), [StartMenuWindow.xaml.cs](../../Views/StartMenuWindow.xaml.cs)

`GetAllApps` held the cache lock for the full catalog build. `StartMenuWindow.OpenMenu` calls `TryGetCachedApps` synchronously on the UI thread, so opening Start during a background refresh could wait on shortcut enumeration, icon extraction, or WSL discovery. A separate scan lock now serializes refreshes; the cache lock is held only while checking or replacing the snapshot, so Start can use the previous catalog immediately.

### SEC-12 — Smart DE updater trusted unbounded release metadata and checksum responses

**Severity:** Low, remote resource exhaustion and URL validation gap  
**Confidence:** High for unbounded allocations; URL risk depended on an unexpected or compromised API response  
**Location:** [UpdateCheckerService.cs](../../Services/UpdateCheckerService.cs)

The Smart DE updater fully buffered GitHub release JSON and SHA-256 checksum assets, then passed the API's release page URL to the shell. Both text responses now use bounded streaming reads (2 MiB for metadata and 1 MiB for checksums). Release pages must use HTTPS on `github.com` and point to the Smart DE releases path before the URL can be returned to Settings.

### REL-08 — File Manager startup probed disconnected mapped drives synchronously

**Severity:** Medium, intermittent launch/UI stall  
**Confidence:** High for synchronous network-drive readiness/space probes; the delay depends on Windows and network timeout behavior  
**Location:** [FileManagerWindow.xaml.cs](../../Views/FileManagerWindow.xaml.cs)

The File Manager constructor and “This PC” view queried `IsReady`, volume labels, and free space for every drive, including disconnected mapped network shares. File Manager now skips network shares in the local Drives list and folder tree, lists them in the Network section, and avoids readiness and capacity probes when rendering the “This PC” entries.

### SEC-13 — AI terminal accepted an unbounded local model response

**Severity:** Low, local resource exhaustion/UI stall  
**Confidence:** High for unbounded JSON parsing; impact depends on the configured local Ollama service  
**Location:** [AiTerminalCommandService.cs](../../Services/AiTerminalCommandService.cs)

AI command generation read the Ollama response without a size limit before JSON parsing, including error bodies. Both paths now stream into a bounded buffer and reject responses above 1 MiB before parsing or display.

### REL-09 — Settings recovery could read and copy oversized files without bounds

**Severity:** Low, startup resource exhaustion  
**Confidence:** High for unbounded reads and copy behavior; triggering requires an unusually large or malformed user config/backup  
**Location:** [ConfigService.cs](../../Services/ConfigService.cs)

Settings startup and backup recovery used `File.ReadAllText` with no input limit. On failure, it also copied the primary file to `.bad`, even if the file was extremely large. Both config reads now use a 16 MiB bounded buffer; oversized files are left intact and not copied during recovery.

## Already addressed in v19.9.155

The preceding debug work in this workspace addressed several other reliability problems: service start/stop now waits for confirmed SCM state, command-line service operations return failure exit codes, file-manager transfer status no longer counts failed operations as success, replace operations preserve the old destination in the Recycle Bin, Git child processes have timeout/drain handling, and file-manager moves use a cross-volume-aware move path. These fixes are not counted as open findings above.

## Scope and limits

This is a source-level review of the main WPF app, service/watchdog, installer, profile/widget import path, and selected file-manager paths. It did not include exploit attempts, runtime interaction with Windows 11 shell internals, all hardware integrations, or every feature module. The bundled Flipper Credential Provider was inspected as a PE artifact: it declares ASLR and NX, but does not declare Control Flow Guard and is unsigned. The compiled DLL has no corresponding native source in this checkout, and no native decompiler is configured, so its credential-authentication logic and mitigation settings could not be reviewed or changed here. No automated tests or installer build were run for this audit.

No confirmed static deadlock was established in this pass. A reliable diagnosis of intermittent hangs and tray activation failures still needs runtime logs or a process dump while the issue is occurring.
