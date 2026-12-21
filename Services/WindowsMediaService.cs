using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Windows.Media.Control;
using FluentScrobbler.Models;

namespace FluentScrobbler.Services
{
    public class SourceAppInfo
    {
        public string AppId { get; set; } = string.Empty;
        public string DisplayName { get; set; } = string.Empty;
        public bool IsAllowed { get; set; } = true;
    }

    public class WindowsMediaService
    {
        private const string LocalSettingsAllowedKey = "AllowedScrobbleSources";
        private const string LocalSettingsKnownKey = "KnownScrobbleSources";
        private const string PrimaryArtistOnlyKey = "UsePrimaryArtistOnly";
        private const string CleanTrackTitlesKey = "CleanTrackTitles";
        private const string MinTrackLengthKey = "MinimumTrackLengthSeconds";
        private const string SendNowPlayingKey = "SendNowPlayingNotifications";
        private const string PercentageThresholdKey = "ScrobblePercentageThreshold";
        private const string MaxTimeThresholdKey = "MaximumTimeThresholdSeconds";

        private static readonly string SettingsFilePath = Path.Combine(
            AppInfoService.AppDataPath,
            "media_settings.json"
        );

        private static readonly object FileLock = new object();
        private static Dictionary<string, string>? _cache;
        private static readonly Dictionary<string, List<string>> _listCache = new();
        private static readonly ConcurrentDictionary<string, string> _resolvedDisplayNames = new(StringComparer.OrdinalIgnoreCase);

        private const uint SIGDN_NORMALDISPLAY = 0;
        private static readonly Guid IID_IShellItem = new("43826d1e-e718-42ee-bc55-a1e261c37bfe");

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
        private static extern int SHCreateItemFromParsingName(
            [MarshalAs(UnmanagedType.LPWStr)] string pszPath,
            IntPtr pbc,
            [In] ref Guid riid,
            [MarshalAs(UnmanagedType.Interface)] out IShellItem? ppv);

