using System;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace FluentScrobbler.Services
{
    public enum InstallChannel
    {
        Standalone,
        WinGet,
        MicrosoftStore
    }

    public class UpdateService
    {
        private static readonly Lazy<UpdateService> _instance = new(() => new UpdateService());
        public static UpdateService Instance => _instance.Value;

        private readonly HttpClient _httpClient;
        private const string ReleasesApiUrl = "https://api.github.com/repos/snw-mint/fluent-scrobbler/releases";
        public const string DefaultReleasesUrl = "https://github.com/snw-mint/fluent-scrobbler/releases";
        public const string StoreProductUrl = "ms-windows-store://pdp/?ProductId=9N5RMD87SPVM";
        public const string WinGetPackageId = "SnowMint.FluentScrobbler";
        private const string LastCheckKey = "LastUpdateCheckUtc";
        private static readonly TimeSpan Cooldown = TimeSpan.FromHours(24);

        public bool IsUpdateAvailable { get; private set; }
        public string LatestVersion { get; private set; } = string.Empty;
        public string InstallerDownloadUrl { get; private set; } = string.Empty;
        public string InstallerFileName { get; private set; } = string.Empty;
        public string ReleaseNotes { get; private set; } = string.Empty;
        public InstallChannel DetectedChannel { get; private set; } = InstallChannel.Standalone;
        public string ReleaseUrl => AppInfoService.IsPackaged ? StoreProductUrl : DefaultReleasesUrl;
        public DateTime? LastCheckTime { get; private set; }

        public event EventHandler? UpdateStatusChanged;

        private readonly SemaphoreSlim _checkLock = new(1, 1);
        private int _notifiedFlag;
        private int _channelDetectStarted;

        private UpdateService()
        {
            _httpClient = new HttpClient();
            _httpClient.DefaultRequestHeaders.Add("User-Agent", "FluentScrobbler");
            _httpClient.DefaultRequestHeaders.Add("Accept", "application/vnd.github.v3+json");
            _httpClient.Timeout = TimeSpan.FromSeconds(15);
            LoadLastCheckTime();
        }

        private void LoadLastCheckTime()
        {
            try
            {
                string? saved = SettingsService.GetSetting(LastCheckKey);
                if (!string.IsNullOrEmpty(saved) && DateTime.TryParse(saved, null, System.Globalization.DateTimeStyles.RoundtripKind, out var dt))
                {
                    LastCheckTime = dt;
                }
            }
            catch (Exception ex)
            {
                LogService.LogError("[UpdateService] Failed to load last update check time", ex);
            }
        }

        public async Task<InstallChannel> DetectInstallChannelAsync()
        {
            if (AppInfoService.IsPackaged)
            {
                DetectedChannel = InstallChannel.MicrosoftStore;
                return DetectedChannel;
            }

            if (Interlocked.Exchange(ref _channelDetectStarted, 1) == 1)
            {
                return DetectedChannel;
            }

            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                var psi = new ProcessStartInfo
                {
                    FileName = "winget",
                    Arguments = $"list --id {WinGetPackageId} --exact --disable-interactivity --accept-source-agreements",
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                };

                using var proc = Process.Start(psi);
                if (proc == null) return DetectedChannel;

                try
                {
                    var outputTask = proc.StandardOutput.ReadToEndAsync(cts.Token);
                    await proc.WaitForExitAsync(cts.Token);
                    string output = await outputTask;
                    if (proc.ExitCode == 0 && output.Contains(WinGetPackageId, StringComparison.OrdinalIgnoreCase))
                    {
                        DetectedChannel = InstallChannel.WinGet;
                    }
                }
                catch (OperationCanceledException)
                {
                    try { proc.Kill(entireProcessTree: true); } catch { }
                    DetectedChannel = InstallChannel.Standalone;
                }
            }
            catch
            {
                DetectedChannel = InstallChannel.Standalone;
            }

            return DetectedChannel;
        }

        public async Task CheckForUpdatesAsync(bool force = false)
        {
            if (!force && LastCheckTime.HasValue)
            {
                if (DateTime.UtcNow - LastCheckTime.Value < Cooldown)
                {
                    LogService.LogInfo($"[UpdateService] Skipping update check (cooldown active, last check: {LastCheckTime.Value:u})");
                    return;
                }
            }

            if (!await _checkLock.WaitAsync(0))
            {
                return;
            }

            try
            {
                LogService.LogInfo($"[UpdateService] Checking for updates (force: {force})...");
                using var response = await _httpClient.GetAsync(ReleasesApiUrl);
                if (!response.IsSuccessStatusCode)
                {
                    LogService.LogWarning($"[UpdateService] GitHub releases API returned status {response.StatusCode}");
                    return;
                }

                string json = await response.Content.ReadAsStringAsync();
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;

                string bestTagName = string.Empty;
                JsonElement? bestRelease = null;

                if (root.ValueKind == JsonValueKind.Array)
                {
                    foreach (var release in root.EnumerateArray())
                    {
                        if (release.TryGetProperty("draft", out var draftProp) && draftProp.GetBoolean())
                        {
                            continue;
                        }

                        if (release.TryGetProperty("prerelease", out var pre) && pre.GetBoolean())
                        {
                            continue;
                        }

                        string tag = release.TryGetProperty("tag_name", out var tagProp) ? tagProp.GetString() ?? string.Empty : string.Empty;
                        if (string.IsNullOrEmpty(tag) && release.TryGetProperty("name", out var nameProp))
                        {
                            tag = nameProp.GetString() ?? string.Empty;
                        }

                        if (string.IsNullOrEmpty(bestTagName) || IsNewerVersion(tag, bestTagName))
                        {
                            bestTagName = tag;
                            bestRelease = release;
                        }
                    }
                }
                else if (root.ValueKind == JsonValueKind.Object)
                {
                    if ((root.TryGetProperty("draft", out var rootDraft) && rootDraft.GetBoolean()) ||
                        (root.TryGetProperty("prerelease", out var rootPre) && rootPre.GetBoolean()))
                    {
                        return;
                    }

                    bestTagName = root.TryGetProperty("tag_name", out var tagProp) ? tagProp.GetString() ?? string.Empty : string.Empty;
                    if (string.IsNullOrEmpty(bestTagName) && root.TryGetProperty("name", out var nameProp))
                    {
                        bestTagName = nameProp.GetString() ?? string.Empty;
                    }
                    bestRelease = root;
                }

                LastCheckTime = DateTime.UtcNow;
                SettingsService.SetSetting(LastCheckKey, LastCheckTime.Value.ToString("o"));

                string currentVersion = AppInfoService.Version;
                if (!string.IsNullOrEmpty(bestTagName) && IsNewerVersion(bestTagName, currentVersion))
                {
                    IsUpdateAvailable = true;
                    LatestVersion = bestTagName.StartsWith("v", StringComparison.OrdinalIgnoreCase) ? bestTagName : $"v{bestTagName}";
                    InstallerDownloadUrl = string.Empty;
                    InstallerFileName = string.Empty;
                    ReleaseNotes = string.Empty;

                    if (bestRelease.HasValue)
                    {
                        ExtractReleaseDetails(bestRelease.Value);
                    }

                    if (AppInfoService.IsPackaged)
                    {
                        DetectedChannel = InstallChannel.MicrosoftStore;
                    }
                    else
                    {
                        _ = DetectInstallChannelAsync();
                    }

                    LogService.LogInfo($"[UpdateService] New update available: {LatestVersion} (current: v{currentVersion})");
                    UpdateStatusChanged?.Invoke(this, EventArgs.Empty);

                    if (Interlocked.Exchange(ref _notifiedFlag, 1) == 0)
                    {
                        NotificationService.ShowUpdateAvailableNotification(LatestVersion, ReleaseUrl);
                    }
                }
                else
                {
                    IsUpdateAvailable = false;
                    LogService.LogInfo($"[UpdateService] App is up to date (current: v{currentVersion}, latest: {bestTagName})");
                    UpdateStatusChanged?.Invoke(this, EventArgs.Empty);
                }
            }
            catch (Exception ex)
            {
                LogService.LogError("[UpdateService] Failed to check for updates", ex);
            }
            finally
            {
                _checkLock.Release();
            }
        }

        private void ExtractReleaseDetails(JsonElement release)
        {
            if (release.TryGetProperty("body", out var bodyProp))
            {
                ReleaseNotes = bodyProp.GetString()?.Trim() ?? string.Empty;
            }

            if (!release.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array)
                return;

            string archSuffix = RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "arm64" : "x64";
            string fallbackUrl = string.Empty;
            string fallbackName = string.Empty;

            foreach (var asset in assets.EnumerateArray())
            {
                string name = asset.TryGetProperty("name", out var n) ? n.GetString() ?? string.Empty : string.Empty;
                string url = asset.TryGetProperty("browser_download_url", out var u) ? u.GetString() ?? string.Empty : string.Empty;

                if (!name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || string.IsNullOrEmpty(url))
                    continue;

                if (name.Contains(archSuffix, StringComparison.OrdinalIgnoreCase))
                {
                    InstallerFileName = name;
                    InstallerDownloadUrl = url;
                    return;
                }

                if (string.IsNullOrEmpty(fallbackUrl))
                {
                    fallbackName = name;
                    fallbackUrl = url;
                }
            }

            if (!string.IsNullOrEmpty(fallbackUrl))
            {
                InstallerFileName = fallbackName;
                InstallerDownloadUrl = fallbackUrl;
            }
        }

        public async Task<string?> DownloadStandaloneInstallerAsync(IProgress<double>? progress, CancellationToken ct)
        {
            if (string.IsNullOrEmpty(InstallerDownloadUrl)) return null;

            string tempDir = Path.Combine(Path.GetTempPath(), "FluentScrobbler-Update");
            Directory.CreateDirectory(tempDir);

            string fileName = string.IsNullOrWhiteSpace(InstallerFileName) ? "FluentScrobbler-Setup.exe" : InstallerFileName;
            string destPath = Path.Combine(tempDir, fileName);

            using var downloadClient = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
            downloadClient.DefaultRequestHeaders.Add("User-Agent", "FluentScrobbler");

            using var response = await downloadClient.GetAsync(InstallerDownloadUrl, HttpCompletionOption.ResponseHeadersRead, ct);
            response.EnsureSuccessStatusCode();

            long? totalBytes = response.Content.Headers.ContentLength;
            await using var contentStream = await response.Content.ReadAsStreamAsync(ct);
            await using var fileStream = new FileStream(destPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);

            byte[] buffer = new byte[81920];
            long totalRead = 0;
            int read;

            while ((read = await contentStream.ReadAsync(buffer, ct)) > 0)
            {
                await fileStream.WriteAsync(buffer.AsMemory(0, read), ct);
                totalRead += read;
                if (totalBytes.HasValue && totalBytes.Value > 0)
                {
                    progress?.Report((double)totalRead / totalBytes.Value * 100.0);
                }
            }

            progress?.Report(100.0);
            return destPath;
        }

        public bool LaunchStandaloneInstaller(string installerPath)
        {
            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = installerPath,
                    Arguments = "/SP- /SILENT /NORESTART /CLOSEAPPLICATIONS /RESTARTAPPLICATIONS",
                    UseShellExecute = true
                });
                return true;
            }
            catch (Exception ex)
            {
                LogService.LogError("[UpdateService] Failed to launch standalone installer", ex);
                return false;
            }
        }

        public bool LaunchWinGetUpgrade()
        {
            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = "cmd.exe",
                    Arguments = $"/c winget upgrade --id {WinGetPackageId} --exact --accept-package-agreements --accept-source-agreements & pause",
                    UseShellExecute = true
                });
                return true;
            }
            catch (Exception ex)
            {
                LogService.LogError("[UpdateService] Failed to launch WinGet upgrade", ex);
                return false;
            }
        }

        public static bool IsNewerVersion(string latestStr, string currentStr)
        {
            if (string.IsNullOrWhiteSpace(latestStr) || string.IsNullOrWhiteSpace(currentStr))
                return false;

            string cleanLatest = latestStr.Trim().TrimStart('v', 'V');
            string cleanCurrent = currentStr.Trim().TrimStart('v', 'V');

            int dashIndex = cleanLatest.IndexOf('-');
            if (dashIndex > 0) cleanLatest = cleanLatest.Substring(0, dashIndex);

            dashIndex = cleanCurrent.IndexOf('-');
            if (dashIndex > 0) cleanCurrent = cleanCurrent.Substring(0, dashIndex);

            if (Version.TryParse(cleanLatest, out var latestVer) && Version.TryParse(cleanCurrent, out var currentVer))
            {
                return latestVer > currentVer;
            }

            var latestParts = cleanLatest.Split('.');
            var currentParts = cleanCurrent.Split('.');
            int maxLen = Math.Max(latestParts.Length, currentParts.Length);

            for (int i = 0; i < maxLen; i++)
            {
                int l = i < latestParts.Length && int.TryParse(latestParts[i], out int lv) ? lv : 0;
                int c = i < currentParts.Length && int.TryParse(currentParts[i], out int cv) ? cv : 0;
                if (l > c) return true;
                if (l < c) return false;
            }

            return false;
        }
    }
}
