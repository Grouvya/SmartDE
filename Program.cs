using System;
using System.Linq;
using System.Windows;

namespace GrouvyaDesktop
{
    /// <summary>
    /// Custom entry point (the csproj sets StartupObject to this class and
    /// includes App.xaml as a Page instead of an ApplicationDefinition).
    ///
    /// Command-line modes handled BEFORE any WPF window exists:
    ///   --service            run the watchdog Windows service host (Session 0,
    ///                        no UI — started by the Service Control Manager)
    ///   --install-service    install the service   (needs elevation)
    ///   --uninstall-service  stop + remove the service (needs elevation)
    ///   --start-service      start the service     (needs elevation)
    ///   --stop-service       stop the service      (needs elevation)
    /// With no mode argument the normal Smart DE shell UI starts.
    /// The service modes also write their result to the service log
    /// (%ProgramData%\GrouvyaDesktop\service.log) because a WinExe has no console.
    /// </summary>
    public static class Program
    {
        [STAThread]
        public static void Main(string[] args)
        {
            string? mode = args.FirstOrDefault(a => a.StartsWith("--", StringComparison.Ordinal))?.ToLowerInvariant();

            switch (mode)
            {
                case "--service":
                    Services.SmartDeServiceHost.Run();
                    return;
                case "--install-service":
                    // The Settings UI already wrote service.json with the user's
                    // real choices; only create it here when it's missing (the
                    // elevated process may run under a different admin account,
                    // whose %AppData% config is not the user's).
                    if (!System.IO.File.Exists(Services.ServiceManager.SharedConfigPath))
                    {
                        Services.ConfigService.Load();
                        Services.ServiceManager.WriteSharedConfig();
                    }
                    var (okI, errI) = Services.ServiceManager.Install();
                    Services.ServiceManager.Log(okI ? "--install-service: OK" : $"--install-service: FAILED — {errI}");
                    if (okI)
                    {
                        var (okS, errS) = Services.ServiceManager.Start();
                        Services.ServiceManager.Log(okS ? "--install-service: service started" : $"--install-service: start failed — {errS}");
                    }
                    return;
                case "--uninstall-service":
                    var (okU, errU) = Services.ServiceManager.Uninstall();
                    Services.ServiceManager.Log(okU ? "--uninstall-service: OK" : $"--uninstall-service: FAILED — {errU}");
                    return;
                case "--start-service":
                    var (okSt, errSt) = Services.ServiceManager.Start();
                    Services.ServiceManager.Log(okSt ? "--start-service: OK" : $"--start-service: FAILED — {errSt}");
                    return;
                case "--stop-service":
                    var (okSp, errSp) = Services.ServiceManager.Stop();
                    Services.ServiceManager.Log(okSp ? "--stop-service: OK" : $"--stop-service: FAILED — {errSp}");
                    return;
            }

            var app = new App();
            app.InitializeComponent();
            app.Run();
        }
    }
}
