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
using System.Threading;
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

    internal sealed class LbFeedbackRequest
    {
        [JsonPropertyName("recording_msid")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? RecordingMsid { get; set; }

        [JsonPropertyName("recording_mbid")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? RecordingMbid { get; set; }

        [JsonPropertyName("score")]
        public int Score { get; set; }
    }

    internal sealed class LbFeedbackLookupRequest
    {
        [JsonPropertyName("recording_msids")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public List<string>? RecordingMsids { get; set; }

        [JsonPropertyName("recording_mbids")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public List<string>? RecordingMbids { get; set; }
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
        private static readonly ConcurrentDictionary<string, (bool IsLoved, DateTime FetchedAt)> _remoteLoveCache = new(StringComparer.OrdinalIgnoreCase);
        private static (string? Username, string? Token)? _cachedSession;
        private static List<ScrobbleTrack>? _cachedRecentListens;
        private static int _cachedRecentListensRequestedCount;
        private static DateTime _lastListensFetchTime = DateTime.MinValue;
        private static string _lastListensFetchUsername = string.Empty;
        private static List<ScrobbleTrack>? _cachedSinceListens;
        private static long? _cachedSinceTimestamp;
        private static string _cachedSinceUsername = string.Empty;
        private static DateTime _lastSinceFetchTime = DateTime.MinValue;
        private static int? _cachedListenCount;
        private static string? _cachedListenCountUsername;
        private static DateTime _lastListenCountFetchTime = DateTime.MinValue;
        private static readonly TimeSpan CacheDuration = TimeSpan.FromSeconds(30);

        static ListenBrainzProvider()
        {
            var handler = new SocketsHttpHandler
            {
                PooledConnectionLifetime = TimeSpan.FromMinutes(2),
                PooledConnectionIdleTimeout = TimeSpan.FromSeconds(20),
                KeepAlivePingPolicy = HttpKeepAlivePingPolicy.Always,
                KeepAlivePingDelay = TimeSpan.FromSeconds(15),
                KeepAlivePingTimeout = TimeSpan.FromSeconds(5),
                ConnectTimeout = TimeSpan.FromSeconds(10),
                ConnectCallback = async (context, cancellationToken) =>
                {
                    IPAddress[] addresses;
                    try
                    {
                        addresses = await Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, System.Net.Sockets.AddressFamily.InterNetwork, cancellationToken).ConfigureAwait(false);
                        if (addresses.Length == 0)
                        {
                            addresses = await Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, System.Net.Sockets.AddressFamily.Unspecified, cancellationToken).ConfigureAwait(false);
                        }
                    }
                    catch
                    {
                        addresses = await Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, System.Net.Sockets.AddressFamily.Unspecified, cancellationToken).ConfigureAwait(false);
                    }

                    var socket = new System.Net.Sockets.Socket(System.Net.Sockets.SocketType.Stream, System.Net.Sockets.ProtocolType.Tcp)
                    {
                        NoDelay = true
                    };

                    try
                    {
                        await socket.ConnectAsync(addresses, context.DnsEndPoint.Port, cancellationToken).ConfigureAwait(false);
                        return new System.Net.Sockets.NetworkStream(socket, ownsSocket: true);
                    }
                    catch
                    {
                        socket.Dispose();
                        throw;
                    }
                }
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
            _remoteLoveCache.Clear();
            _cachedSession = null;
            _cachedRecentListens = null;
            _cachedRecentListensRequestedCount = 0;
            _lastListensFetchTime = DateTime.MinValue;
            _lastListensFetchUsername = string.Empty;
            _cachedSinceListens = null;
            _cachedSinceTimestamp = null;
            _cachedSinceUsername = string.Empty;
            _lastSinceFetchTime = DateTime.MinValue;
            _cachedListenCount = null;
            _cachedListenCountUsername = null;
            _lastListenCountFetchTime = DateTime.MinValue;
            _cachedRecentListens = null;
            _cachedRecentListensRequestedCount = 0;
            _lastListensFetchTime = DateTime.MinValue;
            _lastListensFetchUsername = string.Empty;
            _cachedSinceListens = null;
            _cachedSinceTimestamp = null;
            _cachedSinceUsername = string.Empty;
            _lastSinceFetchTime = DateTime.MinValue;
            _cachedListenCount = null;
            _cachedListenCountUsername = null;
            _lastListenCountFetchTime = DateTime.MinValue;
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
            _remoteLoveCache.Clear();
            _cachedSession = null;
            _cachedRecentListens = null;
            _cachedRecentListensRequestedCount = 0;
            _lastListensFetchTime = DateTime.MinValue;
            _lastListensFetchUsername = string.Empty;
            _cachedSinceListens = null;
            _cachedSinceTimestamp = null;
            _cachedSinceUsername = string.Empty;
            _lastSinceFetchTime = DateTime.MinValue;
            _cachedListenCount = null;
            _cachedListenCountUsername = null;
            _lastListenCountFetchTime = DateTime.MinValue;

            LogService.LogWarning("[ListenBrainz] Token is invalid or revoked. Re-authentication required.");
            SessionInvalidated?.Invoke(null, EventArgs.Empty);
        }

        public async Task<(bool Success, string? Username, string? ErrorMessage)> ValidateAndSaveTokenAsync(string token)
        {
            string cleanToken = token.Trim();
            if (string.IsNullOrWhiteSpace(cleanToken))
            {
                return (false, null, LocalizationService.GetString("Account_TokenEmpty"));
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
                    ? msgProp.GetString() ?? LocalizationService.GetString("Account_InvalidToken")
                    : LocalizationService.GetString("Account_InvalidToken");
                return (false, null, errorMsg);
            }
            catch (Exception ex)
            {
                LogService.LogError("[ListenBrainz] Failed to validate token", ex);
                return (false, null, LocalizationService.GetString("Account_TokenNetworkError"));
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
                _lastListensFetchTime = DateTime.MinValue;
                _lastSinceFetchTime = DateTime.MinValue;
                _lastListenCountFetchTime = DateTime.MinValue;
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
                    _lastListensFetchTime = DateTime.MinValue;
                    _lastListenCountFetchTime = DateTime.MinValue;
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
                    LogService.LogError($"[ListenBrainz] submit-listens HTTP {(int)response.StatusCode}: {LogService.SummarizeResponseBody(err, response.Content.Headers.ContentType?.MediaType)}");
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

        public async Task<int?> GetListenCountAsync(string username, bool forceRefresh = false)
        {
            if (string.IsNullOrWhiteSpace(username)) return null;

            if (!forceRefresh
                && _cachedListenCount.HasValue
                && string.Equals(_cachedListenCountUsername, username, StringComparison.OrdinalIgnoreCase)
                && (DateTime.Now - _lastListenCountFetchTime) < CacheDuration)
            {
                return _cachedListenCount;
            }

            try
            {
                string url = $"{BaseUrl}user/{Uri.EscapeDataString(username)}/listen-count";
                using var response = await _httpClient.GetAsync(url);
                if (response.IsSuccessStatusCode)
                {
                    string json = await response.Content.ReadAsStringAsync();
                    if (string.IsNullOrWhiteSpace(json) || json.AsSpan().TrimStart()[0] != '{')
                    {
                        LogService.LogWarning($"[ListenBrainz] listen-count returned non-JSON: {LogService.SummarizeResponseBody(json, response.Content.Headers.ContentType?.MediaType)}");
                    }
                    else
                    {
                        using var doc = JsonDocument.Parse(json);
                        if (doc.RootElement.TryGetProperty("payload", out var payload) &&
                            payload.TryGetProperty("count", out var countProp) &&
                            countProp.TryGetInt32(out int count))
                        {
                            _cachedListenCount = count;
                            _cachedListenCountUsername = username;
                            _lastListenCountFetchTime = DateTime.Now;
                            return count;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                if (ex is not (HttpRequestException or TaskCanceledException or TimeoutException))
                {
                    LogService.LogError("[ListenBrainz] Failed to fetch listen count", ex);
                }
            }

            return _cachedListenCountUsername == username ? _cachedListenCount : null;
        }

        public async Task<List<ScrobbleTrack>> GetRecentListensAsync(string username, int count = 50, long? minTimestamp = null, bool forceRefresh = false)
        {
            var (success, tracks) = await TryGetRecentListensAsync(username, count, minTimestamp, forceRefresh);
            if (success) return tracks;

            if (minTimestamp.HasValue
                && _cachedSinceListens != null
                && _cachedSinceTimestamp == minTimestamp.Value
                && string.Equals(_cachedSinceUsername, username, StringComparison.OrdinalIgnoreCase))
            {
                return new List<ScrobbleTrack>(_cachedSinceListens);
            }

            if (!minTimestamp.HasValue
                && _cachedRecentListens != null
                && string.Equals(_lastListensFetchUsername, username, StringComparison.OrdinalIgnoreCase))
            {
                return _cachedRecentListens.Take(count).ToList();
            }

            return tracks;
        }

        public async Task<(bool Success, List<ScrobbleTrack> Tracks)> TryGetRecentListensAsync(string username, int count = 50, long? minTimestamp = null, bool forceRefresh = false)
        {
            if (string.IsNullOrWhiteSpace(username)) return (false, new List<ScrobbleTrack>());

            if (!forceRefresh
                && minTimestamp.HasValue
                && _cachedSinceListens != null
                && _cachedSinceTimestamp == minTimestamp.Value
                && string.Equals(_cachedSinceUsername, username, StringComparison.OrdinalIgnoreCase)
                && (DateTime.Now - _lastSinceFetchTime) < CacheDuration)
            {
                return (true, new List<ScrobbleTrack>(_cachedSinceListens));
            }

            if (!forceRefresh
                && !minTimestamp.HasValue
                && _cachedRecentListens != null
                && _cachedRecentListensRequestedCount >= count
                && string.Equals(_lastListensFetchUsername, username, StringComparison.OrdinalIgnoreCase)
                && (DateTime.Now - _lastListensFetchTime) < CacheDuration)
            {
                return (true, _cachedRecentListens.Take(count).ToList());
            }

            var tracks = new List<ScrobbleTrack>();
            bool fetchOk = false;
            try
            {
                string url = $"{BaseUrl}user/{Uri.EscapeDataString(username)}/listens?count={count}";
                if (minTimestamp.HasValue)
                {
                    url += $"&min_ts={minTimestamp.Value}";
                }

                using var response = await _httpClient.GetAsync(url);
                if (response.IsSuccessStatusCode)
                {
                    string json = await response.Content.ReadAsStringAsync();
                    if (string.IsNullOrWhiteSpace(json) || json.AsSpan().TrimStart()[0] != '{')
                    {
                        LogService.LogWarning($"[ListenBrainz] listens returned non-JSON: {LogService.SummarizeResponseBody(json, response.Content.Headers.ContentType?.MediaType)}");
                    }
                    else
                    {
                        using var doc = JsonDocument.Parse(json);
                        if (doc.RootElement.TryGetProperty("payload", out var payload) &&
                            payload.TryGetProperty("listens", out var listens) &&
                            listens.ValueKind == JsonValueKind.Array)
                        {
                            fetchOk = true;
                            foreach (var item in listens.EnumerateArray())
                            {
                                if (!item.TryGetProperty("track_metadata", out var meta) || meta.ValueKind != JsonValueKind.Object)
                                    continue;

                                string trackName = meta.TryGetProperty("track_name", out var tn) ? tn.GetString() ?? string.Empty : string.Empty;
                                string artistName = meta.TryGetProperty("artist_name", out var an) ? an.GetString() ?? string.Empty : string.Empty;
                                string albumName = meta.TryGetProperty("release_name", out var rn) ? rn.GetString() ?? string.Empty : string.Empty;

                                if (string.IsNullOrWhiteSpace(trackName) && string.IsNullOrWhiteSpace(artistName))
                                    continue;

                                var track = new ScrobbleTrack
                                {
                                    Name = trackName,
                                    Artist = artistName,
                                    Album = albumName,
                                    IsLoved = LocalHistoryService.Instance.GetCachedLove(trackName, artistName)
                                };

                                if (item.TryGetProperty("listened_at", out var la) && la.TryGetInt64(out long uts))
                                {
                                    track.PlayedAt = DateTimeOffset.FromUnixTimeSeconds(uts);
                                }

                                if (item.TryGetProperty("recording_msid", out var msidProp))
                                {
                                    track.RecordingMsid = msidProp.GetString();
                                }

                                if (meta.TryGetProperty("mbid_mapping", out var mapping) &&
                                    mapping.ValueKind == JsonValueKind.Object &&
                                    mapping.TryGetProperty("recording_mbid", out var mbidProp))
                                {
                                    track.RecordingMbid = mbidProp.GetString();
                                }
                                else if (meta.TryGetProperty("additional_info", out var addInfo) &&
                                         addInfo.ValueKind == JsonValueKind.Object &&
                                         addInfo.TryGetProperty("recording_mbid", out var addMbidProp))
                                {
                                    track.RecordingMbid = addMbidProp.GetString();
                                }

                                tracks.Add(track);
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                if (ex is not (HttpRequestException or TaskCanceledException or TimeoutException))
                {
                    LogService.LogError("[ListenBrainz] Failed to fetch recent listens", ex);
                }
            }

            if (!fetchOk)
            {
                return (false, tracks);
            }

            if (tracks.Count > 0)
            {
                await SyncFeedbackForTracksAsync(username, tracks);
            }

            if (minTimestamp.HasValue)
            {
                _cachedSinceListens = tracks;
                _cachedSinceTimestamp = minTimestamp.Value;
                _cachedSinceUsername = username;
                _lastSinceFetchTime = DateTime.Now;
            }
            else if (tracks.Count > 0)
            {
                bool cacheExpired = (DateTime.Now - _lastListensFetchTime) >= CacheDuration;
                bool sameUser = string.Equals(_lastListensFetchUsername, username, StringComparison.OrdinalIgnoreCase);
                if (forceRefresh || _cachedRecentListens == null || !sameUser || cacheExpired || count >= _cachedRecentListensRequestedCount)
                {
                    _cachedRecentListens = tracks;
                    _cachedRecentListensRequestedCount = count;
                    _lastListensFetchTime = DateTime.Now;
                    _lastListensFetchUsername = username;
                }
            }

            return (true, tracks);
        }

        private static string CreateLoveCacheKey(string track, string artist) =>
            $"{artist.Trim().ToLowerInvariant()}|{track.Trim().ToLowerInvariant()}";

        private async Task SyncFeedbackForTracksAsync(string username, List<ScrobbleTrack> tracks)
        {
            var msids = tracks.Select(t => t.RecordingMsid).Where(m => !string.IsNullOrWhiteSpace(m)).Distinct(StringComparer.OrdinalIgnoreCase).Cast<string>().ToList();
            var mbids = tracks.Select(t => t.RecordingMbid).Where(m => !string.IsNullOrWhiteSpace(m)).Distinct(StringComparer.OrdinalIgnoreCase).Cast<string>().ToList();
            if (msids.Count == 0 && mbids.Count == 0) return;

            try
            {
                var lookupPayload = new LbFeedbackLookupRequest
                {
                    RecordingMsids = msids.Count > 0 ? msids : null,
                    RecordingMbids = mbids.Count > 0 ? mbids : null
                };

                string jsonPayload = JsonSerializer.Serialize(lookupPayload, AppJsonContext.Default.LbFeedbackLookupRequest);
                using var request = new HttpRequestMessage(HttpMethod.Post, $"{BaseUrl}feedback/user/{Uri.EscapeDataString(username)}/get-feedback-for-recordings");
                var (_, token) = GetUserSession();
                if (!string.IsNullOrEmpty(token))
                {
                    request.Headers.Authorization = new AuthenticationHeaderValue("Token", token);
                }
                request.Content = new StringContent(jsonPayload, Encoding.UTF8, "application/json");

                using var response = await _httpClient.SendAsync(request);
                if (!response.IsSuccessStatusCode) return;

                string json = await response.Content.ReadAsStringAsync();
                using var doc = JsonDocument.Parse(json);
                if (!doc.RootElement.TryGetProperty("feedback", out var feedbackArr) || feedbackArr.ValueKind != JsonValueKind.Array)
                    return;

                var lovedMbids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var lovedMsids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var unlovedMbids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var unlovedMsids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                foreach (var entry in feedbackArr.EnumerateArray())
                {
                    int score = entry.TryGetProperty("score", out var sProp) && sProp.TryGetInt32(out int s) ? s : 0;
                    string? mbid = entry.TryGetProperty("recording_mbid", out var mbProp) ? mbProp.GetString() : null;
                    string? msid = entry.TryGetProperty("recording_msid", out var msProp) ? msProp.GetString() : null;

                    if (score == 1)
                    {
                        if (!string.IsNullOrWhiteSpace(mbid)) lovedMbids.Add(mbid);
                        if (!string.IsNullOrWhiteSpace(msid)) lovedMsids.Add(msid);
                    }
                    else
                    {
                        if (!string.IsNullOrWhiteSpace(mbid)) unlovedMbids.Add(mbid);
                        if (!string.IsNullOrWhiteSpace(msid)) unlovedMsids.Add(msid);
                    }
                }

                foreach (var track in tracks)
                {
                    bool? remoteLoved = null;
                    if ((!string.IsNullOrWhiteSpace(track.RecordingMbid) && lovedMbids.Contains(track.RecordingMbid)) ||
                        (!string.IsNullOrWhiteSpace(track.RecordingMsid) && lovedMsids.Contains(track.RecordingMsid)))
                    {
                        remoteLoved = true;
                    }
                    else if ((!string.IsNullOrWhiteSpace(track.RecordingMbid) && unlovedMbids.Contains(track.RecordingMbid)) ||
                             (!string.IsNullOrWhiteSpace(track.RecordingMsid) && unlovedMsids.Contains(track.RecordingMsid)))
                    {
                        remoteLoved = false;
                    }

                    if (remoteLoved.HasValue)
                    {
                        track.IsLoved = remoteLoved.Value;
                        _remoteLoveCache[CreateLoveCacheKey(track.Name, track.Artist)] = (remoteLoved.Value, DateTime.UtcNow);
                        if (LocalHistoryService.Instance.GetCachedLove(track.Name, track.Artist) != remoteLoved.Value)
                        {
                            await LocalHistoryService.Instance.SetTrackLovedAsync(track.Name, track.Artist, remoteLoved.Value);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                if (ex is not (HttpRequestException or TaskCanceledException or TimeoutException))
                {
                    LogService.LogError("[ListenBrainz] Failed to sync feedback for listens", ex);
                }
            }
        }

        public async Task<bool?> IsTrackLovedRemoteAsync(string track, string artist)
        {
            if (string.IsNullOrWhiteSpace(track) || string.IsNullOrWhiteSpace(artist)) return null;

            var (username, token) = GetUserSession();
            if (string.IsNullOrEmpty(username)) return null;

            string cacheKey = CreateLoveCacheKey(track, artist);
            if (_remoteLoveCache.TryGetValue(cacheKey, out var cached) &&
                (DateTime.UtcNow - cached.FetchedAt) < TimeSpan.FromMinutes(2))
            {
                return cached.IsLoved;
            }

            string? mbid = null;
            string? msid = null;

            var recentMatch = _cachedRecentListens?.FirstOrDefault(t =>
                string.Equals(t.Name, track, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(t.Artist, artist, StringComparison.OrdinalIgnoreCase));

            if (recentMatch != null)
            {
                mbid = recentMatch.RecordingMbid;
                msid = recentMatch.RecordingMsid;
            }

            if (string.IsNullOrWhiteSpace(mbid))
            {
                mbid = await LookupRecordingMbidAsync(artist, track);
            }

            if (string.IsNullOrWhiteSpace(mbid) && string.IsNullOrWhiteSpace(msid))
            {
                return null;
            }

            try
            {
                var lookupPayload = new LbFeedbackLookupRequest
                {
                    RecordingMsids = !string.IsNullOrWhiteSpace(msid) ? new List<string> { msid } : null,
                    RecordingMbids = !string.IsNullOrWhiteSpace(mbid) ? new List<string> { mbid } : null
                };

                string jsonPayload = JsonSerializer.Serialize(lookupPayload, AppJsonContext.Default.LbFeedbackLookupRequest);
                using var request = new HttpRequestMessage(HttpMethod.Post, $"{BaseUrl}feedback/user/{Uri.EscapeDataString(username)}/get-feedback-for-recordings");
                if (!string.IsNullOrEmpty(token))
                {
                    request.Headers.Authorization = new AuthenticationHeaderValue("Token", token);
                }
                request.Content = new StringContent(jsonPayload, Encoding.UTF8, "application/json");

                using var response = await _httpClient.SendAsync(request);
                if (!response.IsSuccessStatusCode) return null;

                string json = await response.Content.ReadAsStringAsync();
                using var doc = JsonDocument.Parse(json);
                if (!doc.RootElement.TryGetProperty("feedback", out var feedbackArr) || feedbackArr.ValueKind != JsonValueKind.Array)
                    return null;

                bool? remoteLoved = null;
                foreach (var entry in feedbackArr.EnumerateArray())
                {
                    int score = entry.TryGetProperty("score", out var sProp) && sProp.TryGetInt32(out int s) ? s : 0;
                    if (score == 1)
                    {
                        remoteLoved = true;
                        break;
                    }
                    remoteLoved = false;
                }

                if (remoteLoved.HasValue)
                {
                    _remoteLoveCache[cacheKey] = (remoteLoved.Value, DateTime.UtcNow);
                    if (LocalHistoryService.Instance.GetCachedLove(track, artist) != remoteLoved.Value)
                    {
                        await LocalHistoryService.Instance.SetTrackLovedAsync(track, artist, remoteLoved.Value);
                    }
                }

                return remoteLoved;
            }
            catch (Exception ex)
            {
                if (ex is not (HttpRequestException or TaskCanceledException or TimeoutException))
                {
                    LogService.LogError("[ListenBrainz] Failed to check remote track love", ex);
                }
                return null;
            }
        }

        public async Task<string?> LookupRecordingMbidAsync(string artist, string track, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(artist) || string.IsNullOrWhiteSpace(track)) return null;

            try
            {
                string url = $"{BaseUrl}metadata/lookup/?artist_name={Uri.EscapeDataString(artist)}&recording_name={Uri.EscapeDataString(track)}";
                using var response = await _httpClient.GetAsync(url, cancellationToken);
                if (response.IsSuccessStatusCode)
                {
                    string json = await response.Content.ReadAsStringAsync(cancellationToken);
                    string? contentType = response.Content.Headers.ContentType?.MediaType;
                    if (string.IsNullOrWhiteSpace(json) || json.AsSpan().TrimStart()[0] != '{')
                    {
                        LogService.LogWarning($"[ListenBrainz] Metadata lookup returned non-JSON: {LogService.SummarizeResponseBody(json, contentType)}");
                        return null;
                    }
                    using var doc = JsonDocument.Parse(json);
                    if (doc.RootElement.TryGetProperty("recording_mbid", out var mbidProp))
                    {
                        return mbidProp.GetString();
                    }
                }
            }
            catch (Exception ex)
            {
                if (ex is not (HttpRequestException or TaskCanceledException or TimeoutException))
                {
                    LogService.LogError("[ListenBrainz] Metadata lookup failed", ex);
                }
            }
            return null;
        }

        public async Task<bool> SubmitFeedbackAsync(string track, string artist, bool isLoved, string? recordingMsid = null, string? recordingMbid = null)
        {
            var (username, token) = GetUserSession();
            if (string.IsNullOrEmpty(token)) return false;

            string? targetMbid = recordingMbid;
            string? targetMsid = recordingMsid;

            if (string.IsNullOrWhiteSpace(targetMbid) && string.IsNullOrWhiteSpace(targetMsid))
            {
                targetMbid = await LookupRecordingMbidAsync(artist, track);

                if (string.IsNullOrWhiteSpace(targetMbid))
                {
                    var recentMatch = _cachedRecentListens?.FirstOrDefault(t =>
                        string.Equals(t.Name, track, StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(t.Artist, artist, StringComparison.OrdinalIgnoreCase));

                    if (recentMatch == null && !string.IsNullOrEmpty(username))
                    {
                        var recent = await GetRecentListensAsync(username, count: 25, forceRefresh: true);
                        recentMatch = recent.FirstOrDefault(t =>
                            string.Equals(t.Name, track, StringComparison.OrdinalIgnoreCase) &&
                            string.Equals(t.Artist, artist, StringComparison.OrdinalIgnoreCase));
                    }

                    if (recentMatch != null)
                    {
                        targetMbid = recentMatch.RecordingMbid;
                        targetMsid = recentMatch.RecordingMsid;
                    }
                }
            }

            if (string.IsNullOrWhiteSpace(targetMbid) && string.IsNullOrWhiteSpace(targetMsid))
            {
                LogService.LogError($"[ListenBrainz] Feedback skipped: no MBID or MSID found for '{artist} - {track}'");
                return false;
            }

            var payload = new LbFeedbackRequest
            {
                RecordingMbid = string.IsNullOrWhiteSpace(targetMbid) ? null : targetMbid,
                RecordingMsid = string.IsNullOrWhiteSpace(targetMbid) ? targetMsid : null,
                Score = isLoved ? 1 : 0
            };

            string jsonPayload = JsonSerializer.Serialize(payload, AppJsonContext.Default.LbFeedbackRequest);

            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, $"{BaseUrl}feedback/recording-feedback");
                request.Headers.Authorization = new AuthenticationHeaderValue("Token", token);
                request.Content = new StringContent(jsonPayload, Encoding.UTF8, "application/json");

                using var response = await _httpClient.SendAsync(request);
                if (response.StatusCode == HttpStatusCode.Unauthorized)
                {
                    InvalidateSession();
                    return false;
                }
                if (!response.IsSuccessStatusCode)
                {
                    string errBody = await response.Content.ReadAsStringAsync();
                    LogService.LogError($"[ListenBrainz] Feedback submission failed ({(int)response.StatusCode}): {LogService.SummarizeResponseBody(errBody, response.Content.Headers.ContentType?.MediaType)}");
                    return false;
                }

                _remoteLoveCache[CreateLoveCacheKey(track, artist)] = (isLoved, DateTime.UtcNow);
                if (_cachedRecentListens != null)
                {
                    foreach (var cachedTrack in _cachedRecentListens)
                    {
                        if (string.Equals(cachedTrack.Name, track, StringComparison.OrdinalIgnoreCase) &&
                            string.Equals(cachedTrack.Artist, artist, StringComparison.OrdinalIgnoreCase))
                        {
                            cachedTrack.IsLoved = isLoved;
                        }
                    }
                }
                return true;
            }
            catch (Exception ex)
            {
                LogService.LogError("[ListenBrainz] Feedback submission failed", ex);
                return false;
            }
        }

        public async Task<DailyVibeResult> GetDailyVibeForRecordingsAsync(IEnumerable<string> recordingMbids, CancellationToken cancellationToken = default)
        {
            var mbidWeights = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var rawMbid in recordingMbids)
            {
                if (string.IsNullOrWhiteSpace(rawMbid)) continue;
                string mbid = rawMbid.Trim();
                mbidWeights[mbid] = mbidWeights.TryGetValue(mbid, out int existing) ? existing + 1 : 1;
            }

            if (mbidWeights.Count == 0) return new DailyVibeResult(DailyVibeKind.None);

            var topMbids = mbidWeights
                .OrderByDescending(kv => kv.Value)
                .Take(25)
                .Select(kv => kv.Key)
                .ToList();

            var ignoredTags = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "seen live", "favourites", "favorites", "spotify", "american", "british",
                "male vocalists", "female vocalists", "albums i own", "check out",
                "under 2000 listeners", "awesome", "love", "beautiful", "my favorite",
                "favorite", "all", "music"
            };

            var primaryGenreCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

            try
            {
                string mbidList = string.Join(",", topMbids);
                string url = $"{BaseUrl}metadata/recording/?recording_mbids={Uri.EscapeDataString(mbidList)}&inc=tag";
                using var response = await _httpClient.GetAsync(url, cancellationToken);
                if (!response.IsSuccessStatusCode) return new DailyVibeResult(DailyVibeKind.None);

                string json = await response.Content.ReadAsStringAsync(cancellationToken);
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.ValueKind != JsonValueKind.Object) return new DailyVibeResult(DailyVibeKind.None);

                foreach (var entry in doc.RootElement.EnumerateObject())
                {
                    if (!entry.Value.TryGetProperty("tag", out var tagObj) || tagObj.ValueKind != JsonValueKind.Object)
                        continue;

                    var recordingTags = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

                    void CollectTags(string sectionName, int weight)
                    {
                        if (!tagObj.TryGetProperty(sectionName, out var arr) || arr.ValueKind != JsonValueKind.Array)
                            return;

                        foreach (var tagEl in arr.EnumerateArray())
                        {
                            if (!tagEl.TryGetProperty("tag", out var nameProp)) continue;
                            string name = nameProp.GetString()?.Trim() ?? string.Empty;
                            if (string.IsNullOrWhiteSpace(name) || ignoredTags.Contains(name)) continue;

                            int count = tagEl.TryGetProperty("count", out var cntProp) && cntProp.TryGetInt32(out int c) ? Math.Max(1, c) : 1;
                            recordingTags[name] = recordingTags.TryGetValue(name, out int existing) ? existing + (count * weight) : (count * weight);
                        }
                    }

                    CollectTags("recording", 2);
                    CollectTags("artist", 1);

                    var primaryTag = recordingTags.OrderByDescending(kv => kv.Value).FirstOrDefault();
                    if (!string.IsNullOrEmpty(primaryTag.Key))
                    {
                        int playWeight = mbidWeights.TryGetValue(entry.Name, out int w) ? w : 1;
                        primaryGenreCounts[primaryTag.Key] = primaryGenreCounts.TryGetValue(primaryTag.Key, out int cur)
                            ? cur + playWeight
                            : playWeight;
                    }
                }

                return ClassifyVibeFromGenreCounts(primaryGenreCounts);
            }
            catch (Exception ex)
            {
                if (ex is not (HttpRequestException or TaskCanceledException or TimeoutException))
                {
                    LogService.LogError("[ListenBrainz] Failed to fetch recording tags", ex);
                }
            }

            return new DailyVibeResult(DailyVibeKind.None);
        }

        public static DailyVibeResult ClassifyVibeFromGenreCounts(IReadOnlyDictionary<string, int> primaryGenreCounts)
        {
            if (primaryGenreCounts.Count == 0)
            {
                return new DailyVibeResult(DailyVibeKind.None);
            }

            var ordered = primaryGenreCounts.OrderByDescending(kv => kv.Value).ToList();
            int totalPlays = ordered.Sum(kv => kv.Value);
            var top = ordered[0];

            if ((ordered.Count >= 3 && (double)top.Value / totalPlays < 0.5)
                || (ordered.Count == 2 && totalPlays == 2))
            {
                return new DailyVibeResult(DailyVibeKind.Eclectic);
            }

            return new DailyVibeResult(DailyVibeKind.DominantGenre, FormatGenreTag(top.Key));
        }

        public static string FormatGenreTag(string rawTag)
        {
            string trimmed = rawTag.Trim();
            if (trimmed.Length <= 4 && trimmed.All(c => !char.IsLetter(c) || char.IsUpper(c)))
            {
                return trimmed;
            }
            return System.Globalization.CultureInfo.CurrentCulture.TextInfo.ToTitleCase(trimmed);
        }
    }
}
