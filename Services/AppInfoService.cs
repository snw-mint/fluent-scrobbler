using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using Windows.ApplicationModel;

namespace FluentScrobbler.Services
{
    public static class AppInfoService
    {
#if DEBUG
        public const string AppDataFolderName = "FluentScrobblerDev";
#else
        public const string AppDataFolderName = "FluentScrobbler";
#endif

        private static readonly Lazy<bool> _isPackaged = new(() =>
        {
            try
            {
                return Package.Current != null && !string.IsNullOrEmpty(Package.Current.Id.FamilyName);
            }
            catch
            {
                return false;
            }
        });

        public static bool IsPackaged => _isPackaged.Value;

        public static string AppDataPath => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            AppDataFolderName
        );

        public static string Version
        {
            get
            {
                try
                {
                    var v = Package.Current.Id.Version;
                    return $"{v.Major}.{v.Minor}.{v.Build}";
                }
                catch
                {
                    var info = Assembly.GetExecutingAssembly()
                        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;

                    if (!string.IsNullOrEmpty(info))
                    {
                        return NormalizeVersion(info);
                    }

                    var ver = Assembly.GetExecutingAssembly().GetName().Version;
                    return ver != null 
                        ? $"{ver.Major}.{ver.Minor}.{ver.Build}"
                        : "0.2.0";
                }
            }
        }

        private static string NormalizeVersion(string ver)
        {
            if (string.IsNullOrWhiteSpace(ver)) return "0.2.0";
            string clean = ver.Trim().TrimStart('v', 'V');
            int plus = clean.IndexOf('+');
            if (plus > 0) clean = clean.Substring(0, plus);
            int dash = clean.IndexOf('-');
            if (dash > 0) clean = clean.Substring(0, dash);

            var parts = clean.Split('.');
            if (parts.Length >= 3)
            {
                return $"{parts[0]}.{parts[1]}.{parts[2]}";
            }
            if (parts.Length == 2)
            {
                return $"{parts[0]}.{parts[1]}.0";
            }
            if (parts.Length == 1 && !string.IsNullOrEmpty(parts[0]))
            {
                return $"{parts[0]}.0.0";
            }
            return clean;
        }

        public static string FormattedVersion => $"v{Version}";

        public static string OsVersion
        {
            get
            {
                var version = Environment.OSVersion.Version;
                if (version.Major == 10)
                {
                    string windowsName = version.Build >= 22000 ? "Windows 11" : "Windows 10";
                    return $"{windowsName} (build {version.Build})";
                }
                return RuntimeInformation.OSDescription;
            }
        }

        public static string WindowsAppSdkVersion
        {
            get
            {
                try
                {
                    string version = Microsoft.Windows.ApplicationModel.WindowsAppRuntime.ReleaseInfo.AsString;
                    if (!string.IsNullOrWhiteSpace(version))
                    {
                        return version;
                    }
                }
                catch
                {
                }

                var attr = Assembly.GetExecutingAssembly()
                    .GetCustomAttributes<AssemblyMetadataAttribute>()
                    .FirstOrDefault(a => a.Key == "WindowsAppSdkVersion");

                return !string.IsNullOrWhiteSpace(attr?.Value) ? attr.Value : "Unknown";
            }
        }
    }
}