using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using Microsoft.Win32;

namespace GrouvyaDesktop.Services
{
    public sealed class GpuAdapterInfo
    {
        public string Name { get; set; } = "GPU";
        public long DedicatedVramMb { get; set; }
        public long SharedMemoryMb { get; set; }
        public uint VendorId { get; set; }
        public bool IsSoftware { get; set; }
        public bool IsDiscrete => !IsSoftware && (DedicatedVramMb >= 2048 || VendorId == 0x10DE);

        public string DisplayLabel => DedicatedVramMb >= 1024
            ? $"{Name} ({DedicatedVramMb / 1024.0:F1} GB VRAM)"
            : DedicatedVramMb > 0
                ? $"{Name} ({DedicatedVramMb} MB VRAM)"
                : Name;
    }

    /// <summary>
    /// Direct3D / DXGI GPU Acceleration controller for Smart DE's WPF GUI and WSLg Linux GUI apps.
    /// - Enforces hardware Direct3D rendering (RenderOptions.ProcessRenderMode + per-HWND HwndTarget.RenderMode)
    /// - Unlocks native monitor refresh rates (60–240 Hz) for WPF animations
    /// - Provides DPI-aware transient BitmapCache GPU surface caching for smooth animations & static layers
    /// - Syncs Windows DirectX per-app GPU preference (Auto / High Performance dGPU / Power Saving iGPU)
    /// - Enumerates physical GPU adapters via DXGI 1.1 with true 64-bit dedicated VRAM sizes
    /// </summary>
    public static class GpuAccelerationService
    {
        private static readonly object _winLock = new();
        private static readonly List<WeakReference<Window>> _trackedWindows = new();
        private static readonly object _adapterLock = new();
        private static List<GpuAdapterInfo>? _cachedAdapters;
        private static bool _frameRateMetadataOverridden;
        private static int _monitorRefreshHz = 60;

        public static event Action? SettingsChanged;

        public static bool IsHardwareAccelerationEnabled => ConfigService.Current.EnableGpuAcceleration;
        public static bool UseGpuSurfaceCaching =>
            ConfigService.Current.EnableGpuAcceleration &&
            ConfigService.Current.EnableGpuSurfaceCaching &&
            HardwareTier >= 1;

        public static int MonitorRefreshHz => _monitorRefreshHz;
        public static int TargetFrameRate =>
            ConfigService.Current.EnableGpuAcceleration && ConfigService.Current.EnableHighRefreshRateUi
                ? Math.Clamp(_monitorRefreshHz, 60, 240)
                : 60;

        /// <summary>WPF Direct3D capability tier: 0 = Software, 1 = Partial HW, 2 = Full HW.</summary>
        public static int HardwareTier
        {
            get
            {
                try { return RenderCapability.Tier >> 16; }
                catch { return 0; }
            }
        }

        public static bool SupportsPixelShader3
        {
            get
            {
                try { return RenderCapability.IsPixelShaderVersionSupported(3, 0); }
                catch { return false; }
            }
        }

        public static bool IsCurrentlyHardwareAccelerated =>
            RenderOptions.ProcessRenderMode != RenderMode.SoftwareOnly && HardwareTier >= 1;

        /// <summary>
        /// Must run once early during App.OnStartup (after ConfigService.Load and BEFORE creating windows).
        /// </summary>
        public static void InitializeOnStartup()
        {
            try
            {
                RefreshMonitorRefreshRate();
                ApplyProcessRenderMode();
                ApplyWindowsGpuPreference(ConfigService.Current.GpuAdapterPreference);

                if (!_frameRateMetadataOverridden)
                {
                    _frameRateMetadataOverridden = true;
                    try
                    {
                        Timeline.DesiredFrameRateProperty.OverrideMetadata(
                            typeof(Timeline),
                            new FrameworkPropertyMetadata(TargetFrameRate));
                    }
                    catch { }
                }

                // Enable hardware acceleration for embedded WebBrowser / WebView surfaces
                EnableWebGpuFeatureFlags();

                var primary = GetPrimaryAdapter();
                string modeLabel = IsCurrentlyHardwareAccelerated
                    ? $"Direct3D Hardware (Tier {HardwareTier}, PS3={SupportsPixelShader3})"
                    : $"Software Fallback (Tier {HardwareTier})";
                AppLog.Write($"GPU: {modeLabel} | Adapter: {primary?.DisplayLabel ?? "Unknown"} | Display: {_monitorRefreshHz} Hz (Target {TargetFrameRate} fps) | SurfaceCache={UseGpuSurfaceCaching} | Pref={ConfigService.Current.GpuAdapterPreference}");
            }
            catch (Exception ex)
            {
                AppLog.Write($"GPU init warning: {ex.Message}");
            }
        }

