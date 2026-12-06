using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using Windows.Security.Credentials;
using FluentScrobbler.Models;

namespace FluentScrobbler.Services
{
    internal sealed class LbSubmitListensRequest
    {
        [JsonPropertyName("listen_type")]
        public string ListenType { get; set; } = string.Empty;

        [JsonPropertyName("payload")]
        public List<LbListenPayload> Payload { get; set; } = new();
    }

    internal sealed class LbListenPayload
    {
        [JsonPropertyName("listened_at")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public long? ListenedAt { get; set; }

        [JsonPropertyName("track_metadata")]
        public LbTrackMetadata TrackMetadata { get; set; } = new();
    }

    internal sealed class LbTrackMetadata
    {
        [JsonPropertyName("artist_name")]
        public string ArtistName { get; set; } = string.Empty;

        [JsonPropertyName("track_name")]
        public string TrackName { get; set; } = string.Empty;

        [JsonPropertyName("release_name")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? ReleaseName { get; set; }
    }

    public class ListenBrainzProvider : IScrobbleProvider
    {
        public string Name => "ListenBrainz";
        public static event EventHandler? SessionInvalidated;

        private const string BaseUrl = "https://api.listenbrainz.org/1/";
        private const string UsernameSettingKey = "ListenBrainzUsername";
        private const string VaultResourcePrefix = "ListenBrainz:";

        private static readonly HttpClient _httpClient;
        private static readonly ConcurrentDictionary<string, DateTimeOffset> _submittedScrobbles = new(StringComparer.OrdinalIgnoreCase);
        private static (string? Username, string? Token)? _cachedSession;

        static ListenBrainzProvider()
        {
            var handler = new SocketsHttpHandler
            {
                PooledConnectionLifetime = TimeSpan.FromMinutes(2),
                PooledConnectionIdleTimeout = TimeSpan.FromSeconds(20),
                ConnectTimeout = TimeSpan.FromSeconds(10)
            };
            _httpClient = new HttpClient(handler)
            {
                Timeout = TimeSpan.FromSeconds(20)
            };
            _httpClient.DefaultRequestHeaders.Add("User-Agent", $"FluentScrobbler-WindowsApp/{AppInfoService.Version}");
        }

        public bool IsLoggedIn()
        {
            var (username, token) = GetUserSession();
            return !string.IsNullOrEmpty(username) && !string.IsNullOrEmpty(token);
        }

        public (string? Username, string? Token) GetUserSession()
        {
            if (_cachedSession.HasValue && !string.IsNullOrEmpty(_cachedSession.Value.Token))
            {
                return _cachedSession.Value;
            }

            string? username = SettingsService.GetSetting(UsernameSettingKey);
            if (string.IsNullOrEmpty(username))
            {
                _cachedSession = null;
                return (null, null);
            }

            try
            {
                var vault = new PasswordVault();
                var cred = vault.Retrieve(AppInfoService.AppDataFolderName, VaultResourcePrefix + username);
                cred.RetrievePassword();
                if (!string.IsNullOrEmpty(cred.Password))
                {
                    _cachedSession = (username, cred.Password);
                    return _cachedSession.Value;
                }
            }
            catch
            {
            }

            return (username, null);
        }

        public void SaveUserSession(string username, string token)
        {
            SettingsService.SetSetting(UsernameSettingKey, username);

            try
            {
                var vault = new PasswordVault();
                string vaultUser = VaultResourcePrefix + username;
                try
                {
                    var old = vault.Retrieve(AppInfoService.AppDataFolderName, vaultUser);
                    vault.Remove(old);
                }
                catch { }
                vault.Add(new PasswordCredential(AppInfoService.AppDataFolderName, vaultUser, token));
            }
            catch (Exception ex)
            {
                LogService.LogError("[ListenBrainz] Failed to save token to PasswordVault", ex);
            }

            _cachedSession = (username, token);
        }

