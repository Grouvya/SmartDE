using System;
using System.Collections.Generic;
using System.Diagnostics;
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
        [ComImport]
        [Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
        private class MMDeviceEnumerator { }

        private enum EDataFlow { eRender, eCapture, eAll }
        private enum ERole { eConsole, eMultimedia, eCommunications }

        [Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDeviceEnumerator
        {
            int EnumAudioEndpoints(EDataFlow dataFlow, int dwStateMask, out IntPtr ppDevices);
            int GetDefaultAudioEndpoint(EDataFlow dataFlow, ERole role, out IMMDevice ppEndpoint);
        }

        [Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDevice
        {
            int Activate(ref Guid iid, int dwClsCtx, IntPtr pActivationParams, [MarshalAs(UnmanagedType.IUnknown)] out object ppInterface);
            int OpenPropertyStore(int stgmAccess, out IPropertyStore ppProperties);
            int GetId([MarshalAs(UnmanagedType.LPWStr)] out string ppstrId);
            int GetState(out int pdwState);
        }

        [Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDeviceCollection
        {
            int GetCount(out uint pcDevices);
            int Item(uint nDevice, out IMMDevice ppDevice);
        }

        [Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IPropertyStore
        {
            int GetCount(out uint cProps);
            int GetAt(uint iProp, out PROPERTYKEY pkey);
            int GetValue(ref PROPERTYKEY key, out PROPVARIANT pv);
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
            int GetMixFormat(string pszDeviceName, IntPtr ppFormat);
            int GetDeviceFormat(string pszDeviceName, int bDefault, IntPtr ppFormat);
            int ResetDeviceFormat(string pszDeviceName);
            int SetDeviceFormat(string pszDeviceName, IntPtr pEndpointFormat, IntPtr mixFormat);
            int GetProcessingPeriod(string pszDeviceName, int bDefault, IntPtr pmftDefaultPeriod, IntPtr pmftMinimumPeriod);
            int SetProcessingPeriod(string pszDeviceName, IntPtr pmftPeriod);
            int GetShareMode(string pszDeviceName, IntPtr pMode);
            int SetShareMode(string pszDeviceName, IntPtr mode);
            int GetPropertyValue(string pszDeviceName, int bFxStore, IntPtr key, IntPtr pv);
            int SetPropertyValue(string pszDeviceName, int bFxStore, IntPtr key, IntPtr pv);
            int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string wszDeviceId, ERole eRole);
            int SetEndpointVisibility(string pszDeviceName, int bVisible);
        }

        [Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioEndpointVolume
        {
            int RegisterControlChangeNotify(IntPtr pNotify);
            int UnregisterControlChangeNotify(IntPtr pNotify);
            int GetChannelCount(out uint pnChannelCount);
            int SetMasterVolumeLevel(float fLevelDB, Guid pguidEventContext);
            int SetMasterVolumeLevelScalar(float fLevel, Guid pguidEventContext);
            int GetMasterVolumeLevel(out float pfLevelDB);
            int GetMasterVolumeLevelScalar(out float pfLevel);
            int SetChannelVolumeLevel(uint nChannel, float fLevelDB, Guid pguidEventContext);
            int SetChannelVolumeLevelScalar(uint nChannel, float fLevel, Guid pguidEventContext);
            int GetChannelVolumeLevel(uint nChannel, out float pfLevelDB);
            int GetChannelVolumeLevelScalar(uint nChannel, out float pfLevel);
            int SetMute([MarshalAs(UnmanagedType.Bool)] bool bMute, Guid pguidEventContext);
            int GetMute(out bool pbMute);
        }

        [Guid("77AA99A0-1BD6-484F-8B70-469FD08D6976"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioSessionManager2
        {
            int GetAudioSessionControl(IntPtr AudioSessionGuid, uint StreamFlags, out IntPtr SessionControl);
            int GetSimpleAudioVolume(IntPtr AudioSessionGuid, uint StreamFlags, out IntPtr AudioVolume);
            int GetSessionEnumerator(out IAudioSessionEnumerator SessionEnum);
        }

        [Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioSessionEnumerator
        {
            int GetCount(out int SessionCount);
            int GetSession(int SessionCount, out IAudioSessionControl Session);
        }

        [Guid("F4B1A599-7266-4319-A8CA-E70ACB11E8CD"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioSessionControl
        {
            int GetState(out int pRetVal);
            int GetDisplayName([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);
            int SetDisplayName([MarshalAs(UnmanagedType.LPWStr)] string Value, Guid EventContext);
            int GetIconPath([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);
            int SetIconPath([MarshalAs(UnmanagedType.LPWStr)] string Value, Guid EventContext);
            int GetGroupingParam(out Guid pRetVal);
            int SetGroupingParam(Guid Override, Guid EventContext);
            int RegisterAudioSessionNotification(IntPtr NewNotifications);
            int UnregisterAudioSessionNotification(IntPtr NewNotifications);
        }

        [Guid("bfb7ff88-7239-4fc9-8fa2-07c950be9c6d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioSessionControl2
        {
            int GetState(out int pRetVal);
            int GetDisplayName([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);
            int SetDisplayName([MarshalAs(UnmanagedType.LPWStr)] string Value, Guid EventContext);
            int GetIconPath([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);
            int SetIconPath([MarshalAs(UnmanagedType.LPWStr)] string Value, Guid EventContext);
            int GetGroupingParam(out Guid pRetVal);
            int SetGroupingParam(Guid Override, Guid EventContext);
            int RegisterAudioSessionNotification(IntPtr NewNotifications);
            int UnregisterAudioSessionNotification(IntPtr NewNotifications);
            int GetSessionIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);
            int GetSessionInstanceIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);
            int GetProcessId(out uint pRetVal);
            int IsSystemSoundsSession();
            int SetDuckingPreference(bool optOut);
        }

        [Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface ISimpleAudioVolume
        {
            int SetMasterVolume(float fLevel, Guid EventContext);
            int GetMasterVolume(out float pfLevel);
            int SetMute([MarshalAs(UnmanagedType.Bool)] bool bMute, Guid EventContext);
            int GetMute(out bool pbMute);
        }

        private static IAudioEndpointVolume? GetVolumeObject()
        {
            try
            {
                var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumerator();
                enumerator.GetDefaultAudioEndpoint(EDataFlow.eRender, ERole.eMultimedia, out var device);
                var iid = typeof(IAudioEndpointVolume).GUID;
                device.Activate(ref iid, 23, IntPtr.Zero, out var obj);
                Marshal.ReleaseComObject(device);
                Marshal.ReleaseComObject(enumerator);
                return obj as IAudioEndpointVolume;
            }
            catch { return null; }
        }

        private static IAudioSessionManager2? GetSessionManager()
        {
            try
            {
                var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumerator();
                enumerator.GetDefaultAudioEndpoint(EDataFlow.eRender, ERole.eMultimedia, out var device);
                var iid = typeof(IAudioSessionManager2).GUID;
                device.Activate(ref iid, 23, IntPtr.Zero, out var obj);
                Marshal.ReleaseComObject(device);
                Marshal.ReleaseComObject(enumerator);
                return obj as IAudioSessionManager2;
            }
            catch { return null; }
        }

        public static (int Percent, bool IsMuted) GetMasterVolume()
        {
            try
            {
                var vol = GetVolumeObject();
                if (vol == null) return (50, false);
                vol.GetMasterVolumeLevelScalar(out float level);
                vol.GetMute(out bool muted);
                Marshal.ReleaseComObject(vol);
                return ((int)Math.Round(level * 100), muted);
            }
            catch { return (50, false); }
        }

        public static void SetMasterVolume(int percent)
        {
            try
            {
                var vol = GetVolumeObject();
                if (vol == null) return;
                vol.SetMasterVolumeLevelScalar(Math.Clamp(percent, 0, 100) / 100f, Guid.Empty);
                Marshal.ReleaseComObject(vol);
            }
            catch { }
        }

        public static void SetMute(bool mute)
        {
            try
            {
                var vol = GetVolumeObject();
                if (vol == null) return;
                vol.SetMute(mute, Guid.Empty);
                Marshal.ReleaseComObject(vol);
            }
            catch { }
        }

        private static IAudioEndpointVolume? GetMicVolumeObject()
        {
            try
            {
                var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumerator();
                enumerator.GetDefaultAudioEndpoint(EDataFlow.eCapture, ERole.eMultimedia, out var dev);
                var iid = typeof(IAudioEndpointVolume).GUID;
                dev.Activate(ref iid, 23, IntPtr.Zero, out var obj);
                Marshal.ReleaseComObject(dev);
                Marshal.ReleaseComObject(enumerator);
                return (IAudioEndpointVolume)obj;
            }
            catch { return null; }
        }

        public static bool GetMicMute()
        {
            try
            {
                var vol = GetMicVolumeObject();
                if (vol == null) return false;
                vol.GetMute(out bool muted);
                Marshal.ReleaseComObject(vol);
                return muted;
            }
            catch { return false; }
        }

        public static void SetMicMute(bool mute)
        {
            try
            {
                var vol = GetMicVolumeObject();
                if (vol == null) return;
                vol.SetMute(mute, Guid.Empty);
                Marshal.ReleaseComObject(vol);
            }
            catch { }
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
                mgr.GetSessionEnumerator(out enumr);
                if (enumr == null) return list;

                enumr.GetCount(out int count);
                for (int i = 0; i < count; i++)
                {
                    IAudioSessionControl? ctrl = null;
                    try
                    {
                        enumr.GetSession(i, out ctrl);
                        if (ctrl == null) continue;

                        if (ctrl is not IAudioSessionControl2 ctrl2) continue;
                        ctrl2.GetProcessId(out uint pid);
                        if (!seenPids.Add(pid)) continue;

                        string name = "";
                        ImageSource? icon = null;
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
                                ctrl.GetDisplayName(out name);
                            }
                        }

                        if (string.IsNullOrWhiteSpace(name)) name = $"App ({pid})";

                        int volPct = 100;
                        bool muted = false;
                        if (ctrl is ISimpleAudioVolume sav)
                        {
                            sav.GetMasterVolume(out float f);
                            sav.GetMute(out muted);
                            volPct = (int)Math.Round(f * 100);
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
                        if (ctrl != null) try { Marshal.ReleaseComObject(ctrl); } catch { }
                    }
                }
            }
            catch { }
            finally
            {
                if (enumr != null) try { Marshal.ReleaseComObject(enumr); } catch { }
                if (mgr != null) try { Marshal.ReleaseComObject(mgr); } catch { }
            }
            return list;
        }

        public static void SetSessionVolume(uint pid, int percent)
        {
            UpdateSessionAudio(pid, sav => sav.SetMasterVolume(Math.Clamp(percent, 0, 100) / 100f, Guid.Empty));
        }

        public static void SetSessionMute(uint pid, bool mute)
        {
            UpdateSessionAudio(pid, sav => sav.SetMute(mute, Guid.Empty));
        }

        private static void UpdateSessionAudio(uint targetPid, Action<ISimpleAudioVolume> action)
        {
            IAudioSessionManager2? mgr = null;
            IAudioSessionEnumerator? enumr = null;
            try
            {
                mgr = GetSessionManager();
                if (mgr == null) return;
                mgr.GetSessionEnumerator(out enumr);
                if (enumr == null) return;
                enumr.GetCount(out int count);

                for (int i = 0; i < count; i++)
                {
                    IAudioSessionControl? ctrl = null;
                    try
                    {
                        enumr.GetSession(i, out ctrl);
                        if (ctrl is IAudioSessionControl2 ctrl2)
                        {
                            ctrl2.GetProcessId(out uint pid);
                            if (pid == targetPid && ctrl is ISimpleAudioVolume sav)
                                action(sav);
                        }
                    }
                    catch { }
                    finally
                    {
                        if (ctrl != null) try { Marshal.ReleaseComObject(ctrl); } catch { }
                    }
                }
            }
            catch { }
            finally
            {
                if (enumr != null) try { Marshal.ReleaseComObject(enumr); } catch { }
                if (mgr != null) try { Marshal.ReleaseComObject(mgr); } catch { }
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
                try
                {
                    enumerator.GetDefaultAudioEndpoint(EDataFlow.eRender, ERole.eMultimedia, out var defDev);
                    defDev?.GetId(out defaultId);
                    if (defDev != null) Marshal.ReleaseComObject(defDev);
                }
                catch { }

                enumerator.EnumAudioEndpoints(EDataFlow.eRender, 0x00000001 /* DEVICE_STATE_ACTIVE */, out IntPtr colPtr);
                if (colPtr != IntPtr.Zero)
                {
                    collection = (IMMDeviceCollection)Marshal.GetObjectForIUnknown(colPtr);
                    Marshal.Release(colPtr);
                    collection.GetCount(out uint count);
                    var pkey = new PROPERTYKEY { fmtid = new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"), pid = 14 };

                    for (uint i = 0; i < count; i++)
                    {
                        IMMDevice? dev = null;
                        IPropertyStore? store = null;
                        try
                        {
                            collection.Item(i, out dev);
                            if (dev == null) continue;
                            dev.GetId(out string id);
                            string name = id;
                            if (dev.OpenPropertyStore(0 /* STGM_READ */, out store) == 0 && store != null)
                            {
                                if (store.GetValue(ref pkey, out var pv) == 0 && pv.vt == 31 /* VT_LPWSTR */ && pv.p != IntPtr.Zero)
                                {
                                    name = Marshal.PtrToStringUni(pv.p) ?? id;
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
                            if (store != null) try { Marshal.ReleaseComObject(store); } catch { }
                            if (dev != null) try { Marshal.ReleaseComObject(dev); } catch { }
                        }
                    }
                }
            }
            catch { }
            finally
            {
                if (collection != null) try { Marshal.ReleaseComObject(collection); } catch { }
                if (enumerator != null) try { Marshal.ReleaseComObject(enumerator); } catch { }
            }
            return list;
        }

        private static readonly Dictionary<uint, int> _preDuckVolumes = new();
        private static bool _isDucked = false;

        public static void TickAutoDucking()
        {
            try
            {
                var sessions = GetAudioSessions();
                bool commsActive = sessions.Any(s =>
                {
                    if (s.IsMuted || s.VolumePercent <= 0) return false;
                    string n = s.DisplayName.ToLowerInvariant();
                    return n.Contains("discord") || n.Contains("teams") || n.Contains("zoom") || n.Contains("skype") || n.Contains("webex");
                });
                SetAudioDucking(commsActive);
            }
            catch { }
        }

        public static void SetAudioDucking(bool duck)
        {
            if (duck == _isDucked) return;
            _isDucked = duck;
            try
            {
                var sessions = GetAudioSessions();
                if (duck)
                {
                    _preDuckVolumes.Clear();
                    foreach (var s in sessions)
                    {
                        string n = s.DisplayName.ToLowerInvariant();
                        if (n.Contains("spotify") || n.Contains("vlc") || n.Contains("chrome") || n.Contains("msedge") || n.Contains("firefox") || n.Contains("brave"))
                        {
                            _preDuckVolumes[s.ProcessId] = s.VolumePercent;
                            if (s.VolumePercent > 25) SetSessionVolume(s.ProcessId, 25);
                        }
                    }
                }
                else
                {
                    foreach (var kv in _preDuckVolumes)
                        SetSessionVolume(kv.Key, kv.Value);
                    _preDuckVolumes.Clear();
                }
            }
            catch { }
        }

        public static void SetDefaultOutputDevice(string deviceId)
        {
            if (string.IsNullOrWhiteSpace(deviceId)) return;
            try
            {
                var policy = (IPolicyConfig)new PolicyConfigClient();
                policy.SetDefaultEndpoint(deviceId, ERole.eConsole);
                policy.SetDefaultEndpoint(deviceId, ERole.eMultimedia);
                policy.SetDefaultEndpoint(deviceId, ERole.eCommunications);
                Marshal.ReleaseComObject(policy);
            }
            catch { }
        }
    }
}