        public static void ApplyProcessRenderMode()
        {
            try
            {
                RenderOptions.ProcessRenderMode = ConfigService.Current.EnableGpuAcceleration
                    ? RenderMode.Default
                    : RenderMode.SoftwareOnly;
            }
            catch { }
        }

        public static void RefreshMonitorRefreshRate()
        {
            try
            {
                int bestHz = 60;
                var dm = new DEVMODEW { dmSize = (ushort)Marshal.SizeOf<DEVMODEW>() };
                if (EnumDisplaySettingsW(null, ENUM_CURRENT_SETTINGS, ref dm) && dm.dmDisplayFrequency >= 50)
                {
                    int hz = (int)dm.dmDisplayFrequency;
                    // Normalize fractional NTSC/VESA modes (59.94 -> 60, 119.88 -> 120, 143.9 -> 144, 239.7 -> 240)
                    if (hz is 59 or 119 or 143 or 164 or 239) hz += 1;
                    bestHz = Math.Clamp(hz, 60, 240);
                }
                _monitorRefreshHz = bestHz;
            }
            catch
            {
                _monitorRefreshHz = 60;
            }
        }

        /// <summary>
        /// Attaches GPU rendering options to a Smart DE WPF Window and tracks it for live updates.
        /// Safe to call from SourceInitialized or Loaded.
        /// </summary>
        public static void AttachWindow(Window window)
        {
            if (window == null) return;
            try
            {
                lock (_winLock)
                {
                    _trackedWindows.RemoveAll(wr => !wr.TryGetTarget(out var w) || ReferenceEquals(w, window));
                    _trackedWindows.Add(new WeakReference<Window>(window));
                }

                ApplyToWindow(window);
            }
            catch { }
        }

        public static void ApplyToWindow(Window window)
        {
            if (window == null) return;
            try
            {
                bool hw = ConfigService.Current.EnableGpuAcceleration;

                // Per-HWND hardware/software render mode override
                IntPtr hwnd = new WindowInteropHelper(window).Handle;
                if (hwnd != IntPtr.Zero)
                {
                    var src = HwndSource.FromHwnd(hwnd);
                    if (src?.CompositionTarget != null)
                    {
                        src.CompositionTarget.RenderMode = hw ? RenderMode.Default : RenderMode.SoftwareOnly;
                    }
                }

                // High-quality GPU texture filtering when HW accelerated, fast filtering in software mode
                RenderOptions.SetBitmapScalingMode(window, hw ? BitmapScalingMode.HighQuality : BitmapScalingMode.LowQuality);
                RenderOptions.SetCachingHint(window, hw ? CachingHint.Cache : CachingHint.Unspecified);

                // Tune root DropShadowEffect RenderingBias for GPU Performance shader pass
                if (window.Content is UIElement rootEl && rootEl.Effect is DropShadowEffect dse && !dse.IsFrozen)
                {
                    dse.RenderingBias = hw ? RenderingBias.Performance : RenderingBias.Quality;
                }
            }
            catch { }
        }

        /// <summary>
        /// Applies updated GPU acceleration settings immediately across all open Smart DE windows.
        /// </summary>
        public static void ApplySettingsLive()
        {
            RefreshMonitorRefreshRate();
            ApplyProcessRenderMode();
            ApplyWindowsGpuPreference(ConfigService.Current.GpuAdapterPreference);

            List<Window> alive = new();
            lock (_winLock)
            {
                for (int i = _trackedWindows.Count - 1; i >= 0; i--)
                {
                    if (_trackedWindows[i].TryGetTarget(out var w))
                        alive.Add(w);
                    else
                        _trackedWindows.RemoveAt(i);
                }
            }

            foreach (var w in alive)
            {
                try
                {
                    w.Dispatcher.BeginInvoke(() => ApplyToWindow(w));
                }
                catch { }
            }

            AppLog.Write($"GPU: Live update — HW={ConfigService.Current.EnableGpuAcceleration}, SurfaceCache={UseGpuSurfaceCaching}, TargetFps={TargetFrameRate}, Pref={ConfigService.Current.GpuAdapterPreference}, WslGpu={ConfigService.Current.EnableWslGpuAcceleration}");
            SettingsChanged?.Invoke();
        }

