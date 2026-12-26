using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace GrouvyaDesktop.Services
{
    /// <summary>
    /// The one packaged-app (Microsoft Store / UWP / MSIX) activation helper,
    /// used by every launch surface — Start Menu, desktop icons, Dock, Run
    /// dialog, Command Palette — via Win32ShellService.Launch, and by the
    /// Shell Compatibility layer for the Windows experience hosts.
    ///
    /// Why this exists (the 19.8.2 "Class not registered" fix): packaged apps
    /// used to be launched with ShellExecute on the "shell:AppsFolder\&lt;AUMID&gt;"
    /// parsing name. ShellExecute routes that name through shell COM plumbing
    /// hosted by explorer.exe; when Explorer is not running as the shell that
    /// plumbing is missing and Windows itself pops up a raw
    /// "Class not registered" (REGDB_E_CLASSNOTREG, 0x80040154) dialog —
    /// .NET's Process.Start calls ShellExecuteEx WITHOUT SEE_MASK_FLAG_NO_UI,
    /// so the app could not suppress it. IApplicationActivationManager is the
    /// documented activation API that does not depend on the shell namespace
    /// at all.
    ///
    /// Activation chain:
    ///   1. IApplicationActivationManager.ActivateApplication, executed on a
    ///      dedicated STA (ASTA) thread — the activation manager must not be
    ///      created on an MTA thread-pool thread, which is how the previous
    ///      ShellCompatService code path invoked it from Task.Run / Timer
    ///      callbacks.
    ///   2. If that fails (any HRESULT, including 0x80040154) and shell mode
    ///      with the compatibility setting allows it: start the Explorer
    ///      companion, wait briefly for it, and retry the activation once.
    ///   3. Last resort: explorer.exe started via CreateProcess
    ///      (UseShellExecute = false, so no shell error UI can appear) with
    ///      the "shell:AppsFolder\&lt;AUMID&gt;" argument.
    /// Every step is logged to app.log; nothing here can show a system error
    /// dialog or throw to the caller.
    /// </summary>
    public static class PackagedAppActivator
    {
        public readonly struct ActivationResult
        {
            public bool Success { get; init; }
            public int HResult { get; init; }
        }

        private enum ActivateOptions : uint
        {
            None = 0,
            NoErrorUI = 0x00000002,
        }

        [ComImport]
        [Guid("2e941141-7f97-4756-ba1d-9decde894a3d")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IApplicationActivationManager
        {
            // Only the first vtable slot is declared — that is all we call.
            [PreserveSig]
            int ActivateApplication(
                [MarshalAs(UnmanagedType.LPWStr)] string appUserModelId,
                [MarshalAs(UnmanagedType.LPWStr)] string? arguments,
                ActivateOptions options,
                out uint processId);
        }

        private static readonly Guid ApplicationActivationManagerClsid = new("45BA127D-10A8-46EA-8AB7-56EA9078943C");

        /// <summary>E_FAIL — reported when an activation attempt itself
        /// errors without a more specific HRESULT, or never answers.</summary>
        private const int HrFail = unchecked((int)0x80004005);

        /// <summary>REGDB_E_CLASSNOTREG — the exact error from the bug
        /// report; used when the activation manager coclass cannot even be
        /// instantiated.</summary>
        private const int HrClassNotRegistered = unchecked((int)0x80040154);

        private static void Log(string message)
        {
            try
            {
                string dir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "GrouvyaDesktop");
                Directory.CreateDirectory(dir);
                File.AppendAllText(Path.Combine(dir, "app.log"),
                    $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] AppActivation: {message}{Environment.NewLine}");
            }
            catch { }
        }

        /// <summary>Activates a packaged app by AppUserModelID through the
        /// full fallback chain described on the class. Never throws.</summary>
        public static ActivationResult Activate(string appUserModelId, string? arguments)
        {
            if (string.IsNullOrWhiteSpace(appUserModelId))
                return new ActivationResult { Success = false, HResult = HrFail };

            // 1) The activation manager, on a proper STA thread.
            var first = TryActivateOnStaThread(appUserModelId, arguments);
            if (first.Success) return first;
            Log($"ActivateApplication('{appUserModelId}') failed with HRESULT 0x{first.HResult:X8}.");

            // 2) Shell mode: some Windows builds only wire up packaged-app
            //    activation once an explorer.exe process exists. Start the
            //    Explorer companion (setting permitting) and retry once.
            if (ShellCompatService.IsShellModeActive() &&
                ConfigService.Current.KeepExplorerForCompatibility)
            {
                bool explorerWasRunning = IsProcessRunning("explorer");
                ShellCompatService.StartExplorerCompanionIfNeeded();
                if (!explorerWasRunning) WaitForProcess("explorer", 1800);
                var second = TryActivateOnStaThread(appUserModelId, arguments);
                if (second.Success)
                {
                    Log($"activated '{appUserModelId}' on the retry behind the Explorer companion.");
                    return second;
                }
                Log($"retry of '{appUserModelId}' behind the Explorer companion failed with HRESULT 0x{second.HResult:X8}.");
                first = second;
            }

            // 3) Explorer via CreateProcess — no ShellExecute involved, so
            //    Windows cannot show its own error dialog for this attempt.
            if (TryExplorerCreateProcess(appUserModelId))
                return new ActivationResult { Success = true, HResult = 0 };

            return first;
        }

        /// <summary>Runs IApplicationActivationManager.ActivateApplication
        /// on a dedicated STA thread and marshals the result back. Creating
        /// the manager on the (MTA) thread-pool threads that background
        /// callers run on can itself fail with 0x80040154 / apartment
        /// errors, which is why this hop exists.</summary>
        private static ActivationResult TryActivateOnStaThread(string appUserModelId, string? arguments)
        {
            int hr = HrFail;
            bool success = false;
            try
            {
                var thread = new Thread(() =>
                {
                    try
                    {
                        var type = Type.GetTypeFromCLSID(ApplicationActivationManagerClsid);
                        if (type == null)
                        {
                            hr = HrClassNotRegistered;
                            return;
                        }
                        if (Activator.CreateInstance(type) is not IApplicationActivationManager manager)
                        {
                            hr = HrClassNotRegistered;
                            return;
                        }
                        try
                        {
                            hr = manager.ActivateApplication(
                                appUserModelId,
                                string.IsNullOrEmpty(arguments) ? null : arguments,
                                ActivateOptions.NoErrorUI,
                                out uint pid);
                            success = hr >= 0;
                            if (success)
                                Log($"activated '{appUserModelId}' (pid {pid}).");
                        }
                        finally
                        {
                            Marshal.FinalReleaseComObject(manager);
                        }
                    }
                    catch (COMException comEx)
                    {
                        hr = comEx.HResult;
                    }
                    catch (Exception ex)
                    {
                        hr = ex.HResult != 0 ? ex.HResult : HrFail;
                        Log($"activation of '{appUserModelId}' threw on the STA thread: {ex.Message}");
                    }
                });
                thread.SetApartmentState(ApartmentState.STA);
                thread.IsBackground = true;
                thread.Start();
                if (!thread.Join(TimeSpan.FromSeconds(20)))
                {
                    Log($"activation of '{appUserModelId}' did not answer within 20 s — abandoning this attempt.");
                    return new ActivationResult { Success = false, HResult = HrFail };
                }
            }
            catch (Exception ex)
            {
                Log($"activation of '{appUserModelId}' could not start its STA thread: {ex.Message}");
                return new ActivationResult { Success = false, HResult = ex.HResult != 0 ? ex.HResult : HrFail };
            }
            return new ActivationResult { Success = success, HResult = hr };
        }

        private static bool TryExplorerCreateProcess(string appUserModelId)
        {
            try
            {
                string explorer = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
                Process.Start(new ProcessStartInfo(explorer, $"\"shell:AppsFolder\\{appUserModelId}\"")
                {
                    UseShellExecute = false
                });
                Log($"started '{appUserModelId}' via explorer.exe (CreateProcess fallback).");
                return true;
            }
            catch (Exception ex)
            {
                Log($"explorer.exe CreateProcess fallback for '{appUserModelId}' failed: {ex.Message}");
                return false;
            }
        }

        private static bool IsProcessRunning(string processName)
        {
            try
            {
                var procs = Process.GetProcessesByName(processName);
                foreach (var p in procs) p.Dispose();
                return procs.Length > 0;
            }
            catch { return false; }
        }

        private static void WaitForProcess(string processName, int timeoutMs)
        {
            int waited = 0;
            while (waited < timeoutMs)
            {
                if (IsProcessRunning(processName)) return;
                Thread.Sleep(150);
                waited += 150;
            }
        }
    }
}
