using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Media;

namespace GrouvyaDesktop.Services
{
    public class AudioSessionItem
    {
        public uint ProcessId { get; set; }
        public string DisplayName { get; set; } = "";
        public int VolumePercent { get; set; }
        public bool IsMuted { get; set; }
        public ImageSource? Icon { get; set; }
    }

    public class AudioDeviceInfo
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        public bool IsDefault { get; set; }
    }

    public static class AudioService
    {
        [DllImport("ole32.dll")]
        private static extern int PropVariantClear(ref PROPVARIANT pvar);

        [ComImport]
        [Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
        private class MMDeviceEnumerator { }

        private enum EDataFlow { eRender, eCapture, eAll }
        private enum ERole { eConsole, eMultimedia, eCommunications }

        [Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDeviceEnumerator
        {
            [PreserveSig] int EnumAudioEndpoints(EDataFlow dataFlow, int dwStateMask, out IntPtr ppDevices);
            [PreserveSig] int GetDefaultAudioEndpoint(EDataFlow dataFlow, ERole role, out IMMDevice ppEndpoint);
        }

        [Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDevice
        {
            [PreserveSig] int Activate(ref Guid iid, int dwClsCtx, IntPtr pActivationParams, [MarshalAs(UnmanagedType.IUnknown)] out object ppInterface);
            [PreserveSig] int OpenPropertyStore(int stgmAccess, out IPropertyStore ppProperties);
            [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string ppstrId);
            [PreserveSig] int GetState(out int pdwState);
        }

        [Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDeviceCollection
        {
            [PreserveSig] int GetCount(out uint pcDevices);
            [PreserveSig] int Item(uint nDevice, out IMMDevice ppDevice);
        }

        [Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IPropertyStore
        {
            [PreserveSig] int GetCount(out uint cProps);
            [PreserveSig] int GetAt(uint iProp, out PROPERTYKEY pkey);
            [PreserveSig] int GetValue(ref PROPERTYKEY key, out PROPVARIANT pv);
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PROPERTYKEY
        {
            public Guid fmtid;
            public uint pid;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PROPVARIANT
        {
            public ushort vt;
            public ushort wReserved1;
            public ushort wReserved2;
            public ushort wReserved3;
            public IntPtr p;
            public IntPtr p2;
        }

        [ComImport, Guid("870AF99C-171D-4F9E-AF0D-E63DF40C2BC9")]
        private class PolicyConfigClient { }

        [Guid("F8679F50-850A-41CF-9C72-430F290290C8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IPolicyConfig
        {
            [PreserveSig] int GetMixFormat([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, IntPtr ppFormat);
            [PreserveSig] int GetDeviceFormat([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, int bDefault, IntPtr ppFormat);
            [PreserveSig] int ResetDeviceFormat([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName);
            [PreserveSig] int SetDeviceFormat([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, IntPtr pEndpointFormat, IntPtr mixFormat);
            [PreserveSig] int GetProcessingPeriod([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, int bDefault, IntPtr pmftDefaultPeriod, IntPtr pmftMinimumPeriod);
            [PreserveSig] int SetProcessingPeriod([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, IntPtr pmftPeriod);
            [PreserveSig] int GetShareMode([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, IntPtr pMode);
            [PreserveSig] int SetShareMode([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, IntPtr mode);
            [PreserveSig] int GetPropertyValue([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, int bFxStore, IntPtr key, IntPtr pv);
            [PreserveSig] int SetPropertyValue([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, int bFxStore, IntPtr key, IntPtr pv);
            [PreserveSig] int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string wszDeviceId, ERole eRole);
            [PreserveSig] int SetEndpointVisibility([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, int bVisible);
        }

        [Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioEndpointVolume
        {
            [PreserveSig] int RegisterControlChangeNotify(IntPtr pNotify);
            [PreserveSig] int UnregisterControlChangeNotify(IntPtr pNotify);
            [PreserveSig] int GetChannelCount(out uint pnChannelCount);
            [PreserveSig] int SetMasterVolumeLevel(float fLevelDB, ref Guid pguidEventContext);
            [PreserveSig] int SetMasterVolumeLevelScalar(float fLevel, ref Guid pguidEventContext);
            [PreserveSig] int GetMasterVolumeLevel(out float pfLevelDB);
            [PreserveSig] int GetMasterVolumeLevelScalar(out float pfLevel);
            [PreserveSig] int SetChannelVolumeLevel(uint nChannel, float fLevelDB, ref Guid pguidEventContext);
            [PreserveSig] int SetChannelVolumeLevelScalar(uint nChannel, float fLevel, ref Guid pguidEventContext);
            [PreserveSig] int GetChannelVolumeLevel(uint nChannel, out float pfLevelDB);
            [PreserveSig] int GetChannelVolumeLevelScalar(uint nChannel, out float pfLevel);
            [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool bMute, ref Guid pguidEventContext);
            [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool pbMute);
        }

        [Guid("77AA99A0-1BD6-484F-8B70-469FD08D6976"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioSessionManager2
        {
            [PreserveSig] int GetAudioSessionControl(IntPtr AudioSessionGuid, uint StreamFlags, out IntPtr SessionControl);
            [PreserveSig] int GetSimpleAudioVolume(IntPtr AudioSessionGuid, uint StreamFlags, out IntPtr AudioVolume);
            [PreserveSig] int GetSessionEnumerator(out IAudioSessionEnumerator SessionEnum);
        }

        [Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioSessionEnumerator
        {
            [PreserveSig] int GetCount(out int SessionCount);
            [PreserveSig] int GetSession(int SessionCount, out IAudioSessionControl Session);
        }

        [Guid("F4B1A599-7266-4319-A8CA-E70ACB11E8CD"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioSessionControl
        {
            [PreserveSig] int GetState(out int pRetVal);
            [PreserveSig] int GetDisplayName([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);
            [PreserveSig] int SetDisplayName([MarshalAs(UnmanagedType.LPWStr)] string Value, ref Guid EventContext);
            [PreserveSig] int GetIconPath([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);
            [PreserveSig] int SetIconPath([MarshalAs(UnmanagedType.LPWStr)] string Value, ref Guid EventContext);
            [PreserveSig] int GetGroupingParam(out Guid pRetVal);
            [PreserveSig] int SetGroupingParam(ref Guid Override, ref Guid EventContext);
            [PreserveSig] int RegisterAudioSessionNotification(IntPtr NewNotifications);
            [PreserveSig] int UnregisterAudioSessionNotification(IntPtr NewNotifications);
        }

        [Guid("bfb7ff88-7239-4fc9-8fa2-07c950be9c6d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioSessionControl2
        {
            [PreserveSig] int GetState(out int pRetVal);
            [PreserveSig] int GetDisplayName([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);
            [PreserveSig] int SetDisplayName([MarshalAs(UnmanagedType.LPWStr)] string Value, ref Guid EventContext);
            [PreserveSig] int GetIconPath([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);
            [PreserveSig] int SetIconPath([MarshalAs(UnmanagedType.LPWStr)] string Value, ref Guid EventContext);
            [PreserveSig] int GetGroupingParam(out Guid pRetVal);
            [PreserveSig] int SetGroupingParam(ref Guid Override, ref Guid EventContext);
            [PreserveSig] int RegisterAudioSessionNotification(IntPtr NewNotifications);
            [PreserveSig] int UnregisterAudioSessionNotification(IntPtr NewNotifications);
            [PreserveSig] int GetSessionIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);
            [PreserveSig] int GetSessionInstanceIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);
            [PreserveSig] int GetProcessId(out uint pRetVal);
            [PreserveSig] int IsSystemSoundsSession();
            [PreserveSig] int SetDuckingPreference([MarshalAs(UnmanagedType.Bool)] bool optOut);
        }

        [Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface ISimpleAudioVolume
        {
            [PreserveSig] int SetMasterVolume(float fLevel, ref Guid EventContext);
            [PreserveSig] int GetMasterVolume(out float pfLevel);
            [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool bMute, ref Guid EventContext);
            [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool pbMute);
        }

        private static void SafeRelease(object? comObj)
        {
            if (comObj != null)
            {
                try { Marshal.ReleaseComObject(comObj); } catch { }
            }
        }

        private static IAudioEndpointVolume? GetVolumeObject()
        {
            IMMDeviceEnumerator? enumerator = null;
            IMMDevice? device = null;
            try
            {
                enumerator = (IMMDeviceEnumerator)new MMDeviceEnumerator();
                if (enumerator.GetDefaultAudioEndpoint(EDataFlow.eRender, ERole.eMultimedia, out device) != 0 || device == null)
                    return null;
                var iid = typeof(IAudioEndpointVolume).GUID;
                if (device.Activate(ref iid, 23, IntPtr.Zero, out var obj) != 0)
                    return null;
                return obj as IAudioEndpointVolume;
            }
            catch { return null; }
            finally
            {
                SafeRelease(device);
                SafeRelease(enumerator);
            }
        }

        private static IAudioSessionManager2? GetSessionManager()
        {
            IMMDeviceEnumerator? enumerator = null;
            IMMDevice? device = null;
            try
            {
                enumerator = (IMMDeviceEnumerator)new MMDeviceEnumerator();
                if (enumerator.GetDefaultAudioEndpoint(EDataFlow.eRender, ERole.eMultimedia, out device) != 0 || device == null)
                    return null;
                var iid = typeof(IAudioSessionManager2).GUID;
                if (device.Activate(ref iid, 23, IntPtr.Zero, out var obj) != 0)
                    return null;
                return obj as IAudioSessionManager2;
            }
            catch { return null; }
            finally
            {
                SafeRelease(device);
                SafeRelease(enumerator);
            }
        }

        private static int _lastVolumePercent = 50;
        private static bool _lastMuted;
        private static bool _haveVolume;

        public static bool HasMasterVolume => _haveVolume;

        public static (int Percent, bool IsMuted) GetMasterVolume()
        {
            IAudioEndpointVolume? vol = null;
            try
            {
                vol = GetVolumeObject();
                if (vol == null) return _haveVolume ? (_lastVolumePercent, _lastMuted) : (50, false);
                if (vol.GetMasterVolumeLevelScalar(out float level) != 0) return _haveVolume ? (_lastVolumePercent, _lastMuted) : (50, false);
                if (vol.GetMute(out bool muted) != 0) muted = _lastMuted;
                _lastVolumePercent = (int)Math.Round(level * 100);
                _lastMuted = muted;
                _haveVolume = true;
                return (_lastVolumePercent, _lastMuted);
            }
            catch { return _haveVolume ? (_lastVolumePercent, _lastMuted) : (50, false); }
            finally { SafeRelease(vol); }
        }

        public static void SetMasterVolume(int percent)
        {
            IAudioEndpointVolume? vol = null;
            try
            {
                vol = GetVolumeObject();
                if (vol == null) return;
                var ctx = Guid.Empty;
                vol.SetMasterVolumeLevelScalar(Math.Clamp(percent, 0, 100) / 100f, ref ctx);
            }
            catch { }
            finally { SafeRelease(vol); }
        }

        public static void SetMute(bool mute)
        {
            IAudioEndpointVolume? vol = null;
            try
            {
                vol = GetVolumeObject();
                if (vol == null) return;
                var ctx = Guid.Empty;
                vol.SetMute(mute, ref ctx);
            }
            catch { }
            finally { SafeRelease(vol); }
        }

        private static IAudioEndpointVolume? GetMicVolumeObject()
        {
            IMMDeviceEnumerator? enumerator = null;
            IMMDevice? dev = null;
            try
            {
                enumerator = (IMMDeviceEnumerator)new MMDeviceEnumerator();
                if (enumerator.GetDefaultAudioEndpoint(EDataFlow.eCapture, ERole.eMultimedia, out dev) != 0 || dev == null)
                    return null;
                var iid = typeof(IAudioEndpointVolume).GUID;
                if (dev.Activate(ref iid, 23, IntPtr.Zero, out var obj) != 0)
                    return null;
                return obj as IAudioEndpointVolume;
            }
            catch { return null; }
            finally
            {
                SafeRelease(dev);
                SafeRelease(enumerator);
            }
        }

        public static bool GetMicMute()
        {
            IAudioEndpointVolume? vol = null;
            try
            {
                vol = GetMicVolumeObject();
                if (vol == null) return false;
                return vol.GetMute(out bool muted) == 0 && muted;
            }
            catch { return false; }
            finally { SafeRelease(vol); }
        }

        public static void SetMicMute(bool mute)
        {
            IAudioEndpointVolume? vol = null;
            try
            {
                vol = GetMicVolumeObject();
                if (vol == null) return;
                var ctx = Guid.Empty;
                vol.SetMute(mute, ref ctx);
            }
            catch { }
            finally { SafeRelease(vol); }
        }

        public static List<AudioSessionItem> GetAudioSessions()
        {
            var list = new List<AudioSessionItem>();
            var seenPids = new HashSet<uint>();
            IAudioSessionManager2? mgr = null;
            IAudioSessionEnumerator? enumr = null;
            try
            {
                mgr = GetSessionManager();
                if (mgr == null) return list;
                if (mgr.GetSessionEnumerator(out enumr) != 0 || enumr == null) return list;

                if (enumr.GetCount(out int count) != 0) return list;
                for (int i = 0; i < count; i++)
                {
                    IAudioSessionControl? ctrl = null;
                    try
                    {
                        if (enumr.GetSession(i, out ctrl) != 0 || ctrl == null) continue;

                        if (ctrl is not IAudioSessionControl2 ctrl2) continue;
                        if (ctrl2.GetProcessId(out uint pid) != 0) continue;
                        if (!seenPids.Add(pid)) continue;

                        string name = "";
                        ImageSource? icon = null;
                        // S_OK (0) = system sounds session; S_FALSE (1) = regular application session
                        if (ctrl2.IsSystemSoundsSession() == 0 || pid == 0)
                        {
                            name = "System Sounds";
                        }
                        else
                        {
                            try
                            {
                                using var p = Process.GetProcessById((int)pid);
                                name = p.ProcessName;
                                string? exe = null;
                                try { exe = p.MainModule?.FileName; } catch { }
                                if (!string.IsNullOrEmpty(exe))
                                    icon = IconHelper.GetIconForPath(exe);
                            }
                            catch { }

                            if (string.IsNullOrWhiteSpace(name))
                            {
                                if (ctrl.GetDisplayName(out string dn) == 0)
                                    name = dn ?? "";
                            }
                        }

                        if (string.IsNullOrWhiteSpace(name)) name = $"App ({pid})";

                        int volPct = 100;
                        bool muted = false;
                        if (ctrl is ISimpleAudioVolume sav)
                        {
                            if (sav.GetMasterVolume(out float f) == 0)
                                volPct = (int)Math.Round(f * 100);
                            if (sav.GetMute(out bool m) == 0)
                                muted = m;
                        }

                        list.Add(new AudioSessionItem
                        {
                            ProcessId = pid,
                            DisplayName = name,
                            VolumePercent = volPct,
                            IsMuted = muted,
                            Icon = icon
                        });
                    }
                    catch { }
                    finally
                    {
                        SafeRelease(ctrl);
                    }
                }
            }
            catch { }
            finally
            {
                SafeRelease(enumr);
                SafeRelease(mgr);
            }
            return list;
        }

        /// <summary>Processes currently playing audible sound, plus their executable names.</summary>
        internal static (HashSet<uint> Pids, HashSet<string> Names) GetActiveAudioProcesses()
        {
            var pids = new HashSet<uint>();
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            IAudioSessionManager2? mgr = null;
            IAudioSessionEnumerator? enumr = null;
            try
            {
                mgr = GetSessionManager();
                if (mgr == null || mgr.GetSessionEnumerator(out enumr) != 0 || enumr == null ||
                    enumr.GetCount(out int count) != 0) return (pids, names);
                for (int i = 0; i < count; i++)
                {
                    IAudioSessionControl? ctrl = null;
                    try
                    {
                        if (enumr.GetSession(i, out ctrl) != 0 || ctrl == null) continue;
                        if (ctrl.GetState(out int state) != 0 || state != 1 /* AudioSessionStateActive */) continue;
                        if (ctrl is not IAudioSessionControl2 ctrl2 || ctrl2.GetProcessId(out uint pid) != 0 || pid == 0) continue;
                        if (ctrl is ISimpleAudioVolume sav &&
                            ((sav.GetMute(out bool muted) == 0 && muted) || (sav.GetMasterVolume(out float v) == 0 && v < 0.005f)))
                            continue;
                        if (!pids.Add(pid)) continue;
                        // Browsers and Electron apps play audio from a child process.
                        using var p = Process.GetProcessById((int)pid);
                        names.Add(p.ProcessName);
                    }
                    catch { }
                    finally { SafeRelease(ctrl); }
                }
            }
            catch { }
            finally
            {
                SafeRelease(enumr);
                SafeRelease(mgr);
            }
            return (pids, names);
        }

        public static void SetSessionVolume(uint pid, int percent)
        {
            UpdateSessionAudio(pid, sav =>
            {
                var ctx = Guid.Empty;
                sav.SetMasterVolume(Math.Clamp(percent, 0, 100) / 100f, ref ctx);
            });
        }

        public static void SetSessionMute(uint pid, bool mute)
        {
            UpdateSessionAudio(pid, sav =>
            {
                var ctx = Guid.Empty;
                sav.SetMute(mute, ref ctx);
            });
        }

        private static void UpdateSessionAudio(uint targetPid, Action<ISimpleAudioVolume> action)
        {
            IAudioSessionManager2? mgr = null;
            IAudioSessionEnumerator? enumr = null;
            try
            {
                mgr = GetSessionManager();
                if (mgr == null) return;
                if (mgr.GetSessionEnumerator(out enumr) != 0 || enumr == null) return;
                if (enumr.GetCount(out int count) != 0) return;

                for (int i = 0; i < count; i++)
                {
                    IAudioSessionControl? ctrl = null;
                    try
                    {
                        if (enumr.GetSession(i, out ctrl) != 0 || ctrl == null) continue;
                        if (ctrl is IAudioSessionControl2 ctrl2)
                        {
                            if (ctrl2.GetProcessId(out uint pid) == 0 && pid == targetPid && ctrl is ISimpleAudioVolume sav)
                                action(sav);
                        }
                    }
                    catch { }
                    finally
                    {
                        SafeRelease(ctrl);
                    }
                }
            }
            catch { }
            finally
            {
                SafeRelease(enumr);
                SafeRelease(mgr);
            }
        }

        public static List<AudioDeviceInfo> GetOutputDevices()
        {
            var list = new List<AudioDeviceInfo>();
            IMMDeviceEnumerator? enumerator = null;
            IMMDeviceCollection? collection = null;
            try
            {
                enumerator = (IMMDeviceEnumerator)new MMDeviceEnumerator();
                string defaultId = "";
                IMMDevice? defDev = null;
                try
                {
                    if (enumerator.GetDefaultAudioEndpoint(EDataFlow.eRender, ERole.eMultimedia, out defDev) == 0 && defDev != null)
                        defDev.GetId(out defaultId);
                }
                catch { }
                finally { SafeRelease(defDev); }

                if (enumerator.EnumAudioEndpoints(EDataFlow.eRender, 0x00000001 /* DEVICE_STATE_ACTIVE */, out IntPtr colPtr) == 0 && colPtr != IntPtr.Zero)
                {
                    collection = (IMMDeviceCollection)Marshal.GetObjectForIUnknown(colPtr);
                    Marshal.Release(colPtr);
                    if (collection.GetCount(out uint count) != 0) return list;
                    var pkey = new PROPERTYKEY { fmtid = new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"), pid = 14 };

                    for (uint i = 0; i < count; i++)
                    {
                        IMMDevice? dev = null;
                        IPropertyStore? store = null;
                        try
                        {
                            if (collection.Item(i, out dev) != 0 || dev == null) continue;
                            if (dev.GetId(out string id) != 0 || string.IsNullOrEmpty(id)) continue;
                            string name = id;
                            if (dev.OpenPropertyStore(0 /* STGM_READ */, out store) == 0 && store != null)
                            {
                                var pv = default(PROPVARIANT);
                                try
                                {
                                    if (store.GetValue(ref pkey, out pv) == 0 && pv.vt == 31 /* VT_LPWSTR */ && pv.p != IntPtr.Zero)
                                    {
                                        name = Marshal.PtrToStringUni(pv.p) ?? id;
                                    }
                                }
                                finally
                                {
                                    try { PropVariantClear(ref pv); } catch { }
                                }
                            }
                            list.Add(new AudioDeviceInfo
                            {
                                Id = id,
                                Name = name,
                                IsDefault = id.Equals(defaultId, StringComparison.OrdinalIgnoreCase)
                            });
                        }
                        catch { }
                        finally
                        {
                            SafeRelease(store);
                            SafeRelease(dev);
                        }
                    }
                }
            }
            catch { }
            finally
            {
                SafeRelease(collection);
                SafeRelease(enumerator);
            }
            return list;
        }

        private static readonly object _duckLock = new();
        private static readonly Dictionary<uint, int> _preDuckVolumes = new();
        private static bool _isDucked = false;

        private static bool _duckingStopped;

        public static void StopDucking()
        {
            lock (_duckLock)
            {
                _duckingStopped = true;
                SetAudioDucking(false);
            }
        }

        public static void TickAutoDucking()
        {
            try
            {
                lock (_duckLock)
                {
                    bool duck = !_duckingStopped && ConfigService.Current.EnableAutoAudioDucking &&
                        (NotificationService.IsFocusMode || GetActiveAudioProcesses().Names.Any(name =>
                        {
                            string n = name.ToLowerInvariant();
                            return n.Contains("discord") || n.Contains("teams") || n.Contains("zoom") || n.Contains("skype") || n.Contains("webex");
                        }));
                    SetAudioDucking(duck);
                }
            }
            catch { }
        }

        public static void SetAudioDucking(bool duck)
        {
            try
            {
                lock (_duckLock)
                {
                    if (duck == _isDucked) return;
                    _isDucked = duck;
                    if (!duck)
                    {
                        foreach (var kv in _preDuckVolumes)
                            SetSessionVolume(kv.Key, kv.Value);
                        _preDuckVolumes.Clear();
                        return;
                    }
                    foreach (var s in GetAudioSessions())
                    {
                        string n = s.DisplayName.ToLowerInvariant();
                        if (s.VolumePercent > 25 &&
                            (n.Contains("spotify") || n.Contains("vlc") || n.Contains("chrome") || n.Contains("msedge") || n.Contains("firefox") || n.Contains("brave")))
                        {
                            _preDuckVolumes[s.ProcessId] = s.VolumePercent;
                            SetSessionVolume(s.ProcessId, 25);
                        }
                    }
                }
            }
            catch { }
        }

        public static bool SetDefaultOutputDevice(string deviceId)
        {
            if (string.IsNullOrWhiteSpace(deviceId)) return false;
            IPolicyConfig? policy = null;
            try
            {
                policy = (IPolicyConfig)new PolicyConfigClient();
                int console = policy.SetDefaultEndpoint(deviceId, ERole.eConsole);
                int multimedia = policy.SetDefaultEndpoint(deviceId, ERole.eMultimedia);
                int communications = policy.SetDefaultEndpoint(deviceId, ERole.eCommunications);
                return console == 0 && multimedia == 0 && communications == 0;
            }
            catch { return false; }
            finally { SafeRelease(policy); }
        }
    }
}