        [ComImport]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        [Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe")]
        private interface IShellItem
        {
            void BindToHandler(IntPtr pbc, [In] ref Guid bhid, [In] ref Guid riid, out IntPtr ppv);
            void GetParent(out IShellItem ppsi);
            [PreserveSig]
            int GetDisplayName(uint sigdnName, [MarshalAs(UnmanagedType.LPWStr)] out string? ppszName);
            void GetAttributes(uint sfgaoMask, out uint psfgaoAttribs);
            void Compare(IShellItem psi, uint hint, out int piOrder);
        }

        private static Dictionary<string, string> LoadSettingsFromFile()
        {
            lock (FileLock)
            {
                if (_cache != null) return new Dictionary<string, string>(_cache);

                try
                {
                    if (File.Exists(SettingsFilePath))
                    {
                        string json = File.ReadAllText(SettingsFilePath);
                        var dict = JsonSerializer.Deserialize(json, AppJsonContext.Default.DictionaryStringString);
                        if (dict != null)
                        {
                            _cache = dict;
                            return new Dictionary<string, string>(_cache);
                        }
                    }
                }
                catch
                {
                }
                _cache = new Dictionary<string, string>();
                return new Dictionary<string, string>(_cache);
            }
        }

        private static void SaveSettingsToFile(Dictionary<string, string> dict)
        {
            lock (FileLock)
            {
                _cache = new Dictionary<string, string>(dict);
                try
                {
                    string dir = Path.GetDirectoryName(SettingsFilePath)!;
                    if (!Directory.Exists(dir))
                    {
                        Directory.CreateDirectory(dir);
                    }

                    string tempPath = SettingsFilePath + ".tmp";
                    try
                    {
                        string json = JsonSerializer.Serialize(dict, AppJsonContext.Default.DictionaryStringString);
                        File.WriteAllText(tempPath, json);

                        if (File.Exists(SettingsFilePath))
                        {
                            File.Replace(tempPath, SettingsFilePath, null);
                        }
                        else
                        {
                            File.Move(tempPath, SettingsFilePath);
                        }
                    }
                    finally
                    {
                        if (File.Exists(tempPath))
                        {
                            try { File.Delete(tempPath); } catch { }
                        }
                    }
                }
                catch
                {
                }
            }
        }

        public bool IsPrimaryArtistOnlyEnabled()
        {
            var dict = LoadSettingsFromFile();
            if (dict.TryGetValue(PrimaryArtistOnlyKey, out string? val) && bool.TryParse(val, out bool result))
            {
                return result;
            }
            return false;
        }

        public void SetPrimaryArtistOnlyEnabled(bool enabled)
        {
            var dict = LoadSettingsFromFile();
            dict[PrimaryArtistOnlyKey] = enabled.ToString();
            SaveSettingsToFile(dict);
        }

        public bool IsCleanTrackTitlesEnabled()
        {
            var dict = LoadSettingsFromFile();
            if (dict.TryGetValue(CleanTrackTitlesKey, out string? val) && bool.TryParse(val, out bool res))
            {
                return res;
            }
            return false;
        }

        public void SetCleanTrackTitlesEnabled(bool enabled)
        {
            var dict = LoadSettingsFromFile();
            dict[CleanTrackTitlesKey] = enabled.ToString();
            SaveSettingsToFile(dict);
        }

        public int GetMinimumTrackLengthSeconds()
        {
            var dict = LoadSettingsFromFile();
            if (dict.TryGetValue(MinTrackLengthKey, out string? val) && int.TryParse(val, out int result))
            {
                return Math.Clamp(result, 10, 60);
            }
            return 10;
        }

        public void SetMinimumTrackLengthSeconds(int seconds)
        {
            var dict = LoadSettingsFromFile();
            dict[MinTrackLengthKey] = seconds.ToString();
            SaveSettingsToFile(dict);
        }

        public bool IsSendNowPlayingEnabled()
        {
            var dict = LoadSettingsFromFile();
            if (dict.TryGetValue(SendNowPlayingKey, out string? val) && bool.TryParse(val, out bool result))
            {
                return result;
            }
            return true;
        }

        public void SetSendNowPlayingEnabled(bool enabled)
        {
            var dict = LoadSettingsFromFile();
            dict[SendNowPlayingKey] = enabled.ToString();
            SaveSettingsToFile(dict);
        }

        public int GetScrobblePercentageThreshold()
        {
            var dict = LoadSettingsFromFile();
            if (dict.TryGetValue(PercentageThresholdKey, out string? val) && int.TryParse(val, out int result))
            {
                return Math.Clamp(result, 30, 95);
            }
            return 50;
        }

        public void SetScrobblePercentageThreshold(int percentage)
        {
            var dict = LoadSettingsFromFile();
            dict[PercentageThresholdKey] = Math.Clamp(percentage, 30, 95).ToString();
            SaveSettingsToFile(dict);
        }

        public int GetMaximumTimeThresholdSeconds()
        {
            var dict = LoadSettingsFromFile();
            if (dict.TryGetValue(MaxTimeThresholdKey, out string? val) && int.TryParse(val, out int result))
            {
                return Math.Clamp(result, 30, 360);
            }
            return 240;
        }

        public void SetMaximumTimeThresholdSeconds(int seconds)
        {
            var dict = LoadSettingsFromFile();
            dict[MaxTimeThresholdKey] = Math.Clamp(seconds, 30, 360).ToString();
            SaveSettingsToFile(dict);
        }

        private static readonly Regex AppleMusicArtistAlbumRegex = new(
            @"^\s*(?<artist>.+?)\s*[—–]\s*(?<album>.+?)\s*$",
            RegexOptions.Compiled
        );

        public static (string Artist, string Album) SplitAppleMusicArtistAlbum(string appId, string artist, string album)
        {
            if (FormatAppDisplayName(appId) != "Apple Music") return (artist, album);

            var m = AppleMusicArtistAlbumRegex.Match(artist);
            if (!m.Success) return (artist, album);

            return (m.Groups["artist"].Value, string.IsNullOrWhiteSpace(album) ? m.Groups["album"].Value : album);
        }

        public static Dictionary<string, string> GetSettingsSnapshot()
        {
            lock (FileLock)
            {
                return new Dictionary<string, string>(LoadSettingsFromFile());
            }
        }

        public static void ReplaceSettings(Dictionary<string, string> settings)
        {
            lock (FileLock)
            {
                _listCache.Clear();
                SaveSettingsToFile(new Dictionary<string, string>(settings));
            }
        }

        private static readonly Regex PrimaryArtistRegex = new(
            @"\s*[\(\[](?:feat\.?|ft\.?|featuring|with|and|e|y|et|&|,)\s+.*[\)\]]|\s+(?:feat\.?|ft\.?|featuring|with|and|e|y|et|&|,|x)\s+.*$|\s*[,;/\\|&].*$",
            RegexOptions.IgnoreCase | RegexOptions.Compiled
        );

        public static string FormatPrimaryArtist(string artist)
        {
            if (string.IsNullOrWhiteSpace(artist)) return artist;

            string cleaned = PrimaryArtistRegex.Replace(artist, string.Empty).Trim();
            return string.IsNullOrWhiteSpace(cleaned) ? artist.Trim() : cleaned;
        }

        private static readonly Regex CleanTrackTitleRegex = new(
            @"\s*[\(\[]\s*(?:(?:\d{4}\s*[-–—/]?\s*)?(?:digital\s+)?remaster(?:ed)?(?:\s+(?:version|\d{4}))?|remaster(?:ed)?(?:\s+\d{4})?|7[""”']*(?:\s*(?:edit|mix|version|single))?|radio\s+(?:edit|mix|version)|single\s+version)\s*[\)\]]|\s*[-–—]\s*(?:(?:\d{4}\s*[-–—/]?\s*)?(?:digital\s+)?remaster(?:ed)?(?:\s+(?:version|\d{4}))?|remaster(?:ed)?(?:\s+\d{4})?|7[""”']*(?:\s*(?:edit|mix|version|single))?|radio\s+(?:edit|mix|version)|single\s+version)\s*$",
            RegexOptions.IgnoreCase | RegexOptions.Compiled
        );

        public static string CleanTrackTitle(string title)
        {
            if (string.IsNullOrWhiteSpace(title)) return title;

            string cleaned = CleanTrackTitleRegex.Replace(title, string.Empty).Trim();
            return string.IsNullOrWhiteSpace(cleaned) ? title.Trim() : cleaned;
        }

        public List<string> GetKnownSources()
        {
            return GetStoredList(LocalSettingsKnownKey);
        }

        public Task<List<SourceAppInfo>> GetDetectedSourcesAsync()
        {
            var knownSources = GetStoredList(LocalSettingsKnownKey);
            var allowedSources = GetStoredList(LocalSettingsAllowedKey);

            var result = new List<SourceAppInfo>();
            foreach (var appId in knownSources)
            {
                result.Add(new SourceAppInfo
                {
                    AppId = appId,
                    DisplayName = FormatAppDisplayName(appId),
                    IsAllowed = allowedSources.Any(a => string.Equals(a, appId, StringComparison.OrdinalIgnoreCase))
                });
            }

            return Task.FromResult(result);
        }

        public static bool IsVlcInstalled()
        {
            try
            {
                if (Process.GetProcessesByName("vlc").Length > 0) return true;

                string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
                string pfx = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);

                if (File.Exists(Path.Combine(pf, "VideoLAN", "VLC", "vlc.exe"))) return true;
                if (!string.IsNullOrEmpty(pfx) && File.Exists(Path.Combine(pfx, "VideoLAN", "VLC", "vlc.exe"))) return true;

                using var k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\VideoLAN\VLC");
                if (k != null) return true;

                using var k32 = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\VideoLAN\VLC");
                if (k32 != null) return true;
            }
            catch
            {
            }
            return false;
        }

