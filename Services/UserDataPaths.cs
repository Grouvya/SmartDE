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
