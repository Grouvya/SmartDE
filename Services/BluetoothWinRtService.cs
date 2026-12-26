using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using Windows.Devices.Enumeration;
using Windows.Foundation;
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
        /// <summary>"Classic" or "LE".</summary>
        public string Kind { get; set; } = "Classic";
        public DeviceInformation Info { get; set; } = null!;
    }

    /// <summary>
    /// Bluetooth via the WinRT APIs (19.8.4) — the route the classic
    /// bluetoothapis.dll never offered (see BluetoothService.cs):
    ///   • Radio on/off: Windows.Devices.Radios.Radio.SetStateAsync.
    ///   • Discovery: DeviceWatchers over the classic AND LE selectors,
    ///     live while the panel is open.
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
                    DevicePairingKinds.ConfirmOnly | DevicePairingKinds.ConfirmPinMatch | DevicePairingKinds.ProvidePin,
                    DevicePairingProtectionLevel.EncryptionAndAuthentication);
                LogBt($"Pair {device.Name}: status {result.Status}.");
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
            try
            {
                var result = await device.Info.Pairing.UnpairAsync();
                LogBt($"Unpair {device.Name}: status {result.Status}.");
                return result.Status is DeviceUnpairingResultStatus.Unpaired or DeviceUnpairingResultStatus.AlreadyUnpaired
                    ? "ok"
                    : $"Unpair did not complete ({result.Status}).";
            }
            catch (Exception ex)
            {
                LogBt($"Unpair {device.Name} exception: {ex.Message}");
                return $"Unpair failed: {ex.Message}";
            }
        }

        // ---------------------------------------------------------------
        // Connect (best effort, honest)
        // ---------------------------------------------------------------

        /// <summary>Attempts the connection an app is actually allowed to
        /// make: LE → open a GATT session; classic → read live connection
        /// status and enumerate RFCOMM services (which nudges the stack).
        /// Returns user-readable status.</summary>
        public static async Task<string> ConnectAsync(BtDevice device)
        {
            try
            {
                if (device.Kind == "LE")
                {
                    var le = await BluetoothLEDevice.FromIdAsync(device.Id);
                    if (le == null) return "The device did not answer. Make sure it is on and nearby.";
                    using (le)
                    {
                        var gatt = await le.GetGattServicesAsync(BluetoothCacheMode.Uncached);
                        LogBt($"Connect LE {device.Name}: GATT status {gatt.Status}, services {gatt.Services?.Count ?? 0}.");
                        return gatt.Status == GattCommunicationStatus.Success
                            ? "ok"
                            : "The device did not open a session. Make sure it is on and nearby.";
                    }
                }
                else
                {
                    var classic = await BluetoothDevice.FromIdAsync(device.Id);
                    if (classic == null) return "The device did not answer. Make sure it is on and nearby.";
                    using (classic)
                    {
                        var status = classic.ConnectionStatus;
                        LogBt($"Connect classic {device.Name}: status {status}.");
                        if (status == BluetoothConnectionStatus.Connected) return "ok";
                        // Enumerating RFCOMM services makes the stack talk
                        // to the device; many devices connect on contact.
                        var services = await classic.GetRfcommServicesAsync(BluetoothCacheMode.Uncached);
                        LogBt($"Connect classic {device.Name}: RFCOMM services error {services.Error}, count {services.Services?.Count ?? 0}; status now {classic.ConnectionStatus}.");
                        if (classic.ConnectionStatus == BluetoothConnectionStatus.Connected) return "ok";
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
        // Discovery (watchers)
        // ---------------------------------------------------------------

        /// <summary>Owns the classic + LE DeviceWatchers for one panel
        /// session. Events fire on watcher threads — subscribers must
        /// marshal to the UI thread themselves.</summary>
        public sealed class WatcherSession : IDisposable
        {
            private readonly List<DeviceWatcher> _watchers = new();
            private bool _disposed;

            public event Action<BtDevice>? DeviceSeen;
            public event Action<string>? DeviceGone;
            public event Action? EnumerationDone;

            public void Start()
            {
                AddWatcher(BluetoothDevice.GetDeviceSelector(), "Classic");
                AddWatcher(BluetoothLEDevice.GetDeviceSelector(), "LE");
            }

            private void AddWatcher(string selector, string kind)
            {
                try
                {
                    var watcher = DeviceInformation.CreateWatcher(selector);
                    watcher.Added += (s, info) =>
                    {
                        if (_disposed) return;
                        try
                        {
                            if (string.IsNullOrWhiteSpace(info.Name)) return; // unnamed LE noise
                            DeviceSeen?.Invoke(new BtDevice
                            {
                                Id = info.Id,
                                Name = info.Name,
                                IsPaired = info.Pairing?.IsPaired ?? false,
                                Kind = kind,
                                Info = info
                            });
                        }
                        catch (Exception ex) { LogBt($"Watcher Added ({kind}) failed: {ex.Message}"); }
                    };
                    watcher.Updated += (s, update) =>
                    {
                        if (_disposed) return;
                        try
                        {
                            // Re-read through a fresh FindAll for this id is
                            // overkill; pairing state changes arrive via
                            // Updated — re-fetch the DeviceInformation.
                            _ = RefreshOneAsync(update.Id, kind);
                        }
                        catch { }
                    };
                    watcher.Removed += (s, update) => { if (!_disposed) DeviceGone?.Invoke(update.Id); };
                    watcher.EnumerationCompleted += (s, e) => { if (!_disposed) EnumerationDone?.Invoke(); };
                    _watchers.Add(watcher);
                    watcher.Start();
                }
                catch (Exception ex) { LogBt($"Watcher start ({kind}) failed: {ex.Message}"); }
            }

            private async Task RefreshOneAsync(string id, string kind)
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
            }

            public void Dispose()
            {
                _disposed = true;
                Stop();
            }
        }
    }
}
