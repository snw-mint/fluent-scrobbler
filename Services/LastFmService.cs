using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Windows.Security.Credentials;
using FluentScrobbler.Models;

namespace FluentScrobbler.Services
{
    public enum BatchScrobbleResult
    {
        Success,
        TransientError,
        PermanentError
    }

    public class LastFmService : IScrobbleProvider
    {
        public string Name => "Last.fm";
        public static event EventHandler? SessionInvalidated;

        private const string BaseUrl = "https://ws.audioscrobbler.com/2.0/";

        private string ApiKey => AppSecrets.ApiKey;
        private string ApiSecret => AppSecrets.ApiSecret;

        private static readonly HttpClient _httpClient;
        private static readonly ConcurrentDictionary<string, DateTimeOffset> _lastFmSubmittedScrobbles = new(StringComparer.OrdinalIgnoreCase);
        private static readonly ConcurrentDictionary<string, string?> _artistPrimaryTagCache = new(StringComparer.OrdinalIgnoreCase);
        private static readonly HashSet<string> _ignoredArtistTags = new(StringComparer.OrdinalIgnoreCase)
        {
            "seen live", "favourites", "favorites", "spotify", "american", "british",
            "male vocalists", "female vocalists", "albums i own", "check out",
            "under 2000 listeners", "awesome", "love", "beautiful", "my favorite",
            "favorite", "all", "music"
        };
        private static (string? Username, string? SessionKey)? _cachedSession;

        static LastFmService()
        {
            var h = new SocketsHttpHandler
            {
                PooledConnectionLifetime = TimeSpan.FromMinutes(2),
                PooledConnectionIdleTimeout = TimeSpan.FromSeconds(20),
                KeepAlivePingPolicy = HttpKeepAlivePingPolicy.Always,
                KeepAlivePingDelay = TimeSpan.FromSeconds(15),
                KeepAlivePingTimeout = TimeSpan.FromSeconds(5),
                ConnectTimeout = TimeSpan.FromSeconds(10),
                ConnectCallback = async (context, cancellationToken) =>
                {
                    System.Net.IPAddress[] addresses;
                    try
                    {
                        addresses = await System.Net.Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, System.Net.Sockets.AddressFamily.InterNetwork, cancellationToken).ConfigureAwait(false);
                        if (addresses.Length == 0)
                        {
                            addresses = await System.Net.Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, System.Net.Sockets.AddressFamily.Unspecified, cancellationToken).ConfigureAwait(false);
                        }
                    }
                    catch
                    {
                        addresses = await System.Net.Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, System.Net.Sockets.AddressFamily.Unspecified, cancellationToken).ConfigureAwait(false);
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
            _httpClient = new HttpClient(h)
            {
                Timeout = TimeSpan.FromSeconds(20)
            };
            _httpClient.DefaultRequestHeaders.Add("User-Agent", $"FluentScrobbler-WindowsApp/{AppInfoService.Version}");
        }

        public LastFmService()
        {
        }

        private static string? GetSetting(string key)
        {
            return SettingsService.GetSetting(key);
        }

        private static void SetSetting(string key, string value)
        {
            SettingsService.SetSetting(key, value);
        }

        private static void RemoveSetting(string key)
        {
            try
            {
                var localSettings = Windows.Storage.ApplicationData.Current.LocalSettings;
                localSettings.Values.Remove(key);
            }
            catch
            {
            }
            SettingsService.SetSetting(key, string.Empty);
        }

        private string GenerateApiSignature(Dictionary<string, string> parameters, string apiSecret)
        {
            var sortedParams = parameters.OrderBy(p => p.Key, StringComparer.Ordinal);
            var builder = new StringBuilder();

            foreach (var kvp in sortedParams)
            {
                builder.Append(kvp.Key);
                builder.Append(kvp.Value);
            }

            builder.Append(apiSecret);

            byte[] inputBytes = Encoding.UTF8.GetBytes(builder.ToString());
            return Convert.ToHexStringLower(MD5.HashData(inputBytes));
        }

        public bool IsLoggedIn()
        {
            if (string.IsNullOrWhiteSpace(ApiKey) || ApiKey == "YOUR_API_KEY_HERE") return false;
            var (_, sessionKey) = GetUserSession();
            return !string.IsNullOrEmpty(sessionKey);
        }