        /// <summary>
        /// Creates a DPI-aware GPU BitmapCache for crisp text &amp; vector compositing during animations or static backgrounds.
        /// </summary>
        public static BitmapCache CreateDpiBitmapCache(Visual? visual = null)
        {
            double scale = 1.0;
            try
            {
                if (visual != null)
                {
                    var src = PresentationSource.FromVisual(visual);
                    if (src?.CompositionTarget != null)
                        scale = Math.Clamp(src.CompositionTarget.TransformToDevice.M11, 1.0, 2.5);
                }
            }
            catch { }

            return new BitmapCache
            {
                RenderAtScale = scale,
                EnableClearType = true,
                SnapsToDevicePixels = true
            };
        }

        /// <summary>
        /// Applies or removes static GPU texture caching on heavy static visual elements (e.g., wallpaper image).
        /// </summary>
        public static void ApplyStaticSurfaceCache(UIElement? element)
        {
            if (element == null) return;
            try
            {
                if (UseGpuSurfaceCaching)
                {
                    if (element.CacheMode is not BitmapCache)
                        element.CacheMode = CreateDpiBitmapCache(element);
                }
                else
                {
                    element.CacheMode = null;
                }
            }
            catch { }
        }

        /// <summary>
        /// Configures hardware brush caching hints on DrawingBrush / TileBrush backgrounds (AI abstract / blended wallpaper).
        /// </summary>
        public static void ConfigureBrushCaching(TileBrush brush)
        {
            if (brush == null) return;
            try
            {
                if (UseGpuSurfaceCaching)
                {
                    RenderOptions.SetCachingHint(brush, CachingHint.Cache);
                    RenderOptions.SetCacheInvalidationThresholdMinimum(brush, 0.5);
                    RenderOptions.SetCacheInvalidationThresholdMaximum(brush, 2.0);
                }
            }
            catch { }
        }

        /// <summary>
        /// Writes Windows DirectX Per-App GPU Preference (HKCU\Software\Microsoft\DirectX\UserGpuPreferences)
        /// so Windows DXGI routes Smart DE to High Performance (dGPU), Power Saving (iGPU), or System Auto.
        /// </summary>
        public static void ApplyWindowsGpuPreference(string preference)
        {
            try
            {
                string? exePath = Environment.ProcessPath;
                if (string.IsNullOrWhiteSpace(exePath)) return;

                using var key = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\DirectX\UserGpuPreferences");
                if (key == null) return;

                if (string.Equals(preference, "HighPerformance", StringComparison.OrdinalIgnoreCase))
                    key.SetValue(exePath, "GpuPreference=2;", RegistryValueKind.String);
                else if (string.Equals(preference, "PowerSaving", StringComparison.OrdinalIgnoreCase))
                    key.SetValue(exePath, "GpuPreference=1;", RegistryValueKind.String);
                else
                    key.DeleteValue(exePath, throwOnMissingValue: false);
            }
            catch { }
        }

        /// <summary>
        /// Returns an optional MESA_D3D12_DEFAULT_ADAPTER_NAME hint for WSLg Linux GUI apps
        /// matching the user's preferred GPU vendor (e.g. NVIDIA / AMD / Intel), or null for default.
        /// </summary>
        public static string? GetPreferredWslMesaAdapterName()
        {
            if (!ConfigService.Current.EnableWslGpuAcceleration) return null;
            string pref = ConfigService.Current.GpuAdapterPreference ?? "Auto";
            var adapters = GetGpuAdapters().Where(a => !a.IsSoftware).ToList();
            if (adapters.Count == 0) return null;

            GpuAdapterInfo? chosen = null;
            if (pref.Equals("HighPerformance", StringComparison.OrdinalIgnoreCase))
                chosen = adapters.OrderByDescending(a => a.DedicatedVramMb).FirstOrDefault();
            else if (pref.Equals("PowerSaving", StringComparison.OrdinalIgnoreCase))
                chosen = adapters.OrderBy(a => a.DedicatedVramMb).FirstOrDefault();

            if (chosen == null) return null;
            if (chosen.Name.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase)) return "NVIDIA";
            if (chosen.Name.Contains("AMD", StringComparison.OrdinalIgnoreCase) || chosen.Name.Contains("Radeon", StringComparison.OrdinalIgnoreCase)) return "AMD";
            if (chosen.Name.Contains("Intel", StringComparison.OrdinalIgnoreCase)) return "Intel";
            return null;
        }