        public void RegisterKnownSource(string appId, string? displayName = null)
        {
            if (string.IsNullOrWhiteSpace(appId)) return;
            var knownSources = GetStoredList(LocalSettingsKnownKey);
            if (!knownSources.Any(s => string.Equals(s, appId, StringComparison.OrdinalIgnoreCase)))
            {
                knownSources.Add(appId);
                SaveStoredList(LocalSettingsKnownKey, knownSources);
            }

            if (!string.IsNullOrWhiteSpace(displayName) && !string.Equals(displayName, appId, StringComparison.OrdinalIgnoreCase))
            {
                _resolvedDisplayNames[appId] = displayName;
                var dict = LoadSettingsFromFile();
                string nameKey = $"SourceDisplayName_{appId.ToLowerInvariant()}";
                if (!dict.TryGetValue(nameKey, out var existing) || existing != displayName)
                {
                    dict[nameKey] = displayName;
                    SaveSettingsToFile(dict);
                }
            }
        }

        public void RemoveKnownSource(string appId)
        {
            if (string.IsNullOrWhiteSpace(appId)) return;
            _resolvedDisplayNames.TryRemove(appId, out _);
            var knownSources = GetStoredList(LocalSettingsKnownKey);
            knownSources.RemoveAll(s => string.Equals(s, appId, StringComparison.OrdinalIgnoreCase));
            SaveStoredList(LocalSettingsKnownKey, knownSources);

            var allowedSources = GetStoredList(LocalSettingsAllowedKey);
            allowedSources.RemoveAll(s => string.Equals(s, appId, StringComparison.OrdinalIgnoreCase));
            SaveStoredList(LocalSettingsAllowedKey, allowedSources);

            try
            {
                var dict = LoadSettingsFromFile();
                string nameKey = $"SourceDisplayName_{appId.ToLowerInvariant()}";
                if (dict.Remove(nameKey))
                {
                    SaveSettingsToFile(dict);
                }
            }
            catch
            {
            }

            ScrobblerBackgroundService.Instance.ForgetSource(appId);
        }