        public void ClearUserSession()
        {
            string? username = SettingsService.GetSetting(UsernameSettingKey);
            if (!string.IsNullOrEmpty(username))
            {
                try
                {
                    var vault = new PasswordVault();
                    var cred = vault.Retrieve(AppInfoService.AppDataFolderName, VaultResourcePrefix + username);
                    vault.Remove(cred);
                }
                catch { }
            }

            try
            {
                Windows.Storage.ApplicationData.Current.LocalSettings.Values.Remove(UsernameSettingKey);
            }
            catch { }
            SettingsService.SetSetting(UsernameSettingKey, string.Empty);

            _submittedScrobbles.Clear();
            _cachedSession = null;
        }

        private static void InvalidateSession()
        {
            string? username = SettingsService.GetSetting(UsernameSettingKey);
            if (string.IsNullOrEmpty(username)) return;

            try
            {
                var vault = new PasswordVault();
                vault.Remove(vault.Retrieve(AppInfoService.AppDataFolderName, VaultResourcePrefix + username));
            }
            catch { }

            try
            {
                Windows.Storage.ApplicationData.Current.LocalSettings.Values.Remove(UsernameSettingKey);
            }
            catch { }
            SettingsService.SetSetting(UsernameSettingKey, string.Empty);

            _submittedScrobbles.Clear();
            _cachedSession = null;

            LogService.LogWarning("[ListenBrainz] Token is invalid or revoked. Re-authentication required.");
            SessionInvalidated?.Invoke(null, EventArgs.Empty);
        }

        public async Task<(bool Success, string? Username, string? ErrorMessage)> ValidateAndSaveTokenAsync(string token)
        {
            string cleanToken = token.Trim();
            if (string.IsNullOrWhiteSpace(cleanToken))
            {
                return (false, null, "User token cannot be empty.");
            }

            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, $"{BaseUrl}validate-token");
                request.Headers.Authorization = new AuthenticationHeaderValue("Token", cleanToken);

                using var response = await _httpClient.SendAsync(request);
                string json = await response.Content.ReadAsStringAsync();

                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;

                bool isValid = root.TryGetProperty("valid", out var validProp) && validProp.ValueKind == JsonValueKind.True;
                if (response.IsSuccessStatusCode && isValid && root.TryGetProperty("user_name", out var userProp))
                {
                    string? username = userProp.GetString();
                    if (!string.IsNullOrWhiteSpace(username))
                    {
                        SaveUserSession(username, cleanToken);
                        return (true, username, null);
                    }
                }

                string errorMsg = root.TryGetProperty("message", out var msgProp)
                    ? msgProp.GetString() ?? "Invalid user token."
                    : "Invalid user token.";
                return (false, null, errorMsg);
            }
            catch (Exception ex)
            {
                LogService.LogError("[ListenBrainz] Failed to validate token", ex);
                return (false, null, "Network error validating token. Please try again.");
            }
        }

        public async Task<bool> UpdateNowPlayingAsync(string track, string artist, string album = "")
        {
            var (_, token) = GetUserSession();
            if (string.IsNullOrEmpty(token)) return false;

            var body = new LbSubmitListensRequest
            {
                ListenType = "playing_now",
                Payload = new List<LbListenPayload>
                {
                    new()
                    {
                        TrackMetadata = new LbTrackMetadata
                        {
                            ArtistName = artist,
                            TrackName = track,
                            ReleaseName = string.IsNullOrWhiteSpace(album) ? null : album
                        }
                    }
                }
            };

            return await SendSubmitListensAsync(body, token);
        }

        public async Task<bool> ScrobbleTrackAsync(string track, string artist, string album = "", long? timestamp = null)
        {
            var (_, token) = GetUserSession();
            if (string.IsNullOrEmpty(token)) return false;

            string dedupeKey = $"{artist.Trim().ToLowerInvariant()}|{track.Trim().ToLowerInvariant()}";
            if (_submittedScrobbles.TryGetValue(dedupeKey, out var lastSubmissionTime))
            {
                if (DateTimeOffset.UtcNow - lastSubmissionTime < TimeSpan.FromSeconds(30))
                {
                    return true;
                }
            }

            long uts = timestamp ?? DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            var body = new LbSubmitListensRequest
            {
                ListenType = "single",
                Payload = new List<LbListenPayload>
                {
                    new()
                    {
                        ListenedAt = uts,
                        TrackMetadata = new LbTrackMetadata
                        {
                            ArtistName = artist,
                            TrackName = track,
                            ReleaseName = string.IsNullOrWhiteSpace(album) ? null : album
                        }
                    }
                }
            };

            bool success = await SendSubmitListensAsync(body, token);
            if (success)
            {
                _submittedScrobbles[dedupeKey] = DateTimeOffset.UtcNow;
                if (_submittedScrobbles.Count > 100)
                {
                    var cutoff = DateTimeOffset.UtcNow.AddHours(-24);
                    foreach (var kvp in _submittedScrobbles)
                    {
                        if (kvp.Value < cutoff)
                        {
                            _submittedScrobbles.TryRemove(kvp.Key, out _);
                        }
                    }
                }
            }

            return success;
        }

