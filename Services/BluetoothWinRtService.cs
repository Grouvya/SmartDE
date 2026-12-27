using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.Advertisement;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using Windows.Devices.Bluetooth.Rfcomm;
using Windows.Devices.Enumeration;
using Windows.Foundation;
using Windows.Networking;
using Windows.Networking.Sockets;
using Windows.Devices.Radios;

namespace GrouvyaDesktop.Services
{
    /// <summary>One Bluetooth device as the panel shows it. Wraps the live
    /// WinRT DeviceInformation so pairing operations act on the real object.</summary>
    public sealed class BtDevice
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        public bool IsPaired { get; set; }
        public bool IsConnected { get; set; }
        /// <summary>"Classic" or "LE".</summary>
        public string Kind { get; set; } = "Classic";
        /// <summary>Which discovery source found this device (19.8.6):
        /// "Paired list", "Discovery", "LE advertisement" or
        /// "Classic inquiry". Shown in the panel row and the log, so a
        /// sighting can always be traced to its source.</summary>
        public string Source { get; set; } = "";
        /// <summary>Bluetooth address when the source knows it
        /// (advertisement / classic inquiry / resolved entries);
        /// 0 when unknown (plain watcher entries).</summary>
        public ulong Address { get; set; }
        /// <summary>The live DeviceInformation. Null for address-only
        /// entries (advertisement / inquiry sightings that have not
        /// been resolved yet) — pair/connect resolve it first.</summary>
        public DeviceInformation Info { get; set; } = null!;
    }

    /// <summary>
    /// Bluetooth via the WinRT APIs (19.8.4) — the route the classic
    /// bluetoothapis.dll never offered (see BluetoothService.cs):
    ///   • Radio on/off: Windows.Devices.Radios.Radio.SetStateAsync.
    ///   • Discovery (19.8.6): DeviceWatchers over the PAIRING-STATE
    ///     selectors (paired + unpaired, classic + LE), an LE
    ///     advertisement watcher, and the classic Win32 inquiry — the
    ///     plain GetDeviceSelector() watchers of 19.8.4 only ever
    ///     matched already-known devices, so discovery found nothing
    ///     new (see the Discovery section comment).
    ///   • Pair/Unpair: DeviceInformation.Pairing (custom ceremony:
    ///     ConfirmOnly + ConfirmPinMatch accepted in-app; ProvidePin uses
    ///     a caller-supplied PIN prompt).
    ///   • "Connect": for LE, establishing a GATT session
    ///     (GetGattServicesAsync); for classic, reading the live
    ///     ConnectionStatus / enumerating RFCOMM services. HONEST LIMIT:
    ///     no public Windows API lets an app force an A2DP/HFP audio
    ///     connection — after pairing, Windows connects audio devices
    ///     itself. The panel says exactly that.
    /// All operations are async end-to-end (never .Result/.Wait — the
    /// panel calls these from async handlers), wrapped in try/catch and
    /// logged to app.log via the shared Log helper.
    /// </summary>
    public static class BluetoothWinRtService
    {
        private static void LogBt(string message)
        {
            try
            {
                string dir = System.IO.Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "GrouvyaDesktop");
                System.IO.Directory.CreateDirectory(dir);
                System.IO.File.AppendAllText(System.IO.Path.Combine(dir, "app.log"),
                    $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] Bluetooth: {message}{Environment.NewLine}");
            }
            catch { }
        }

        // ---------------------------------------------------------------
        // Radio
        // ---------------------------------------------------------------

        public static async Task<Radio?> GetBluetoothRadioAsync()
        {
            try
            {
                var radios = await Radio.GetRadiosAsync();
                foreach (var radio in radios)
                    if (radio.Kind == RadioKind.Bluetooth) return radio;
            }
            catch (Exception ex) { LogBt($"GetBluetoothRadio failed: {ex.Message}"); }
            return null;
        }

        /// <summary>Returns a user-readable result: "ok" on success,
        /// otherwise what Windows answered (access denied etc.).</summary>
        public static async Task<string> SetBluetoothRadioAsync(bool on)
        {
            try
            {
                var access = await Radio.RequestAccessAsync();
                if (access != RadioAccessStatus.Allowed)
                {
                    LogBt($"SetBluetoothRadio(on={on}): RequestAccess -> {access}.");
                    return $"Windows did not grant radio access ({access}). Use Windows Bluetooth Settings instead.";
                }
                var radio = await GetBluetoothRadioAsync();
                if (radio == null) return "No Bluetooth radio found on this PC.";
                var result = await radio.SetStateAsync(on ? RadioState.On : RadioState.Off);
                LogBt($"SetBluetoothRadio(on={on}): SetStateAsync -> {result} (state now {radio.State}).");
                return result == RadioAccessStatus.Allowed
                    ? "ok"
                    : $"Windows refused the change ({result}). The radio may be controlled by a hardware switch, a driver or group policy — use Windows Bluetooth Settings instead.";
            }
            catch (Exception ex)
            {
                LogBt($"SetBluetoothRadio(on={on}) exception: {ex.Message}");
                return $"The radio change failed: {ex.Message}";
            }
        }

        // ---------------------------------------------------------------
        // Pair / unpair
        // ---------------------------------------------------------------

        /// <summary>Pairs an unpaired device. <paramref name="pinProvider"/>
        /// is asked (on the caller's UI thread context — the ceremony
        /// handler marshals) when the device demands a PIN; returning null
        /// cancels. Result text is user-readable.</summary>
        public static async Task<string> PairAsync(BtDevice device, Func<Task<string?>>? pinProvider)
        {
            if (device.Info == null)
                return "This listing has no device object yet — keep the device in pairing mode and tap Rescan so it can be resolved, then pair.";
            var pairing = device.Info.Pairing;
            if (pairing.IsPaired) return "Already paired.";
            if (!pairing.CanPair) return "This device reports it cannot pair from here — use Windows Bluetooth Settings.";

            TypedEventHandler<DeviceInformationCustomPairing, DevicePairingRequestedEventArgs> handler = async (s, args) =>
            {
                var deferral = args.GetDeferral();
                try
                {
                    switch (args.PairingKind)
                    {
                        case DevicePairingKinds.ConfirmOnly:
                        case DevicePairingKinds.ConfirmPinMatch:
                            args.Accept();
                            break;
                        case DevicePairingKinds.DisplayPin:
                            LogBt($"Pair {device.Name}: DisplayPin '{args.Pin}' — accepting.");
                            NotificationService.AddToast("Bluetooth Pairing PIN", device.Name, $"Enter PIN on device: {args.Pin}");
                            args.Accept();
                            break;
                        case DevicePairingKinds.ProvidePin:
                            string? pin = pinProvider != null ? await pinProvider() : null;
                            if (!string.IsNullOrEmpty(pin)) args.Accept(pin);
                            else LogBt($"Pair {device.Name}: PIN requested but none supplied — declining.");
                            break;
                        default:
                            LogBt($"Pair {device.Name}: unsupported pairing kind {args.PairingKind} — declining.");
                            break;
                    }
                }
                catch (Exception ex) { LogBt($"Pair {device.Name}: ceremony handler failed: {ex.Message}"); }
                finally { deferral.Complete(); }
            };

            var custom = pairing.Custom;
            custom.PairingRequested += handler;
            try
            {
                var result = await custom.PairAsync(
                    DevicePairingKinds.ConfirmOnly | DevicePairingKinds.ConfirmPinMatch | DevicePairingKinds.DisplayPin | DevicePairingKinds.ProvidePin,
                    DevicePairingProtectionLevel.Default);
                LogBt($"Pair {device.Name}: status {result.Status}, protection level used {result.ProtectionLevelUsed}.");
                if (result.Status is DevicePairingResultStatus.ProtectionLevelCouldNotBeMet or DevicePairingResultStatus.Failed)
                {
                    var fallback = await pairing.PairAsync();
                    LogBt($"Pair {device.Name} fallback PairAsync: status {fallback.Status}.");
                    result = fallback;
                }
                return result.Status switch
                {
                    DevicePairingResultStatus.Paired => "ok",
                    DevicePairingResultStatus.AlreadyPaired => "ok",
                    DevicePairingResultStatus.AuthenticationFailure => "Pairing failed: authentication failed. If the device needs a PIN, try again and enter it, or pair in Windows Bluetooth Settings.",
                    DevicePairingResultStatus.AuthenticationTimeout => "Pairing timed out — make sure the device is in pairing mode and try again.",
                    DevicePairingResultStatus.RejectedByHandler => "Pairing was declined. If the device shows a confirmation or PIN prompt, try again.",
                    DevicePairingResultStatus.AccessDenied => "Pairing failed: access denied by Windows.",
                    _ => $"Pairing did not complete ({result.Status}). You can also pair in Windows Bluetooth Settings.",
                };
            }
            catch (Exception ex)
            {
                LogBt($"Pair {device.Name} exception: {ex.Message}");
                return $"Pairing failed: {ex.Message}";
            }
            finally { custom.PairingRequested -= handler; }
        }

        public static async Task<string> UnpairAsync(BtDevice device)
        {
            if (device.Info == null)
                return "This listing has no device object yet — keep the device nearby and tap Rescan so it can be resolved, then unpair.";
            try
            {
                await DisconnectAsync(device);
                var result = await device.Info.Pairing.UnpairAsync();
                LogBt($"Unpair {device.Name}: status {result.Status}.");
                if (result.Status is DeviceUnpairingResultStatus.Unpaired or DeviceUnpairingResultStatus.AlreadyUnpaired)
                {
                    device.IsPaired = false;
                    device.IsConnected = false;
                    return "ok";
                }
                if (device.Address != 0 && BluetoothService.RemoveDevice(device.Address))
                {
                    device.IsPaired = false;
                    device.IsConnected = false;
                    return "ok";
                }
                return $"Unpair did not complete ({result.Status}).";
            }
            catch (Exception ex)
            {
                LogBt($"Unpair {device.Name} exception: {ex.Message}");
                return $"Unpair failed: {ex.Message}";
            }
        }

        private static readonly Dictionary<string, GattSession> _activeLeSessions = new(StringComparer.OrdinalIgnoreCase);

        public static async Task RefreshConnectionStateAsync(BtDevice device)
        {
            if (device.Info == null || !device.IsPaired) { device.IsConnected = false; return; }
            try
            {
                if (device.Kind == "LE")
                {
                    using var le = await BluetoothLEDevice.FromIdAsync(device.Id);
                    if (le != null)
                    {
                        device.IsConnected = le.ConnectionStatus == BluetoothConnectionStatus.Connected || _activeLeSessions.ContainsKey(device.Id);
                        if (device.Address == 0 && le.BluetoothAddress != 0) device.Address = le.BluetoothAddress;
                    }
                }
                else
                {
                    using var classic = await BluetoothDevice.FromIdAsync(device.Id);
                    if (classic != null)
                    {
                        device.IsConnected = classic.ConnectionStatus == BluetoothConnectionStatus.Connected;
                        if (device.Address == 0 && classic.BluetoothAddress != 0) device.Address = classic.BluetoothAddress;
                    }
                }
            }
            catch { }
        }

        public static async Task<string> DisconnectAsync(BtDevice device)
        {
            try
            {
                if (_activeLeSessions.TryGetValue(device.Id, out var sess))
                {
                    _activeLeSessions.Remove(device.Id);
                    try { sess.MaintainConnection = false; sess.Dispose(); } catch { }
                }

                if (device.Kind == "LE")
                {
                    if (device.Address != 0)
                        await System.Threading.Tasks.Task.Run(() => BluetoothService.SetDeviceServicesEnabled(device.Address, enable: false));
                    device.IsConnected = false;
                    LogBt($"Disconnect LE {device.Name}: session closed.");
                    return "ok";
                }

                ulong addr = device.Address;
                if (addr == 0 && device.Info != null)
                {
                    using var classic = await BluetoothDevice.FromIdAsync(device.Id);
                    if (classic != null) addr = classic.BluetoothAddress;
                }

                if (addr != 0)
                {
                    bool ok = await System.Threading.Tasks.Task.Run(() => BluetoothService.SetDeviceServicesEnabled(addr, enable: false));
                    LogBt($"Disconnect classic {device.Name}: SetDeviceServicesEnabled(false) -> {ok}.");
                    if (device.Info != null)
                    {
                        await System.Threading.Tasks.Task.Delay(350);
                        using var classic = await BluetoothDevice.FromIdAsync(device.Id);
                        if (classic != null)
                        {
                            device.IsConnected = classic.ConnectionStatus == BluetoothConnectionStatus.Connected;
                            if (!device.IsConnected) return "ok";
                        }
                    }
                    if (ok) { device.IsConnected = false; return "ok"; }
                }
                return $"Windows kept '{device.Name}' connected. Use Bluetooth Settings to disconnect system audio devices if needed.";
            }
            catch (Exception ex)
            {
                LogBt($"Disconnect {device.Name} exception: {ex.Message}");
                return $"Disconnect failed: {ex.Message}";
            }
        }

        // ---------------------------------------------------------------
        // Connect (best effort, honest)
        // ---------------------------------------------------------------

        /// <summary>Attempts the connection an app is actually allowed to
        /// make: LE → open a GATT session; classic → enable Bluetooth
        /// services (A2DP/HFP/HID) or open an RFCOMM channel.</summary>
        public static async Task<string> ConnectAsync(BtDevice device)
        {
            if (device.Info == null)
                return "This listing has no device object yet — keep the device nearby and tap Rescan so it can be resolved, then connect.";
            try
            {
                if (device.Kind == "LE")
                {
                    var le = await BluetoothLEDevice.FromIdAsync(device.Id);
                    if (le == null) return "The device did not answer. Make sure it is on and nearby.";
                    using (le)
                    {
                        try
                        {
                            var gattSession = await GattSession.FromDeviceIdAsync(le.BluetoothDeviceId);
                            if (gattSession != null)
                            {
                                gattSession.MaintainConnection = true;
                                if (_activeLeSessions.TryGetValue(device.Id, out var prev)) { try { prev.Dispose(); } catch { } }
                                _activeLeSessions[device.Id] = gattSession;
                            }
                        }
                        catch { }
                        var gatt = await le.GetGattServicesAsync(BluetoothCacheMode.Uncached);
                        LogBt($"Connect LE {device.Name}: GATT status {gatt.Status}, services {gatt.Services?.Count ?? 0}.");
                        if (gatt.Status == GattCommunicationStatus.Success)
                        {
                            device.IsConnected = true;
                            return "ok";
                        }
                        return "The device did not open a session. Make sure it is on and nearby.";
                    }
                }
                else
                {
                    var classic = await BluetoothDevice.FromIdAsync(device.Id);
                    if (classic == null) return "The device did not answer. Make sure it is on and nearby.";
                    using (classic)
                    {
                        if (device.Address == 0 && classic.BluetoothAddress != 0) device.Address = classic.BluetoothAddress;
                        var status = classic.ConnectionStatus;
                        LogBt($"Connect classic {device.Name}: status {status}.");
                        if (status == BluetoothConnectionStatus.Connected)
                        {
                            device.IsConnected = true;
                            return "ok";
                        }

                        if (device.Address != 0)
                        {
                            bool svcOk = await System.Threading.Tasks.Task.Run(() => BluetoothService.SetDeviceServicesEnabled(device.Address, enable: true));
                            LogBt($"Connect classic {device.Name}: SetDeviceServicesEnabled(true) -> {svcOk}.");
                            if (svcOk)
                            {
                                await System.Threading.Tasks.Task.Delay(600);
                                using var recheck = await BluetoothDevice.FromIdAsync(device.Id);
                                if (recheck != null && recheck.ConnectionStatus == BluetoothConnectionStatus.Connected)
                                {
                                    device.IsConnected = true;
                                    return "ok";
                                }
                            }
                        }
                        // 19.8.6: make a REAL connection attempt, not just
                        // an enumeration. Enumerate the RFCOMM services,
                        // resolve the first one to a service object via
                        // its device selector + FromIdAsync, and open a
                        // StreamSocket channel to it — the device
                        // accepting the channel is the strongest
                        // "connect" a classic device exposes to apps.
                        var services = await classic.GetRfcommServicesAsync(BluetoothCacheMode.Uncached);
                        LogBt($"Connect classic {device.Name}: RFCOMM services error {services.Error}, count {services.Services?.Count ?? 0}; status now {classic.ConnectionStatus}.");
                        if (classic.ConnectionStatus == BluetoothConnectionStatus.Connected) return "ok";
                        if (services.Services != null && services.Services.Count > 0)
                        {
                            var first = services.Services[0];
                            RfcommDeviceService? target = first;
                            try
                            {
                                string selector = RfcommDeviceService.GetDeviceSelector(first.ServiceId);
                                var infos = await DeviceInformation.FindAllAsync(selector);
                                LogBt($"Connect classic {device.Name}: service selector matched {infos?.Count ?? 0} device(s).");
                                if (infos != null && infos.Count > 0)
                                {
                                    var resolved = await RfcommDeviceService.FromIdAsync(infos[0].Id);
                                    if (resolved != null) target = resolved;
                                }
                            }
                            catch (Exception ex) { LogBt($"Connect classic {device.Name}: FromIdAsync resolution failed ({ex.Message}) — using the enumerated service directly."); }
                            try
                            {
                                using var socket = new StreamSocket();
                                await socket.ConnectAsync(target.ConnectionHostName, target.ConnectionServiceName.ToString());
                                LogBt($"Connect classic {device.Name}: RFCOMM channel to service {target.ConnectionServiceName} OPENED (host {target.ConnectionHostName}) — the device accepted a data connection; status now {classic.ConnectionStatus}.");
                                if (classic.ConnectionStatus == BluetoothConnectionStatus.Connected) return "ok";
                                return "The device answered and accepted a data connection, but Windows does not show it as connected. Windows connects audio devices (headphones, speakers) itself when they are switched on — apps cannot force that connection.";
                            }
                            catch (Exception ex)
                            {
                                LogBt($"Connect classic {device.Name}: RFCOMM channel open failed: {ex.Message} (HRESULT 0x{ex.HResult:X8}).");
                            }
                        }
                        return "The device is paired but not connected. Windows connects audio devices (headphones, speakers) itself when they are switched on — apps cannot force that connection.";
                    }
                }
            }
            catch (Exception ex)
            {
                LogBt($"Connect {device.Name} exception: {ex.Message}");
                return $"Connect failed: {ex.Message}";
            }
        }

        // ---------------------------------------------------------------
        // Address resolution (advertisement / classic-inquiry sightings)
        //
        // Those two sources know only a Bluetooth ADDRESS (+ name).
        // Pairing needs the DeviceInformation, which Windows hands out
        // for an address via FromBluetoothAddressAsync. The panel calls
        // these when an address-only sighting appears (and again from
        // its Pair button if the first attempt found nothing).
        // ---------------------------------------------------------------

        /// <summary>Lets the panel record sightings from the
        /// non-watcher sources (LE advertisement, classic inquiry) in
        /// the same app.log, so every list entry can be traced to the
        /// source that found it.</summary>
        public static void LogDiscovery(string message) => LogBt(message);

        public static async Task<BtDevice?> ResolveClassicAsync(ulong address, string fallbackName, string source)
        {
            try
            {
                var dev = await BluetoothDevice.FromBluetoothAddressAsync(address);
                if (dev == null)
                {
                    LogBt($"Resolve classic {fallbackName} ({BluetoothService.FormatAddress(address)}): FromBluetoothAddressAsync returned no device.");
                    return null;
                }
                using (dev)
                {
                    var info = dev.DeviceInformation;
                    if (info == null)
                    {
                        LogBt($"Resolve classic {fallbackName} ({BluetoothService.FormatAddress(address)}): device has no DeviceInformation.");
                        return null;
                    }
                    LogBt($"Resolve classic {info.Name ?? fallbackName}: DeviceInformation {info.Id} (paired={info.Pairing?.IsPaired ?? false}).");
                    return new BtDevice
                    {
                        Id = info.Id,
                        Name = string.IsNullOrWhiteSpace(info.Name) ? fallbackName : info.Name,
                        IsPaired = info.Pairing?.IsPaired ?? false,
                        Kind = "Classic",
                        Source = source,
                        Address = address,
                        Info = info
                    };
                }
            }
            catch (Exception ex)
            {
                LogBt($"Resolve classic {fallbackName} ({BluetoothService.FormatAddress(address)}) exception: {ex.Message}");
                return null;
            }
        }

        public static async Task<BtDevice?> ResolveLeAsync(ulong address, string fallbackName, string source)
        {
            try
            {
                var dev = await BluetoothLEDevice.FromBluetoothAddressAsync(address);
                if (dev == null)
                {
                    LogBt($"Resolve LE {fallbackName} ({BluetoothService.FormatAddress(address)}): FromBluetoothAddressAsync returned no device.");
                    return null;
                }
                using (dev)
                {
                    var info = dev.DeviceInformation;
                    if (info == null)
                    {
                        LogBt($"Resolve LE {fallbackName} ({BluetoothService.FormatAddress(address)}): device has no DeviceInformation.");
                        return null;
                    }
                    LogBt($"Resolve LE {info.Name ?? fallbackName}: DeviceInformation {info.Id} (paired={info.Pairing?.IsPaired ?? false}).");
                    return new BtDevice
                    {
                        Id = info.Id,
                        Name = string.IsNullOrWhiteSpace(info.Name) ? fallbackName : info.Name,
                        IsPaired = info.Pairing?.IsPaired ?? false,
                        Kind = "LE",
                        Source = source,
                        Address = address,
                        Info = info
                    };
                }
            }
            catch (Exception ex)
            {
                LogBt($"Resolve LE {fallbackName} ({BluetoothService.FormatAddress(address)}) exception: {ex.Message}");
                return null;
            }
        }

        // ---------------------------------------------------------------
        // Discovery (watchers) — 19.8.6 rewrite
        //
        // WHY THE 19.8.4 SCAN FOUND NOTHING on Nia's machine (only the
        // radio toggle worked): the old session watched
        // BluetoothDevice.GetDeviceSelector() and
        // BluetoothLEDevice.GetDeviceSelector(). Those selectors match
        // devices Windows already knows (paired / in the local device
        // store) — an unpaired phone sitting in pairing mode is in
        // NEITHER list, so a "scan" built on them can only ever show
        // known devices, and on a machine whose known devices were not
        // enumerated it showed nothing at all. Real discovery:
        //   • "Paired list"  — DeviceWatchers over
        //     GetDeviceSelectorFromPairingState(true), classic + LE.
        //   • "Discovery"    — DeviceWatchers over
        //     GetDeviceSelectorFromPairingState(false), classic + LE:
        //     devices Windows can see but has not paired; their
        //     DeviceInformation is what PairAsync pairs.
        //   • "LE advertisement" — BluetoothLEAdvertisementWatcher
        //     (address + name only; the panel resolves each new
        //     address to a DeviceInformation — see ResolveLeAsync).
        //   • "Classic inquiry" — not a watcher: the panel also runs
        //     the classic bluetoothapis inquiry
        //     (BluetoothService.ScanNearby, plain Win32, no WinRT
        //     permission surface) and merges its results the same way.
        // Permission gating is logged, never silent: every watcher's
        // EnumerationCompleted / Stopped is logged with its Status,
        // Start() failures log their HRESULT, and a watcher abort or
        // an 0x80070005 raises AccessIssue so the panel can say that
        // Windows may be blocking app access to Bluetooth.
        // ---------------------------------------------------------------

        /// <summary>Owns the discovery sources for one panel session:
        /// four DeviceWatchers (classic/LE × paired/unpaired) plus the
        /// LE advertisement watcher. Events fire on watcher threads —
        /// subscribers must marshal to the UI thread themselves.</summary>
        public sealed class WatcherSession : IDisposable
        {
            private const int E_ACCESSDENIED = unchecked((int)0x80070005);

            private readonly List<DeviceWatcher> _watchers = new();
            private BluetoothLEAdvertisementWatcher? _advWatcher;
            private bool _disposed;

            /// <summary>How many DeviceWatchers the session runs (the
            /// advertisement watcher has no enumeration-complete concept
            /// and is not counted).</summary>
            public int WatcherCount => _watchers.Count;

            public event Action<BtDevice>? DeviceSeen;
            public event Action<string>? DeviceGone;
            public event Action? EnumerationDone;
            public event Action<ulong, string>? AdvertisementSeen;
            public event Action<string>? AccessIssue;

            public void Start()
            {
                AddWatcher(BluetoothDevice.GetDeviceSelectorFromPairingState(true), "Classic", "Paired list");
                AddWatcher(BluetoothDevice.GetDeviceSelectorFromPairingState(false), "Classic", "Discovery");
                AddWatcher(BluetoothLEDevice.GetDeviceSelectorFromPairingState(true), "LE", "Paired list");
                AddWatcher(BluetoothLEDevice.GetDeviceSelectorFromPairingState(false), "LE", "Discovery");
                StartAdvWatcher();
            }

            public void Restart()
            {
                Stop();
                if (!_disposed) Start();
            }

            private void AddWatcher(string selector, string kind, string source)
            {
                try
                {
                    var watcher = DeviceInformation.CreateWatcher(selector);
                    int seenCount = 0;
                    watcher.Added += (s, info) =>
                    {
                        if (_disposed) return;
                        try
                        {
                            if (string.IsNullOrWhiteSpace(info.Name)) return; // unnamed LE noise
                            seenCount++;
                            DeviceSeen?.Invoke(new BtDevice
                            {
                                Id = info.Id,
                                Name = info.Name,
                                IsPaired = (info.Pairing?.IsPaired ?? false) || source == "Paired list",
                                Kind = kind,
                                Source = source,
                                Info = info
                            });
                        }
                        catch (Exception ex) { LogBt($"Watcher Added ({kind}/{source}) failed: {ex.Message}"); }
                    };
                    watcher.Updated += (s, update) =>
                    {
                        if (_disposed) return;
                        _ = RefreshOneAsync(update.Id, kind, source);
                    };
                    watcher.Removed += (s, update) => { if (!_disposed) DeviceGone?.Invoke(update.Id); };
                    watcher.EnumerationCompleted += (s, e) =>
                    {
                        LogBt($"Watcher {kind}/{source}: enumeration completed, Status={s.Status}, {seenCount} device(s) seen.");
                        if (!_disposed) EnumerationDone?.Invoke();
                    };
                    watcher.Stopped += (s, e) =>
                    {
                        LogBt($"Watcher {kind}/{source}: stopped, Status={s.Status}.");
                        if (!_disposed && s.Status == DeviceWatcherStatus.Aborted)
                            AccessIssue?.Invoke($"The {kind} device watcher stopped abnormally (Status=Aborted).");
                    };
                    _watchers.Add(watcher);
                    watcher.Start();
                    LogBt($"Watcher {kind}/{source}: started.");
                }
                catch (Exception ex)
                {
                    LogBt($"Watcher start ({kind}/{source}) failed: {ex.Message} (HRESULT 0x{ex.HResult:X8}).");
                    if (ex.HResult == E_ACCESSDENIED)
                        AccessIssue?.Invoke($"Windows denied the {kind} device watcher (access denied, 0x80070005).");
                }
            }

            private void StartAdvWatcher()
            {
                try
                {
                    var adv = new BluetoothLEAdvertisementWatcher { ScanningMode = BluetoothLEScanningMode.Active };
                    adv.Received += (s, args) =>
                    {
                        if (_disposed) return;
                        try
                        {
                            string name = args.Advertisement?.LocalName ?? "";
                            if (string.IsNullOrWhiteSpace(name)) return; // unnamed advertisers are mostly noise
                            AdvertisementSeen?.Invoke(args.BluetoothAddress, name);
                        }
                        catch (Exception ex) { LogBt($"AdvWatcher Received failed: {ex.Message}"); }
                    };
                    adv.Stopped += (s, args) =>
                    {
                        LogBt($"LE advertisement watcher stopped: error {args?.Error}.");
                        if (!_disposed && args?.Error is BluetoothError.DisabledByPolicy or BluetoothError.DisabledByUser)
                            AccessIssue?.Invoke($"The LE advertisement watcher was stopped ({args.Error}).");
                    };
                    _advWatcher = adv;
                    adv.Start();
                    LogBt("LE advertisement watcher started (active scanning).");
                }
                catch (Exception ex)
                {
                    LogBt($"AdvWatcher start failed: {ex.Message} (HRESULT 0x{ex.HResult:X8}).");
                    if (ex.HResult == E_ACCESSDENIED)
                        AccessIssue?.Invoke("Windows denied the LE advertisement watcher (access denied, 0x80070005).");
                }
            }

            private async Task RefreshOneAsync(string id, string kind, string source)
            {
                try
                {
                    var info = await DeviceInformation.CreateFromIdAsync(id);
                    if (_disposed || info == null) return;
                    DeviceSeen?.Invoke(new BtDevice
                    {
                        Id = info.Id,
                        Name = info.Name ?? "",
                        IsPaired = info.Pairing?.IsPaired ?? false,
                        Kind = kind,
                        Source = source,
                        Info = info
                    });
                }
                catch { }
            }

            public void Stop()
            {
                foreach (var watcher in _watchers)
                {
                    try { if (watcher.Status is DeviceWatcherStatus.Started or DeviceWatcherStatus.EnumerationCompleted) watcher.Stop(); }
                    catch { }
                }
                _watchers.Clear();
                try { _advWatcher?.Stop(); } catch { }
                _advWatcher = null;
            }

            public void Dispose()
            {
                _disposed = true;
                Stop();
            }
        }
    }
}