        public void SetSourceAllowed(string appId, bool isAllowed)
        {
            var allowedSources = GetStoredList(LocalSettingsAllowedKey);
            if (isAllowed)
            {
                if (!allowedSources.Any(a => string.Equals(a, appId, StringComparison.OrdinalIgnoreCase)))
                {
                    allowedSources.Add(appId);
                }
            }
            else
            {
                allowedSources.RemoveAll(a => string.Equals(a, appId, StringComparison.OrdinalIgnoreCase));
            }
            SaveStoredList(LocalSettingsAllowedKey, allowedSources);
        }

        public bool IsSourceAllowed(string appId)
        {
            var list = GetStoredList(LocalSettingsAllowedKey);
            return list.Any(a => string.Equals(a, appId, StringComparison.OrdinalIgnoreCase) || (a.Contains("vlc", StringComparison.OrdinalIgnoreCase) && appId.Contains("vlc", StringComparison.OrdinalIgnoreCase)));
        }

        private static List<string> GetStoredList(string key)
        {
            lock (FileLock)
            {
                if (_listCache.TryGetValue(key, out var cached))
                {
                    return new List<string>(cached);
                }

                var dict = LoadSettingsFromFile();
                if (dict.TryGetValue(key, out string? raw) && !string.IsNullOrWhiteSpace(raw))
                {
                    var list = raw.Split('|', StringSplitOptions.RemoveEmptyEntries).ToList();
                    _listCache[key] = list;
                    return new List<string>(list);
                }

                var empty = new List<string>();
                _listCache[key] = empty;
                return new List<string>();
            }
        }

        private static void SaveStoredList(string key, List<string> list)
        {
            lock (FileLock)
            {
                var distinct = list.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                _listCache[key] = distinct;
                var dict = LoadSettingsFromFile();
                dict[key] = string.Join('|', distinct);
                SaveSettingsToFile(dict);
            }
        }

        public static bool IsBrowserApp(string appId)
        {
            if (string.IsNullOrWhiteSpace(appId)) return false;

            string lower = appId.ToLowerInvariant();
            if (lower.Contains("chrome")
                || lower.Contains("msedge")
                || lower.Contains("microsoftedge")
                || lower.Contains("microsoft.edge")
                || lower.Contains("firefox")
                || lower.Contains("zen")
                || lower.Contains("librewolf")
                || lower.Contains("floorp")
                || lower.Contains("waterfox")
                || lower.Contains("brave")
                || lower.Contains("vivaldi")
                || lower.Contains("opera")
                || lower.Contains("chromium")
                || lower.Contains("thebrowsercompany")
                || lower.EndsWith("arc.exe"))
            {
                return true;
            }

            string displayName = FormatAppDisplayName(appId).Trim().ToLowerInvariant();
            return displayName is "zen"
                or "zen browser"
                or "firefox"
                or "mozilla firefox"
                or "chrome"
                or "google chrome"
                or "edge"
                or "microsoft edge"
                or "brave"
                or "brave browser"
                or "vivaldi"
                or "opera"
                or "opera gx"
                or "librewolf"
                or "floorp"
                or "waterfox"
                or "chromium"
                or "arc"
                or "arc browser";
        }