        public (string? Username, string? SessionKey) GetUserSession()
        {
            if (_cachedSession.HasValue && !string.IsNullOrEmpty(_cachedSession.Value.SessionKey))
            {
                return _cachedSession.Value;
            }

            string? username = GetSetting("LastFmUsername");
            if (string.IsNullOrEmpty(username))
            {
                _cachedSession = null;
                return (null, null);
            }

            try
            {
                var vault = new PasswordVault();
                var cred = vault.Retrieve(AppInfoService.AppDataFolderName, username);
                cred.RetrievePassword();
                if (!string.IsNullOrEmpty(cred.Password))
                {
                    _cachedSession = (username, cred.Password);
                    return _cachedSession.Value;
                }
            }
            catch
            {
                string? oldSessionKey = GetSetting("LastFmSessionKey");
                if (!string.IsNullOrEmpty(oldSessionKey))
                {
                    SaveUserSession(username, oldSessionKey);
                    RemoveSetting("LastFmSessionKey");
                    _cachedSession = (username, oldSessionKey);
                    return _cachedSession.Value;
                }
            }

            return (username, null);
        }

        public void SaveUserSession(string username, string sessionKey)
        {
            SetSetting("LastFmUsername", username);

            try
            {
                var vault = new PasswordVault();
                vault.Add(new PasswordCredential(AppInfoService.AppDataFolderName, username, sessionKey));
            }
            catch (Exception ex)
            {
                LogService.LogError("[Auth Error] Failed to save credentials to PasswordVault", ex);
            }

            RemoveSetting("LastFmSessionKey");
            _cachedSession = (username, sessionKey);
        }

        public void ClearUserSession()
        {
            string? username = GetSetting("LastFmUsername");
            if (!string.IsNullOrEmpty(username))
            {
                try
                {
                    var vault = new PasswordVault();
                    var cred = vault.Retrieve(AppInfoService.AppDataFolderName, username);
                    vault.Remove(cred);
                }
                catch { }
            }

            RemoveSetting("LastFmUsername");
            RemoveSetting("LastFmSessionKey");

            _lastFmSubmittedScrobbles.Clear();
            _cachedSession = null;

            _ = OfflineCacheService.Instance.ClearCacheAsync();
        }

        private static void InvalidateSession()
        {
            string? username = GetSetting("LastFmUsername");
            if (string.IsNullOrEmpty(username)) return;

            try
            {
                var vault = new PasswordVault();
                vault.Remove(vault.Retrieve(AppInfoService.AppDataFolderName, username));
            }
            catch { }

            RemoveSetting("LastFmUsername");
            RemoveSetting("LastFmSessionKey");
            _lastFmSubmittedScrobbles.Clear();
            _cachedSession = null;

            LogService.LogWarning("[Auth Warning] Last.fm session is invalid (error 9). Re-authentication required.");
            SessionInvalidated?.Invoke(null, EventArgs.Empty);
        }

        private static bool TryParseResult(string json, out int accepted, out int errorCode)
        {
            accepted = 0;
            errorCode = 0;
            try
            {
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object)
                {
                    errorCode = -1;
                    return false;
                }

                if (root.TryGetProperty("error", out var err))
                {
                    errorCode = err.ValueKind == JsonValueKind.Number && err.TryGetInt32(out var code) ? code : -1;
                    return false;
                }

                if (root.TryGetProperty("scrobbles", out var s) &&
                    s.TryGetProperty("@attr", out var a) &&
                    a.TryGetProperty("accepted", out var acc))
                {
                    accepted = acc.ValueKind == JsonValueKind.Number
                        ? acc.GetInt32()
                        : int.TryParse(acc.GetString(), out var n) ? n : 0;
                }
                return true;
            }
            catch (JsonException)
            {
                errorCode = -1;
                return false;
            }
        }

        public async Task<string?> RequestAuthTokenAsync()
        {
            try
            {
                string url = $"{BaseUrl}?method=auth.getToken&api_key={ApiKey}&format=json";
                using var response = await _httpClient.GetAsync(url);

                if (response.IsSuccessStatusCode)
                {
                    string json = await response.Content.ReadAsStringAsync();
                    using var doc = JsonDocument.Parse(json);

                    if (doc.RootElement.TryGetProperty("token", out var tokenElement))
                    {
                        return tokenElement.GetString();
                    }
                }
                else
                {
                    LogService.LogError($"[Auth Error] auth.getToken failed: HTTP {(int)response.StatusCode} - {response.ReasonPhrase}");
                }
            }
            catch (Exception ex)
            {
                LogService.LogError("[Auth Error] Failed to request auth token", ex);
            }

            return null;
        }

