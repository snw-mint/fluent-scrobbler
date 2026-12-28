using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace FluentScrobbler.Services
{
    public static class SettingsService
    {
        private static readonly string SettingsFilePath = Path.Combine(
            AppInfoService.AppDataPath,
            "settings.json"
        );

        public const string LegacyPlayersEnabledKey = "EnableLegacyPlayerMonitoring";
        public const string TrayFlyoutEnabledKey = "EnableTrayQuickFlyout";
        public const string DisplayNameKey = "LocalDisplayName";

        public static string? GetDisplayName()
        {
            string? val = GetSetting(DisplayNameKey);
            return string.IsNullOrWhiteSpace(val) ? null : val.Trim();
        }

        public static void SetDisplayName(string? name)
        {
            SetSetting(DisplayNameKey, string.IsNullOrWhiteSpace(name) ? string.Empty : name.Trim());
        }

        public static bool IsTrayFlyoutEnabled()
        {
            string? val = GetSetting(TrayFlyoutEnabledKey);
            return string.IsNullOrEmpty(val) || val == "true";
        }

        public static void SetTrayFlyoutEnabled(bool enabled)
        {
            SetSetting(TrayFlyoutEnabledKey, enabled ? "true" : "false");
            MainWindow.Current?.SetTrayFlyoutState(enabled);
        }
        private const string MediaKeyPrefix = "media:";

        public static bool IsLegacyPlayersEnabled()
        {
            return GetSetting(LegacyPlayersEnabledKey) == "true";
        }

        public static void SetLegacyPlayersEnabled(bool enabled)
        {
            SetSetting(LegacyPlayersEnabledKey, enabled ? "true" : "false");
            LegacyPlayerWatcher.Instance.SetMonitoringState(enabled);
        }

        private static readonly Dictionary<string, string> _memoryCache = new(StringComparer.Ordinal);
        private static bool _cacheLoaded = false;
        private static readonly Lock LockObj = new();

        private static Dictionary<string, string> GetSettingsMapLocked()
        {
            if (!_cacheLoaded)
            {
                var loaded = LoadSettingsFromFile();
                foreach (var kv in loaded)
                {
                    _memoryCache[kv.Key] = kv.Value;
                }
                _cacheLoaded = true;
            }
            return _memoryCache;
        }

        public static string? GetSetting(string key)
        {
            if (AppInfoService.IsPackaged)
            {
                try
                {
                    var localSettings = Windows.Storage.ApplicationData.Current.LocalSettings;
                    if (localSettings.Values.TryGetValue(key, out var val) && val != null)
                    {
                        return val.ToString();
                    }
                }
                catch
                {
                }
            }

            lock (LockObj)
            {
                return GetSettingsMapLocked().TryGetValue(key, out var fileVal) ? fileVal : null;
            }
        }

        public static void SetSetting(string key, string value)
        {
            if (AppInfoService.IsPackaged)
            {
                try
                {
                    var localSettings = Windows.Storage.ApplicationData.Current.LocalSettings;
                    localSettings.Values[key] = value;
                }
                catch
                {
                }
            }

            lock (LockObj)
            {
                var map = GetSettingsMapLocked();
                map[key] = value;
                SaveSettingsToFile(new Dictionary<string, string>(map, StringComparer.Ordinal));
            }
        }

        private static Dictionary<string, string> LoadSettingsFromFile()
        {
            try
            {
                if (File.Exists(SettingsFilePath))
                {
                    string json = File.ReadAllText(SettingsFilePath);
                    return JsonSerializer.Deserialize(json, AppJsonContext.Default.DictionaryStringString)
                           ?? new Dictionary<string, string>();
                }
            }
            catch
            {
            }
            return new Dictionary<string, string>();
        }

        private static void SaveSettingsToFile(Dictionary<string, string> settings)
        {
            lock (LockObj)
            {
                try
                {
                    string? dir = Path.GetDirectoryName(SettingsFilePath);
                    if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                    {
                        Directory.CreateDirectory(dir);
                    }

                    string tempPath = SettingsFilePath + ".tmp";
                    try
                    {
                        string json = JsonSerializer.Serialize(settings, AppJsonContext.Default.DictionaryStringString);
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

        public static string GetSettingsFilePath() => SettingsFilePath;

        private const string BlockedRulesBackupKey = "backup:blocked_rules";
        private const string LocalScrobblesBackupKey = "backup:local_scrobbles";
        private const string LovedTracksBackupKey = "backup:loved_tracks";
        private const string LocalScrobbleCountBackupKey = "backup:local_scrobble_count";

        public static async Task ExportSettingsAsync(string destinationFilePath, bool includeLocalHistory = true)
        {
            Dictionary<string, string> settings;
            lock (LockObj)
            {
                settings = new Dictionary<string, string>(GetSettingsMapLocked(), StringComparer.Ordinal);
            }

            if (AppInfoService.IsPackaged)
            {
                try
                {
                    var localSettings = Windows.Storage.ApplicationData.Current.LocalSettings;
                    foreach (var pair in localSettings.Values)
                    {
                        if (pair.Value != null)
                        {
                            settings[pair.Key] = pair.Value.ToString() ?? string.Empty;
                        }
                    }
                }
                catch
                {
                }
            }

            settings.Remove("LastFmSessionKey");
            settings.Remove("LastFmUsername");
            settings.Remove("ListenBrainzUsername");

            foreach (var pair in WindowsMediaService.GetSettingsSnapshot())
            {
                settings[MediaKeyPrefix + pair.Key] = pair.Value;
            }

            var blockedRules = BlockedRulesService.Instance.GetRules().ToList();
            if (blockedRules.Count > 0)
            {
                settings[BlockedRulesBackupKey] = JsonSerializer.Serialize(blockedRules, AppJsonContext.Default.ListBlockedRule);
            }

            if (includeLocalHistory)
            {
                var (scrobbles, loved) = await LocalHistoryService.Instance.ExportAllAsync();
                settings[LocalScrobbleCountBackupKey] = scrobbles.Count.ToString();
                if (scrobbles.Count > 0)
                {
                    settings[LocalScrobblesBackupKey] = JsonSerializer.Serialize(scrobbles, AppJsonContext.Default.ListLocalScrobbleRecord);
                }
                if (loved.Count > 0)
                {
                    settings[LovedTracksBackupKey] = JsonSerializer.Serialize(loved, AppJsonContext.Default.ListLovedTrackRecord);
                }
            }

            string json = JsonSerializer.Serialize(settings, AppJsonContext.Default.DictionaryStringString);
            await File.WriteAllTextAsync(destinationFilePath, json);
        }

        public static async Task<bool> ImportSettingsAsync(string sourceFilePath)
        {
            if (!File.Exists(sourceFilePath)) return false;

            string json = await File.ReadAllTextAsync(sourceFilePath);
            var imported = JsonSerializer.Deserialize(json, AppJsonContext.Default.DictionaryStringString);
            if (imported == null || imported.Count == 0) return false;

            if (imported.TryGetValue(BlockedRulesBackupKey, out string? blockedJson))
            {
                imported.Remove(BlockedRulesBackupKey);
                if (!string.IsNullOrWhiteSpace(blockedJson))
                {
                    try
                    {
                        var rules = JsonSerializer.Deserialize(blockedJson, AppJsonContext.Default.ListBlockedRule);
                        if (rules != null)
                        {
                            BlockedRulesService.Instance.ReplaceRules(rules);
                        }
                    }
                    catch { }
                }
            }

            List<LocalScrobbleRecord>? importedScrobbles = null;
            List<LovedTrackRecord>? importedLoved = null;

            if (imported.TryGetValue(LocalScrobblesBackupKey, out string? scrobblesJson))
            {
                imported.Remove(LocalScrobblesBackupKey);
                if (!string.IsNullOrWhiteSpace(scrobblesJson))
                {
                    try
                    {
                        importedScrobbles = JsonSerializer.Deserialize(scrobblesJson, AppJsonContext.Default.ListLocalScrobbleRecord);
                    }
                    catch { }
                }
            }

            if (imported.TryGetValue(LovedTracksBackupKey, out string? lovedJson))
            {
                imported.Remove(LovedTracksBackupKey);
                if (!string.IsNullOrWhiteSpace(lovedJson))
                {
                    try
                    {
                        importedLoved = JsonSerializer.Deserialize(lovedJson, AppJsonContext.Default.ListLovedTrackRecord);
                    }
                    catch { }
                }
            }

            imported.Remove(LocalScrobbleCountBackupKey);

            if (importedScrobbles != null || importedLoved != null)
            {
                await LocalHistoryService.Instance.ImportRecordsAsync(importedScrobbles, importedLoved);
            }

            imported.Remove("LastFmSessionKey");
            imported.Remove("LastFmUsername");
            imported.Remove("ListenBrainzUsername");

            var media = new Dictionary<string, string>();
            foreach (var pair in imported.ToList())
            {
                if (pair.Key.StartsWith(MediaKeyPrefix, StringComparison.Ordinal))
                {
                    media[pair.Key.Substring(MediaKeyPrefix.Length)] = pair.Value;
                    imported.Remove(pair.Key);
                }
            }

            if (media.Count > 0)
            {
                WindowsMediaService.ReplaceSettings(media);
            }

            string? currentLastFmUser = GetSetting("LastFmUsername");
            string? currentLbUser = GetSetting("ListenBrainzUsername");

            lock (LockObj)
            {
                _memoryCache.Clear();
                foreach (var pair in imported)
                {
                    _memoryCache[pair.Key] = pair.Value;
                }
                if (!string.IsNullOrEmpty(currentLastFmUser)) _memoryCache["LastFmUsername"] = currentLastFmUser;
                if (!string.IsNullOrEmpty(currentLbUser)) _memoryCache["ListenBrainzUsername"] = currentLbUser;
                _cacheLoaded = true;
                SaveSettingsToFile(new Dictionary<string, string>(_memoryCache, StringComparer.Ordinal));
            }

            if (AppInfoService.IsPackaged)
            {
                try
                {
                    var localSettings = Windows.Storage.ApplicationData.Current.LocalSettings;
                    foreach (var pair in imported)
                    {
                        localSettings.Values[pair.Key] = pair.Value;
                    }
                }
                catch
                {
                }
            }

            return true;
        }
    }
}