        public async Task<BatchScrobbleResult> ScrobbleBatchAsync(List<ScrobbleEntry> entries)
        {
            var (_, token) = GetUserSession();
            if (string.IsNullOrEmpty(token)) return BatchScrobbleResult.TransientError;
            if (entries.Count == 0) return BatchScrobbleResult.Success;

            var payloads = entries.Take(100).Select(e => new LbListenPayload
            {
                ListenedAt = e.Timestamp,
                TrackMetadata = new LbTrackMetadata
                {
                    ArtistName = e.Artist,
                    TrackName = e.Track,
                    ReleaseName = string.IsNullOrWhiteSpace(e.Album) ? null : e.Album
                }
            }).ToList();

            var body = new LbSubmitListensRequest
            {
                ListenType = "import",
                Payload = payloads
            };

            string jsonPayload = JsonSerializer.Serialize(body, AppJsonContext.Default.LbSubmitListensRequest);

            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, $"{BaseUrl}submit-listens");
                request.Headers.Authorization = new AuthenticationHeaderValue("Token", token);
                request.Content = new StringContent(jsonPayload, Encoding.UTF8, "application/json");

                using var response = await _httpClient.SendAsync(request);
                if (response.IsSuccessStatusCode)
                {
                    return BatchScrobbleResult.Success;
                }

                if (response.StatusCode == HttpStatusCode.Unauthorized)
                {
                    InvalidateSession();
                    return BatchScrobbleResult.TransientError;
                }

                if (response.StatusCode == HttpStatusCode.BadRequest)
                {
                    return BatchScrobbleResult.PermanentError;
                }

                return BatchScrobbleResult.TransientError;
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or TimeoutException)
            {
                LogService.LogError("[ListenBrainz] Batch submit failed due to network", ex);
                return BatchScrobbleResult.TransientError;
            }
        }

        private async Task<bool> SendSubmitListensAsync(LbSubmitListensRequest body, string token)
        {
            string jsonPayload = JsonSerializer.Serialize(body, AppJsonContext.Default.LbSubmitListensRequest);

            for (int attempt = 0; attempt < 2; attempt++)
            {
                try
                {
                    using var request = new HttpRequestMessage(HttpMethod.Post, $"{BaseUrl}submit-listens");
                    request.Headers.Authorization = new AuthenticationHeaderValue("Token", token);
                    request.Content = new StringContent(jsonPayload, Encoding.UTF8, "application/json");

                    using var response = await _httpClient.SendAsync(request);
                    if (response.IsSuccessStatusCode)
                    {
                        return true;
                    }

                    if (response.StatusCode == HttpStatusCode.Unauthorized)
                    {
                        InvalidateSession();
                        return false;
                    }

                    if (attempt == 0 && (int)response.StatusCode >= 500)
                    {
                        await Task.Delay(1500);
                        continue;
                    }

                    string err = await response.Content.ReadAsStringAsync();
                    LogService.LogError($"[ListenBrainz] submit-listens HTTP {(int)response.StatusCode}: {err}");
                    return false;
                }
                catch (Exception ex) when (attempt == 0 && ex is (HttpRequestException or TaskCanceledException or TimeoutException))
                {
                    await Task.Delay(1500);
                }
                catch (Exception ex)
                {
                    LogService.LogError("[ListenBrainz] submit-listens failed", ex);
                    return false;
                }
            }

            return false;
        }
    }
}