        public static string FormatAppDisplayName(string appId)
        {
            if (string.IsNullOrWhiteSpace(appId)) return "Unknown Application";

            if (_resolvedDisplayNames.TryGetValue(appId, out var cachedName))
            {
                return cachedName;
            }

            try
            {
                var dict = LoadSettingsFromFile();
                string nameKey = $"SourceDisplayName_{appId.ToLowerInvariant()}";
                if (dict.TryGetValue(nameKey, out string? customName) &&
                    !string.IsNullOrWhiteSpace(customName) &&
                    !string.Equals(customName, appId, StringComparison.OrdinalIgnoreCase))
                {
                    _resolvedDisplayNames[appId] = customName;
                    return customName;
                }
            }
            catch
            {
            }

            string resolved = ResolveAppDisplayName(appId);
            _resolvedDisplayNames[appId] = resolved;
            return resolved;
        }

        private static string ResolveAppDisplayName(string appId)
        {
            string? shellName = TryResolveShellAppsFolderName(appId);
            if (!string.IsNullOrWhiteSpace(shellName) && !string.Equals(shellName, appId, StringComparison.OrdinalIgnoreCase))
            {
                return shellName;
            }

            string? packagedName = TryResolvePackagedAppName(appId);
            if (!string.IsNullOrWhiteSpace(packagedName) && !string.Equals(packagedName, appId, StringComparison.OrdinalIgnoreCase))
            {
                return packagedName;
            }

            string? registryName = TryResolveRegistryAppName(appId);
            if (!string.IsNullOrWhiteSpace(registryName) && !string.Equals(registryName, appId, StringComparison.OrdinalIgnoreCase))
            {
                return registryName;
            }

            string lower = appId.ToLowerInvariant();
            if (lower.Contains("spotify")) return "Spotify";
            if (lower.Contains("chrome")) return "Google Chrome";
            if (lower.Contains("msedge") || lower.Contains("edge")) return "Microsoft Edge";
            if (lower.Contains("firefox")) return "Mozilla Firefox";
            if (lower.Contains("zen")) return "Zen Browser";
            if (lower.Contains("librewolf")) return "LibreWolf";
            if (lower.Contains("floorp")) return "Floorp";
            if (lower.Contains("waterfox")) return "Waterfox";
            if (lower.Contains("brave")) return "Brave";
            if (lower.Contains("vivaldi")) return "Vivaldi";
            if (lower.Contains("opera")) return "Opera";
            if (lower.Contains("applemusic") || lower.Contains("apple.music")) return "Apple Music";
            if (lower.Contains("itunes")) return "iTunes";
            if (lower.Contains("vlc")) return "VLC Media Player";
            if (lower.Contains("foobar")) return "foobar2000";
            if (lower.Contains("wmplayer") || lower.Contains("mediaplayer")) return "Windows Media Player";
            if (lower.Contains("winamp")) return "Winamp";
            if (lower.Contains("aimp")) return "AIMP";
            if (lower.Contains("musicbee")) return "MusicBee";
            if (lower.Contains("tidal")) return "TIDAL";
            if (lower.Contains("qobuz")) return "Qobuz";
            if (lower.Contains("deezer")) return "Deezer";
            if (lower.Contains("ytmdesktop") || lower.Contains("youtubemusic")) return "YouTube Music";
            if (lower.Contains("potplayer")) return "PotPlayer";
            if (lower.Contains("mpv")) return "mpv";
            if (lower.Contains("plex")) return "Plex";
            if (lower.Contains("kodi")) return "Kodi";

            string name = Path.GetFileNameWithoutExtension(appId);
            if (name.Contains('!'))
            {
                var parts = name.Split('!');
                name = parts[parts.Length - 1];
            }
            if (!string.IsNullOrEmpty(name))
            {
                return char.ToUpper(name[0]) + (name.Length > 1 ? name.Substring(1) : "");
            }
            return appId;
        }

