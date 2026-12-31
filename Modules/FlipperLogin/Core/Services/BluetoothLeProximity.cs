using Windows.Devices.Bluetooth.Advertisement;

namespace FlipperLogin.Core.Services;

/// <summary>
/// Optional Bluetooth LE proximity monitor for Flipper Zero.
/// Watches BLE advertisements for a nearby Flipper Zero ("Flipper ...") so walking away
/// can trigger lock-on-away even without a USB cable connected.
/// </summary>
public sealed class BluetoothLeProximity : IDisposable
{
    private readonly object _gate = new();
    private BluetoothLEAdvertisementWatcher? _watcher;
    private long? _lastSeenTicks;
    private long _lastStartAttempt;
    private bool _wanted;
    private string _lastDeviceName = string.Empty;
    private ulong _lastAddress;
    private short _lastRssi;

    public short RssiThreshold { get; set; } = -78;
    public ulong TargetBluetoothAddress { get; set; }
    public TimeSpan PresenceTimeout { get; set; } = TimeSpan.FromSeconds(10);

    public bool IsRunning
    {
        get { lock (_gate) return _watcher is not null; }
    }

    public bool IsFlipperNearby
    {
        get
        {
            lock (_gate)
            {
                if (_watcher is null || _lastSeenTicks is not long seen)
                    return false;
                return Environment.TickCount64 - seen <= PresenceTimeout.TotalMilliseconds && _lastRssi >= RssiThreshold;
            }
        }
    }

    public string LastDeviceName
    {
        get { lock (_gate) return _lastDeviceName; }
    }

    public ulong LastAddress
    {
        get { lock (_gate) return _lastAddress; }
    }

    public short LastRssi
    {
        get { lock (_gate) return _lastRssi; }
    }

    public void Start()
    {
        lock (_gate)
        {
            _wanted = true;
            if (_watcher is not null)
                return;
            _lastStartAttempt = Environment.TickCount64;

            try
            {
                var watcher = new BluetoothLEAdvertisementWatcher
                {
                    ScanningMode = BluetoothLEScanningMode.Passive
                };
                watcher.Received += OnAdvertisementReceived;
                watcher.Start();
                _watcher = watcher;
            }
            catch
            {
                _watcher = null;
            }
        }
    }

    /// <summary>Restarts scanning after Windows aborted it, for example while the Bluetooth radio was off.</summary>
    public void EnsureRunning()
    {
        lock (_gate)
        {
            if (!_wanted || Environment.TickCount64 - _lastStartAttempt < 10_000)
                return;
            if (_watcher is not null)
            {
                bool dead;
                try { dead = _watcher.Status is BluetoothLEAdvertisementWatcherStatus.Aborted or BluetoothLEAdvertisementWatcherStatus.Stopped; }
                catch { dead = true; }
                if (!dead) return;
                StopWatcher();
            }
            Start();
        }
    }

    public void Stop()
    {
        lock (_gate)
        {
            _wanted = false;
            _lastAddress = 0;
            _lastDeviceName = string.Empty;
            StopWatcher();
        }
    }

    private void StopWatcher()
    {
        lock (_gate)
        {
            if (_watcher is null)
                return;
            try
            {
                _watcher.Received -= OnAdvertisementReceived;
                _watcher.Stop();
            }
            catch
            {
                // Ignore shutdown errors
            }
            _watcher = null;
            _lastSeenTicks = null;
        }
    }

    private void OnAdvertisementReceived(BluetoothLEAdvertisementWatcher sender, BluetoothLEAdvertisementReceivedEventArgs args)
    {
        if (TargetBluetoothAddress != 0 && args.BluetoothAddress != TargetBluetoothAddress)
            return;

        string name = args.Advertisement?.LocalName ?? string.Empty;
        if (TargetBluetoothAddress == 0 &&
            (string.IsNullOrWhiteSpace(name) || !name.StartsWith("Flipper", StringComparison.OrdinalIgnoreCase)))
            return;

        if (args.RawSignalStrengthInDBm < RssiThreshold)
            return;

        lock (_gate)
        {
            if (_watcher is null) return;
            _lastSeenTicks = Environment.TickCount64;
            if (!string.IsNullOrWhiteSpace(name))
                _lastDeviceName = name;
            _lastAddress = args.BluetoothAddress;
            _lastRssi = args.RawSignalStrengthInDBm;
        }
    }

    public void Dispose() => Stop();
}
