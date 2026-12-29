using System;
using System.IO;

namespace GrouvyaDesktop.Services
{
    /// <summary>Resolves the signed-in user's folders inside an elevated child process.</summary>
    public static class UserDataPaths
    {
        public const string RoamingOverrideVariable = "SMARTDE_ORIGINAL_ROAMING_APPDATA";
        public const string LocalOverrideVariable = "SMARTDE_ORIGINAL_LOCAL_APPDATA";
        public const string ProfileOverrideVariable = "SMARTDE_ORIGINAL_USERPROFILE";

        public static string RoamingAppData => Resolve(RoamingOverrideVariable, Environment.SpecialFolder.ApplicationData);
        public static string LocalAppData => Resolve(LocalOverrideVariable, Environment.SpecialFolder.LocalApplicationData);
        public static string UserProfile => Resolve(ProfileOverrideVariable, Environment.SpecialFolder.UserProfile);

        /// <summary>
        /// Applies the original user's folders passed by Smart DE's UAC restart.
        /// This must run before ConfigService/AppLog read any per-user paths.
        /// Only existing, fully-qualified directories are accepted.
        /// </summary>
        public static void ApplyCommandLineOverrides(string[] args)
        {
            if (args == null || args.Length == 0) return;

            for (int i = 0; i < args.Length - 1; i++)
            {
                string variable = args[i].ToLowerInvariant() switch
                {
                    "--smartde-roaming-appdata" => RoamingOverrideVariable,
                    "--smartde-local-appdata" => LocalOverrideVariable,
                    "--smartde-user-profile" => ProfileOverrideVariable,
                    _ => ""
                };
                if (variable.Length == 0) continue;

                string candidate = args[++i]?.Trim().Trim('"') ?? "";
                try
                {
                    if (!Path.IsPathFullyQualified(candidate) || !Directory.Exists(candidate))
                        continue;
                    Environment.SetEnvironmentVariable(variable, Path.GetFullPath(candidate));
                }
                catch
                {
                    // Invalid or inaccessible handoff paths leave the normal
                    // per-user special-folder resolution in place.
                }
            }
        }

        private static string Resolve(string variable, Environment.SpecialFolder fallback)
        {
            try
            {
                string? path = Environment.GetEnvironmentVariable(variable);
                if (!string.IsNullOrWhiteSpace(path) && Path.IsPathFullyQualified(path) && Directory.Exists(path))
                    return Path.GetFullPath(path);
            }
            catch { }

            return Environment.GetFolderPath(fallback);
        }
    }
}