        private static string? TryResolveShellAppsFolderName(string appId)
        {
            try
            {
                Guid iid = IID_IShellItem;
                int hr = SHCreateItemFromParsingName($@"shell:AppsFolder\{appId}", IntPtr.Zero, ref iid, out IShellItem? item);
                if (hr == 0 && item != null)
                {
                    try
                    {
                        if (item.GetDisplayName(SIGDN_NORMALDISPLAY, out string? displayName) == 0 && !string.IsNullOrWhiteSpace(displayName))
                        {
                            return displayName.Trim();
                        }
                    }
                    finally
                    {
                        Marshal.ReleaseComObject(item);
                    }
                }
            }
            catch
            {
            }
            return null;
        }

        private static string? TryResolvePackagedAppName(string appId)
        {
            if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041))
            {
                return null;
            }

            try
            {
                var info = Windows.ApplicationModel.AppInfo.GetFromAppUserModelId(appId);
                string? displayName = info?.DisplayInfo?.DisplayName;
                if (!string.IsNullOrWhiteSpace(displayName))
                {
                    return displayName.Trim();
                }
            }
            catch
            {
            }
            return null;
        }

        private static string? TryResolveRegistryAppName(string appId)
        {
            string subKey = $@"Software\Classes\AppUserModelId\{appId}";
            try
            {
                using var cuKey = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(subKey);
                if (cuKey?.GetValue("DisplayName") is string cuName && !string.IsNullOrWhiteSpace(cuName) && !cuName.StartsWith('@'))
                {
                    return cuName.Trim();
                }

                using var lmKey = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(subKey);
                if (lmKey?.GetValue("DisplayName") is string lmName && !string.IsNullOrWhiteSpace(lmName) && !lmName.StartsWith('@'))
                {
                    return lmName.Trim();
                }
            }
            catch
            {
            }
            return null;
        }

        public async Task<(string Title, string Artist, string Album, string SourceApp)?> GetCurrentWindowsMediaAsync()
        {
            try
            {
                var manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
                var sessions = manager?.GetSessions();
                if (sessions == null) return null;

                foreach (var session in sessions)
                {
                    try
                    {
                        string appId = session.SourceAppUserModelId;
                        if (!IsSourceAllowed(appId)) continue;

                        var playbackInfo = session.GetPlaybackInfo();
                        if (playbackInfo == null || playbackInfo.PlaybackStatus != GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing)
                            continue;

                        var mediaProperties = await session.TryGetMediaPropertiesAsync();
                        if (mediaProperties != null && !string.IsNullOrWhiteSpace(mediaProperties.Title))
                        {
                            string sourceName = FormatAppDisplayName(appId);
                            string rawArtist = !string.IsNullOrWhiteSpace(mediaProperties.Artist) ? mediaProperties.Artist.Trim() : (mediaProperties.AlbumArtist?.Trim() ?? string.Empty);
                            string album = mediaProperties.AlbumTitle ?? string.Empty;

                            (rawArtist, album) = SplitAppleMusicArtistAlbum(appId, rawArtist, album);

                            string artist = rawArtist;
                            if (IsPrimaryArtistOnlyEnabled())
                            {
                                artist = FormatPrimaryArtist(artist);
                            }
                            string title = mediaProperties.Title.Trim();
                            if (IsCleanTrackTitlesEnabled())
                            {
                                title = CleanTrackTitle(title);
                            }
                            return (title, artist, album, sourceName);
                        }
                    }
                    catch (Exception ex)
                    {
                        LogService.LogError("[Media Detection Error] Exception processing media session", ex);
                    }
                }
            }
            catch (Exception ex)
            {
                LogService.LogError("[Media Detection Error] Exception requesting media manager", ex);
            }
            return null;
        }

        public async Task<Windows.Storage.Streams.IRandomAccessStreamWithContentType?> GetCurrentWindowsMediaThumbnailAsync()
        {
            try
            {
                var manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
                var currentSession = manager?.GetCurrentSession();
                if (currentSession != null)
                {
                    var mediaProperties = await currentSession.TryGetMediaPropertiesAsync();
                    if (mediaProperties?.Thumbnail != null)
                    {
                        return await mediaProperties.Thumbnail.OpenReadAsync();
                    }
                }
            }
            catch
            {
            }
            return null;
        }
    }
}