        public static List<GpuAdapterInfo> GetGpuAdapters(bool forceRefresh = false)
        {
            lock (_adapterLock)
            {
                if (!forceRefresh && _cachedAdapters != null)
                    return new List<GpuAdapterInfo>(_cachedAdapters);
            }

            var list = EnumerateDxgiAdapters();
            if (list.Count == 0)
            {
                // Fallback to Windows Display Class registry
                try
                {
                    using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}\0000");
                    string? name = key?.GetValue("DriverDesc")?.ToString()?.Trim();
                    if (!string.IsNullOrWhiteSpace(name))
                        list.Add(new GpuAdapterInfo { Name = name });
                }
                catch { }
            }

            lock (_adapterLock)
            {
                _cachedAdapters = list;
                return new List<GpuAdapterInfo>(list);
            }
        }

        public static GpuAdapterInfo? GetPrimaryAdapter()
        {
            var adapters = GetGpuAdapters();
            var hw = adapters.Where(a => !a.IsSoftware).ToList();
            if (hw.Count == 0) return adapters.FirstOrDefault();

            string pref = ConfigService.Current.GpuAdapterPreference ?? "Auto";
            if (pref.Equals("PowerSaving", StringComparison.OrdinalIgnoreCase))
                return hw.OrderBy(a => a.DedicatedVramMb).First();
            // Default / HighPerformance: show highest-VRAM physical GPU first
            return hw.OrderByDescending(a => a.DedicatedVramMb).First();
        }

        public static string GetStatusSummary()
        {
            var primary = GetPrimaryAdapter();
            string tierText = IsCurrentlyHardwareAccelerated
                ? $"Direct3D Hardware (Tier {HardwareTier})"
                : $"Software Fallback (Tier {HardwareTier})";
            string gpuText = primary?.DisplayLabel ?? "Standard Display Adapter";
            return $"{tierText} • {gpuText} • {TargetFrameRate} Hz";
        }

        private static void EnableWebGpuFeatureFlags()
        {
            try
            {
                string exeName = Path.GetFileName(Environment.ProcessPath ?? "GrouvyaDesktop.exe");
                using var k1 = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Internet Explorer\Main\FeatureControl\FEATURE_GPU_RENDERING");
                k1?.SetValue(exeName, ConfigService.Current.EnableGpuAcceleration ? 1 : 0, RegistryValueKind.DWord);
                using var k2 = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Internet Explorer\Main\FeatureControl\FEATURE_ACCELERATED_2D_CANVAS");
                k2?.SetValue(exeName, ConfigService.Current.EnableGpuAcceleration ? 1 : 0, RegistryValueKind.DWord);
            }
            catch { }
        }

        #region DXGI 1.1 & Display Refresh Rate Interop

        private const int ENUM_CURRENT_SETTINGS = -1;
        private const int DXGI_ERROR_NOT_FOUND = unchecked((int)0x887A0002);
        private const uint DXGI_ADAPTER_FLAG_SOFTWARE = 2;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct DEVMODEW
        {
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
            public string dmDeviceName;
            public ushort dmSpecVersion;
            public ushort dmDriverVersion;
            public ushort dmSize;
            public ushort dmDriverExtra;
            public uint dmFields;
            public int dmPositionX;
            public int dmPositionY;
            public uint dmDisplayOrientation;
            public uint dmDisplayFixedOutput;
            public short dmColor;
            public short dmDuplex;
            public short dmYResolution;
            public short dmTTOption;
            public short dmCollate;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
            public string dmFormName;
            public ushort dmLogPixels;
            public uint dmBitsPerPel;
            public uint dmPelsWidth;
            public uint dmPelsHeight;
            public uint dmDisplayFlags;
            public uint dmDisplayFrequency;
            public uint dmICMMethod;
            public uint dmICMIntent;
            public uint dmMediaType;
            public uint dmDitherType;
            public uint dmReserved1;
            public uint dmReserved2;
            public uint dmPanningWidth;
            public uint dmPanningHeight;
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern bool EnumDisplaySettingsW(string? lpszDeviceName, int iModeNum, ref DEVMODEW lpDevMode);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct DXGI_ADAPTER_DESC1
        {
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
            public string Description;
            public uint VendorId;
            public uint DeviceId;
            public uint SubSysId;
            public uint Revision;
            public UIntPtr DedicatedVideoMemory;
            public UIntPtr DedicatedSystemMemory;
            public UIntPtr SharedSystemMemory;
            public long AdapterLuid;
            public uint Flags;
        }

        [ComImport]
        [Guid("770aae78-f26f-4dba-a829-253c83d1b387")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IDXGIFactory1
        {
            // IDXGIObject
            [PreserveSig] int SetPrivateData(ref Guid name, uint dataSize, IntPtr data);
            [PreserveSig] int SetPrivateDataInterface(ref Guid name, IntPtr unknown);
            [PreserveSig] int GetPrivateData(ref Guid name, ref uint dataSize, IntPtr data);
            [PreserveSig] int GetParent(ref Guid riid, out IntPtr parent);
            // IDXGIFactory
            [PreserveSig] int EnumAdapters(uint adapter, out IntPtr ppAdapter);
            [PreserveSig] int MakeWindowAssociation(IntPtr windowHandle, uint flags);
            [PreserveSig] int GetWindowAssociation(out IntPtr pWindowHandle);
            [PreserveSig] int CreateSwapChain(IntPtr pDevice, IntPtr pDesc, out IntPtr ppSwapChain);
            [PreserveSig] int CreateSoftwareAdapter(IntPtr module, out IntPtr ppAdapter);
            // IDXGIFactory1
            [PreserveSig] int EnumAdapters1(uint adapter, out IDXGIAdapter1? ppAdapter);
            [PreserveSig] int IsCurrent();
        }

        [ComImport]
        [Guid("29038f61-3839-4626-91fd-086879011a05")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IDXGIAdapter1
        {
            // IDXGIObject
            [PreserveSig] int SetPrivateData(ref Guid name, uint dataSize, IntPtr data);
            [PreserveSig] int SetPrivateDataInterface(ref Guid name, IntPtr unknown);
            [PreserveSig] int GetPrivateData(ref Guid name, ref uint dataSize, IntPtr data);
            [PreserveSig] int GetParent(ref Guid riid, out IntPtr parent);
            // IDXGIAdapter
            [PreserveSig] int EnumOutputs(uint output, out IntPtr ppOutput);
            [PreserveSig] int GetDesc(IntPtr pDesc);
            [PreserveSig] int CheckInterfaceSupport(ref Guid interfaceName, out long umdVersion);
            // IDXGIAdapter1
            [PreserveSig] int GetDesc1(out DXGI_ADAPTER_DESC1 pDesc);
        }

        [DllImport("dxgi.dll")]
        private static extern int CreateDXGIFactory1(ref Guid riid, out IDXGIFactory1? ppFactory);

        private static List<GpuAdapterInfo> EnumerateDxgiAdapters()
        {
            var result = new List<GpuAdapterInfo>();
            IDXGIFactory1? factory = null;
            try
            {
                Guid iid = new("770aae78-f26f-4dba-a829-253c83d1b387");
                int hr = CreateDXGIFactory1(ref iid, out factory);
                if (hr != 0 || factory == null) return result;

                for (uint i = 0; i < 16; i++)
                {
                    int hrEnum = factory.EnumAdapters1(i, out var adapter);
                    if (hrEnum == DXGI_ERROR_NOT_FOUND || hrEnum != 0 || adapter == null) break;
                    try
                    {
                        if (adapter.GetDesc1(out var desc) == 0)
                        {
                            bool isSw = (desc.Flags & DXGI_ADAPTER_FLAG_SOFTWARE) != 0;
                            string name = (desc.Description ?? "").Trim();
                            if (!string.IsNullOrEmpty(name))
                            {
                                result.Add(new GpuAdapterInfo
                                {
                                    Name = name,
                                    DedicatedVramMb = (long)((ulong)desc.DedicatedVideoMemory / (1024UL * 1024UL)),
                                    SharedMemoryMb = (long)((ulong)desc.SharedSystemMemory / (1024UL * 1024UL)),
                                    VendorId = desc.VendorId,
                                    IsSoftware = isSw
                                });
                            }
                        }
                    }
                    finally
                    {
                        try { Marshal.ReleaseComObject(adapter); } catch { }
                    }
                }
            }
            catch { }
            finally
            {
                if (factory != null)
                {
                    try { Marshal.ReleaseComObject(factory); } catch { }
                }
            }
            return result;
        }

        #endregion
    }
}