        public Task OpenAuthPageInBrowserAsync(string? token = null)
        {
            string authUrl = string.IsNullOrEmpty(token)
                ? $"https://www.last.fm/api/auth/?api_key={ApiKey}"
                : $"https://www.last.fm/api/auth/?api_key={ApiKey}&token={token}";

            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = authUrl,
                    UseShellExecute = true
                });
            }
            catch (Exception)
            {
                try
                {
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                    {
                        FileName = "cmd",
                        Arguments = $"/c start \"\" \"{authUrl.Replace("&", "^&")}\"",
                        UseShellExecute = false,
                        CreateNoWindow = true
                    });
                }
                catch (Exception cmdEx)
                {
                    LogService.LogError("[Auth Error] Failed to open auth URL in browser", cmdEx);
                }
            }

            return Task.CompletedTask;
        }

        public async Task<string?> FetchSessionKeyAsync(string token)
        {
            try
            {
                var paramsForSig = new Dictionary<string, string>
                {
                    { "api_key", ApiKey },
                    { "method", "auth.getSession" },
                    { "token", token }
                };

                string apiSig = GenerateApiSignature(paramsForSig, ApiSecret);

                string url = $"{BaseUrl}?method=auth.getSession&api_key={ApiKey}&token={token}&api_sig={apiSig}&format=json";
                using var response = await _httpClient.GetAsync(url);
                string json = await response.Content.ReadAsStringAsync();

                if (response.IsSuccessStatusCode)
                {
                    try
                    {
                        using var doc = JsonDocument.Parse(json);
                        if (doc.RootElement.TryGetProperty("session", out var session))
                        {
                            string sessionKey = session.GetProperty("key").GetString()!;
                            string username = session.GetProperty("name").GetString()!;

                            SaveUserSession(username, sessionKey);
                            return sessionKey;
                        }
                    }
                    catch { }
                }

                try
                {
                    using var doc = JsonDocument.Parse(json);
                    if (doc.RootElement.TryGetProperty("error", out var errElement) && errElement.TryGetInt32(out int errCode))
                    {
                        if (errCode == 14) return null;
                    }
                }
                catch { }

                LogService.LogError($"[Auth Error] auth.getSession failed: HTTP {(int)response.StatusCode} - {LogService.SummarizeResponseBody(json, response.Content.Headers.ContentType?.MediaType)}");
            }
            catch (Exception ex)
            {
                LogService.LogError("[Auth Error] Exception fetching session key", ex);
            }

            return null;
        }

        public async Task<bool> UpdateNowPlayingAsync(string track, string artist, string album = "")
        {
            var (_, sessionKey) = GetUserSession();
            if (string.IsNullOrEmpty(sessionKey))
            {
                LogService.LogWarning("[Auth Warning] UpdateNowPlaying cancelled: No active session.");
                return false;
            }

            var parameters = new Dictionary<string, string>
            {
                { "api_key", ApiKey },
                { "artist", artist },
                { "method", "track.updateNowPlaying" },
                { "sk", sessionKey },
                { "track", track }
            };

            if (!string.IsNullOrWhiteSpace(album))
            {
                parameters["album"] = album;
            }

            string apiSig = GenerateApiSignature(parameters, ApiSecret);
            parameters["api_sig"] = apiSig;
            parameters["format"] = "json";

            for (int attempt = 0; attempt < 2; attempt++)
            {
                try
                {
                    using var content = new FormUrlEncodedContent(parameters);
                    using var response = await _httpClient.PostAsync(BaseUrl, content);

                    if (response.IsSuccessStatusCode)
                    {
                        string json = await response.Content.ReadAsStringAsync();
                        bool success = TryParseResult(json, out _, out int errorCode);
                        if (errorCode is 9 or 10 or 26)
                        {
                            InvalidateSession();
                            return false;
                        }
                        if (!success)
                        {
                            LogService.LogError($"[API Error] track.updateNowPlaying returned error response: {LogService.SummarizeResponseBody(json, response.Content.Headers.ContentType?.MediaType)}");
                        }
                        return success;
                    }

                    if (attempt == 0 && (int)response.StatusCode >= 500)
                    {
                        await Task.Delay(1500);
                        continue;
                    }

                    LogService.LogError($"[API Error] track.updateNowPlaying HTTP {(int)response.StatusCode} - {response.ReasonPhrase}");
                    return false;
                }
                catch (Exception ex)
                {
                    if (attempt == 0 && ex is (HttpRequestException or TaskCanceledException or TimeoutException))
                    {
                        await Task.Delay(1500);
                        continue;
                    }
                    LogService.LogError("[API Error] Exception updating Now Playing", ex);
                    return false;
                }
            }
            return false;
        }

        public async Task<bool> ScrobbleTrackAsync(string track, string artist, string album = "", long? timestamp = null)
        {
            var (_, sessionKey) = GetUserSession();
            if (string.IsNullOrEmpty(sessionKey))
            {
                LogService.LogWarning("[Auth Warning] ScrobbleTrack cancelled: No active session.");
                return false;
            }

            string dedupeKey = $"{artist.Trim().ToLowerInvariant()}|{track.Trim().ToLowerInvariant()}";
            if (_lastFmSubmittedScrobbles.TryGetValue(dedupeKey, out var lastSubmissionTime))
            {
                if (DateTimeOffset.UtcNow - lastSubmissionTime < TimeSpan.FromSeconds(30))
                {
                    return true;
                }
            }

            long uts = timestamp ?? DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            var parameters = new Dictionary<string, string>
            {
                { "api_key", ApiKey },
                { "artist", artist },
                { "method", "track.scrobble" },
                { "sk", sessionKey },
                { "timestamp", uts.ToString() },
                { "track", track }
            };

            if (!string.IsNullOrWhiteSpace(album))
            {
                parameters["album"] = album;
            }

            string apiSig = GenerateApiSignature(parameters, ApiSecret);
            parameters["api_sig"] = apiSig;
            parameters["format"] = "json";

            for (int attempt = 0; attempt < 2; attempt++)
            {
                try
                {
                    using var content = new FormUrlEncodedContent(parameters);
                    using var response = await _httpClient.PostAsync(BaseUrl, content);

                    string json = await response.Content.ReadAsStringAsync();
                    bool parsed = TryParseResult(json, out int accepted, out int errorCode);

                    if (parsed && response.IsSuccessStatusCode)
                    {
                        if (accepted == 0)
                        {
                            LogService.LogWarning($"[API Warning] track.scrobble ignored by Last.fm: {LogService.SummarizeResponseBody(json, response.Content.Headers.ContentType?.MediaType)}");
                            return true;
                        }

                        _lastFmSubmittedScrobbles[dedupeKey] = DateTimeOffset.UtcNow;
                        if (_lastFmSubmittedScrobbles.Count > 100)
                        {
                            var cutoff = DateTimeOffset.UtcNow.AddHours(-24);
                            foreach (var kvp in _lastFmSubmittedScrobbles)
                            {
                                if (kvp.Value < cutoff)
                                {
                                    _lastFmSubmittedScrobbles.TryRemove(kvp.Key, out _);
                                }
                            }
                        }
                        return true;
                    }

                    if (errorCode is 9 or 10 or 26)
                    {
                        InvalidateSession();
                        return false;
                    }

                    if (attempt == 0 && (errorCode == 11 || errorCode == 16 || (int)response.StatusCode >= 500))
                    {
                        await Task.Delay(1500);
                        continue;
                    }

                    LogService.LogError($"[API Error] track.scrobble HTTP {(int)response.StatusCode} - {response.ReasonPhrase}: {LogService.SummarizeResponseBody(json, response.Content.Headers.ContentType?.MediaType)}");
                    if (!response.IsSuccessStatusCode && errorCode == 0)
                    {
                        throw new HttpRequestException($"HTTP Error {(int)response.StatusCode}");
                    }
                    return false;
                }
                catch (Exception ex) when (attempt == 0 && ex is (HttpRequestException or TaskCanceledException or TimeoutException))
                {
                    await Task.Delay(1500);
                }
            }
            return false;
        }

        public async Task<BatchScrobbleResult> ScrobbleBatchAsync(List<ScrobbleEntry> entries)
        {
            var (_, sessionKey) = GetUserSession();
            if (string.IsNullOrEmpty(sessionKey))
            {
                return BatchScrobbleResult.TransientError;
            }

            if (entries.Count == 0) return BatchScrobbleResult.Success;
            if (entries.Count > 50) entries = entries.Take(50).ToList();

            var parameters = new Dictionary<string, string>
            {
                { "api_key", ApiKey },
                { "method", "track.scrobble" },
                { "sk", sessionKey }
            };

            for (int i = 0; i < entries.Count; i++)
            {
                parameters[$"artist[{i}]"] = entries[i].Artist;
                parameters[$"track[{i}]"] = entries[i].Track;
                parameters[$"timestamp[{i}]"] = entries[i].Timestamp.ToString();

                if (!string.IsNullOrWhiteSpace(entries[i].Album))
                {
                    parameters[$"album[{i}]"] = entries[i].Album;
                }
            }

            try
            {
                string apiSig = GenerateApiSignature(parameters, ApiSecret);
                parameters["api_sig"] = apiSig;
                parameters["format"] = "json";

                var content = new FormUrlEncodedContent(parameters);
                using var response = await _httpClient.PostAsync(BaseUrl, content);

                string json = await response.Content.ReadAsStringAsync();
                bool parsed = TryParseResult(json, out int accepted, out int errorCode);

                if (parsed && response.IsSuccessStatusCode)
                {
                    if (accepted < entries.Count)
                    {
                        LogService.LogWarning($"[API Warning] track.scrobble batch: {accepted}/{entries.Count} accepted, rest ignored by Last.fm: {LogService.SummarizeResponseBody(json, response.Content.Headers.ContentType?.MediaType)}");
                    }
                    return BatchScrobbleResult.Success;
                }

                if (errorCode is 9 or 10 or 26)
                {
                    InvalidateSession();
                    return BatchScrobbleResult.TransientError;
                }

                LogService.LogError($"[API Error] track.scrobble batch HTTP {(int)response.StatusCode} - {response.ReasonPhrase}: {LogService.SummarizeResponseBody(json, response.Content.Headers.ContentType?.MediaType)}");

                if (errorCode == 11 || errorCode == 16 || errorCode == 29 || ((int)response.StatusCode >= 500 && (int)response.StatusCode <= 599))
                {
                    return BatchScrobbleResult.TransientError;
                }

                if (errorCode > 0 || response.StatusCode == System.Net.HttpStatusCode.BadRequest)
                {
                    return BatchScrobbleResult.PermanentError;
                }

                return BatchScrobbleResult.TransientError;
            }
            catch (Exception ex) when (ex is HttpRequestException || ex is TaskCanceledException || ex is TimeoutException)
            {
                LogService.LogError("[Network Error] Batch scrobble failed due to network.", ex);
                return BatchScrobbleResult.TransientError;
            }
        }
        public async Task<string?> GetArtistPrimaryTagAsync(string artist, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(artist)) return null;
            if (string.IsNullOrWhiteSpace(ApiKey) || ApiKey == "YOUR_API_KEY_HERE") return null;

            string key = artist.Trim();
            if (_artistPrimaryTagCache.TryGetValue(key, out var cachedTag))
            {
                return cachedTag;
            }

            try
            {
                string url = $"{BaseUrl}?method=artist.getTopTags&artist={Uri.EscapeDataString(key)}&autocorrect=1&api_key={Uri.EscapeDataString(ApiKey)}&format=json";
                using var response = await _httpClient.GetAsync(url, cancellationToken);
                if (!response.IsSuccessStatusCode) return null;

                string json = await response.Content.ReadAsStringAsync(cancellationToken);
                if (string.IsNullOrWhiteSpace(json) || json.AsSpan().TrimStart()[0] != '{') return null;

                using var doc = JsonDocument.Parse(json);
                if (!doc.RootElement.TryGetProperty("toptags", out var topTags) ||
                    !topTags.TryGetProperty("tag", out var tagArr) ||
                    tagArr.ValueKind != JsonValueKind.Array)
                {
                    CacheArtistTag(key, null);
                    return null;
                }

                foreach (var tagEl in tagArr.EnumerateArray())
                {
                    if (!tagEl.TryGetProperty("name", out var nameProp)) continue;
                    string name = nameProp.GetString()?.Trim() ?? string.Empty;
                    if (string.IsNullOrWhiteSpace(name)) continue;
                    if (_ignoredArtistTags.Contains(name)) continue;
                    if (string.Equals(name, key, StringComparison.OrdinalIgnoreCase)) continue;

                    CacheArtistTag(key, name);
                    return name;
                }

                CacheArtistTag(key, null);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or TimeoutException)
            {
            }
            catch (Exception ex)
            {
                LogService.LogError("[Last.fm] Failed to fetch artist tags", ex);
            }

            return null;
        }

        private static void CacheArtistTag(string artistKey, string? tag)
        {
            if (_artistPrimaryTagCache.Count >= 200)
            {
                _artistPrimaryTagCache.Clear();
            }
            _artistPrimaryTagCache[artistKey] = tag;
        }
    }
}
