using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Windows.Security.Credentials;
using FluentScrobbler.Models;

namespace FluentScrobbler.Services
{
    public class LibreFmService : IScrobbleProvider
    {
        public string Name => "Libre.fm";
        public static event EventHandler? SessionInvalidated;

        private const string BaseUrl = "https://libre.fm/2.0/";
        private const string UsernameSettingKey = "LibreFmUsername";
        private const string VaultResourcePrefix = "LibreFm:";

        private string ApiKey => AppSecrets.LibreFmApiKey;
        private string ApiSecret => AppSecrets.LibreFmApiSecret;

        private static readonly HttpClient _httpClient;
        private static readonly ConcurrentDictionary<string, DateTimeOffset> _submittedScrobbles = new(StringComparer.OrdinalIgnoreCase);
        private static (string? Username, string? SessionKey)? _cachedSession;
        private static List<ScrobbleTrack>? _cachedRecentTracks;
        private static int _cachedRecentTracksRequestedCount;
        private static DateTime _lastRecentFetchTime = DateTime.MinValue;
        private static string _lastRecentFetchUsername = string.Empty;
        private static List<ScrobbleTrack>? _cachedSinceTracks;
        private static long? _cachedSinceTimestamp;
        private static string _cachedSinceUsername = string.Empty;
        private static DateTime _lastSinceFetchTime = DateTime.MinValue;
        private static int? _cachedScrobbleCount;
        private static string? _cachedScrobbleCountUsername;
        private static DateTime _lastScrobbleCountFetchTime = DateTime.MinValue;
        private static readonly TimeSpan CacheDuration = TimeSpan.FromSeconds(30);

        static LibreFmService()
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

        private static string GenerateApiSignature(Dictionary<string, string> parameters, string apiSecret)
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
            if (string.IsNullOrWhiteSpace(ApiKey) || ApiKey == "YOUR_LIBREFM_API_KEY_HERE") return false;
            var (_, sessionKey) = GetUserSession();
            return !string.IsNullOrEmpty(sessionKey);
        }

        public (string? Username, string? SessionKey) GetUserSession()
        {
            if (_cachedSession.HasValue && !string.IsNullOrEmpty(_cachedSession.Value.SessionKey))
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

        public void SaveUserSession(string username, string sessionKey)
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
                vault.Add(new PasswordCredential(AppInfoService.AppDataFolderName, vaultUser, sessionKey));
            }
            catch (Exception ex)
            {
                LogService.LogError("[Libre.fm] Failed to save session to PasswordVault", ex);
            }

            _cachedSession = (username, sessionKey);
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
            _cachedRecentTracks = null;
            _cachedRecentTracksRequestedCount = 0;
            _lastRecentFetchTime = DateTime.MinValue;
            _lastRecentFetchUsername = string.Empty;
            _cachedSinceTracks = null;
            _cachedSinceTimestamp = null;
            _cachedSinceUsername = string.Empty;
            _lastSinceFetchTime = DateTime.MinValue;
            _cachedScrobbleCount = null;
            _cachedScrobbleCountUsername = null;
            _lastScrobbleCountFetchTime = DateTime.MinValue;
            _cachedRecentTracks = null;
            _cachedRecentTracksRequestedCount = 0;
            _lastRecentFetchTime = DateTime.MinValue;
            _lastRecentFetchUsername = string.Empty;
            _cachedSinceTracks = null;
            _cachedSinceTimestamp = null;
            _cachedSinceUsername = string.Empty;
            _lastSinceFetchTime = DateTime.MinValue;
            _cachedScrobbleCount = null;
            _cachedScrobbleCountUsername = null;
            _lastScrobbleCountFetchTime = DateTime.MinValue;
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
            _cachedRecentTracks = null;
            _cachedRecentTracksRequestedCount = 0;
            _lastRecentFetchTime = DateTime.MinValue;
            _lastRecentFetchUsername = string.Empty;
            _cachedSinceTracks = null;
            _cachedSinceTimestamp = null;
            _cachedSinceUsername = string.Empty;
            _lastSinceFetchTime = DateTime.MinValue;
            _cachedScrobbleCount = null;
            _cachedScrobbleCountUsername = null;
            _lastScrobbleCountFetchTime = DateTime.MinValue;

            LogService.LogWarning("[Libre.fm] Session is invalid. Re-authentication required.");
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
            if (string.IsNullOrWhiteSpace(ApiKey) || ApiKey == "YOUR_LIBREFM_API_KEY_HERE") return null;

            try
            {
                string url = $"{BaseUrl}?method=auth.getToken&api_key={Uri.EscapeDataString(ApiKey)}&format=json";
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
                    LogService.LogError($"[Libre.fm] auth.getToken failed: HTTP {(int)response.StatusCode}");
                }
            }
            catch (Exception ex)
            {
                LogService.LogError("[Libre.fm] Failed to request auth token", ex);
            }

            return null;
        }

        public Task OpenAuthPageInBrowserAsync(string? token = null)
        {
            string authUrl = string.IsNullOrEmpty(token)
                ? $"https://libre.fm/api/auth/?api_key={Uri.EscapeDataString(ApiKey)}"
                : $"https://libre.fm/api/auth/?api_key={Uri.EscapeDataString(ApiKey)}&token={Uri.EscapeDataString(token)}";

            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = authUrl,
                    UseShellExecute = true
                });
            }
            catch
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
                    LogService.LogError("[Libre.fm] Failed to open auth URL in browser", cmdEx);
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
                string url = $"{BaseUrl}?method=auth.getSession&api_key={Uri.EscapeDataString(ApiKey)}&token={Uri.EscapeDataString(token)}&api_sig={apiSig}&format=json";
                using var response = await _httpClient.GetAsync(url);
                string json = await response.Content.ReadAsStringAsync();

                if (response.IsSuccessStatusCode)
                {
                    try
                    {
                        using var doc = JsonDocument.Parse(json);
                        if (doc.RootElement.TryGetProperty("session", out var session))
                        {
                            string? sessionKey = session.GetProperty("key").GetString();
                            string? username = session.GetProperty("name").GetString();
                            if (!string.IsNullOrEmpty(sessionKey) && !string.IsNullOrEmpty(username))
                            {
                                SaveUserSession(username, sessionKey);
                                return sessionKey;
                            }
                        }
                    }
                    catch { }
                }

                if (response.StatusCode == HttpStatusCode.TooManyRequests)
                {
                    LogService.LogWarning("[Libre.fm] auth.getSession rate limited (HTTP 429).");
                    return null;
                }

                try
                {
                    using var doc = JsonDocument.Parse(json);
                    if (doc.RootElement.TryGetProperty("error", out var errElement) && errElement.TryGetInt32(out int errCode) && errCode == 14)
                    {
                        return null;
                    }
                }
                catch { }

                LogService.LogError($"[Libre.fm] auth.getSession failed: HTTP {(int)response.StatusCode} - {LogService.SummarizeResponseBody(json, response.Content.Headers.ContentType?.MediaType)}");
            }
            catch (Exception ex)
            {
                LogService.LogError("[Libre.fm] Exception fetching session key", ex);
            }

            return null;
        }

        public async Task<bool> UpdateNowPlayingAsync(string track, string artist, string album = "")
        {
            var (_, sessionKey) = GetUserSession();
            if (string.IsNullOrEmpty(sessionKey)) return false;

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

            parameters["api_sig"] = GenerateApiSignature(parameters, ApiSecret);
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
                            LogService.LogError($"[Libre.fm] track.updateNowPlaying error: {LogService.SummarizeResponseBody(json, response.Content.Headers.ContentType?.MediaType)}");
                        }
                        return success;
                    }

                    if (attempt == 0 && (int)response.StatusCode >= 500)
                    {
                        await Task.Delay(1500);
                        continue;
                    }

                    LogService.LogError($"[Libre.fm] track.updateNowPlaying HTTP {(int)response.StatusCode}");
                    return false;
                }
                catch (Exception ex) when (attempt == 0 && ex is (HttpRequestException or TaskCanceledException or TimeoutException))
                {
                    await Task.Delay(1500);
                }
                catch (Exception ex)
                {
                    LogService.LogError("[Libre.fm] Exception updating Now Playing", ex);
                    return false;
                }
            }

            return false;
        }

        public async Task<bool> ScrobbleTrackAsync(string track, string artist, string album = "", long? timestamp = null)
        {
            var (_, sessionKey) = GetUserSession();
            if (string.IsNullOrEmpty(sessionKey)) return false;

            string dedupeKey = $"{artist.Trim().ToLowerInvariant()}|{track.Trim().ToLowerInvariant()}";
            if (_submittedScrobbles.TryGetValue(dedupeKey, out var lastSubmissionTime))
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

            parameters["api_sig"] = GenerateApiSignature(parameters, ApiSecret);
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
                            LogService.LogWarning($"[Libre.fm] track.scrobble ignored: {LogService.SummarizeResponseBody(json, response.Content.Headers.ContentType?.MediaType)}");
                            return true;
                        }

                        _lastRecentFetchTime = DateTime.MinValue;
                        _lastSinceFetchTime = DateTime.MinValue;
                        _lastScrobbleCountFetchTime = DateTime.MinValue;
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

                    LogService.LogError($"[Libre.fm] track.scrobble HTTP {(int)response.StatusCode}: {LogService.SummarizeResponseBody(json, response.Content.Headers.ContentType?.MediaType)}");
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
            if (string.IsNullOrEmpty(sessionKey)) return BatchScrobbleResult.TransientError;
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
                parameters["api_sig"] = GenerateApiSignature(parameters, ApiSecret);
                parameters["format"] = "json";

                using var content = new FormUrlEncodedContent(parameters);
                using var response = await _httpClient.PostAsync(BaseUrl, content);

                string json = await response.Content.ReadAsStringAsync();
                bool parsed = TryParseResult(json, out int accepted, out int errorCode);

                if (parsed && response.IsSuccessStatusCode)
                {
                    if (accepted < entries.Count)
                    {
                        LogService.LogWarning($"[Libre.fm] track.scrobble batch: {accepted}/{entries.Count} accepted");
                    }
                    _lastRecentFetchTime = DateTime.MinValue;
                    _lastSinceFetchTime = DateTime.MinValue;
                    _lastScrobbleCountFetchTime = DateTime.MinValue;
                    return BatchScrobbleResult.Success;
                }

                if (errorCode is 9 or 10 or 26)
                {
                    InvalidateSession();
                    return BatchScrobbleResult.TransientError;
                }

                LogService.LogError($"[Libre.fm] track.scrobble batch HTTP {(int)response.StatusCode}: {LogService.SummarizeResponseBody(json, response.Content.Headers.ContentType?.MediaType)}");

                if (errorCode == 11 || errorCode == 16 || errorCode == 29 || ((int)response.StatusCode >= 500 && (int)response.StatusCode <= 599))
                {
                    return BatchScrobbleResult.TransientError;
                }

                if (errorCode > 0 || response.StatusCode == HttpStatusCode.BadRequest)
                {
                    return BatchScrobbleResult.PermanentError;
                }

                return BatchScrobbleResult.TransientError;
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or TimeoutException)
            {
                LogService.LogError("[Libre.fm] Batch scrobble network error", ex);
                return BatchScrobbleResult.TransientError;
            }
        }

        public async Task<int?> GetScrobbleCountAsync(string username, bool forceRefresh = false)
        {
            if (string.IsNullOrWhiteSpace(username)) return null;

            if (!forceRefresh
                && _cachedScrobbleCount.HasValue
                && string.Equals(_cachedScrobbleCountUsername, username, StringComparison.OrdinalIgnoreCase)
                && (DateTime.Now - _lastScrobbleCountFetchTime) < CacheDuration)
            {
                return _cachedScrobbleCount;
            }

            try
            {
                string url = $"{BaseUrl}?method=user.getInfo&user={Uri.EscapeDataString(username)}&api_key={Uri.EscapeDataString(ApiKey)}&format=json";
                using var response = await _httpClient.GetAsync(url);
                if (response.IsSuccessStatusCode)
                {
                    string json = await response.Content.ReadAsStringAsync();
                    if (string.IsNullOrWhiteSpace(json) || json.AsSpan().TrimStart()[0] != '{')
                    {
                        LogService.LogWarning($"[Libre.fm] user.getInfo returned non-JSON: {LogService.SummarizeResponseBody(json, response.Content.Headers.ContentType?.MediaType)}");
                    }
                    else
                    {
                        using var doc = JsonDocument.Parse(json);
                        if (doc.RootElement.TryGetProperty("user", out var userProp) &&
                            userProp.TryGetProperty("playcount", out var playcountProp))
                        {
                            int count = playcountProp.ValueKind == JsonValueKind.Number
                                ? playcountProp.GetInt32()
                                : int.TryParse(playcountProp.GetString(), out int parsed) ? parsed : -1;

                            if (count >= 0)
                            {
                                _cachedScrobbleCount = count;
                                _cachedScrobbleCountUsername = username;
                                _lastScrobbleCountFetchTime = DateTime.Now;
                                return count;
                            }
                        }
                    }
                }
            }
            catch (Exception ex) when (ex is not (HttpRequestException or TaskCanceledException or TimeoutException))
            {
                LogService.LogError("[Libre.fm] Failed to fetch scrobble count", ex);
            }

            return string.Equals(_cachedScrobbleCountUsername, username, StringComparison.OrdinalIgnoreCase) ? _cachedScrobbleCount : null;
        }

        public async Task<List<ScrobbleTrack>> GetRecentTracksAsync(string username, int count = 50, long? fromTimestamp = null, bool forceRefresh = false)
        {
            var (success, tracks) = await TryGetRecentTracksAsync(username, count, fromTimestamp, forceRefresh);
            if (success) return tracks;

            if (fromTimestamp.HasValue
                && _cachedSinceTracks != null
                && _cachedSinceTimestamp == fromTimestamp.Value
                && string.Equals(_cachedSinceUsername, username, StringComparison.OrdinalIgnoreCase))
            {
                return new List<ScrobbleTrack>(_cachedSinceTracks);
            }

            if (!fromTimestamp.HasValue
                && _cachedRecentTracks != null
                && string.Equals(_lastRecentFetchUsername, username, StringComparison.OrdinalIgnoreCase))
            {
                return _cachedRecentTracks.Take(count).ToList();
            }

            return tracks;
        }

        public async Task<(bool Success, List<ScrobbleTrack> Tracks)> TryGetRecentTracksAsync(string username, int count = 50, long? fromTimestamp = null, bool forceRefresh = false)
        {
            if (string.IsNullOrWhiteSpace(username)) return (false, new List<ScrobbleTrack>());

            if (!forceRefresh
                && fromTimestamp.HasValue
                && _cachedSinceTracks != null
                && _cachedSinceTimestamp == fromTimestamp.Value
                && string.Equals(_cachedSinceUsername, username, StringComparison.OrdinalIgnoreCase)
                && (DateTime.Now - _lastSinceFetchTime) < CacheDuration)
            {
                return (true, new List<ScrobbleTrack>(_cachedSinceTracks));
            }

            if (!forceRefresh
                && !fromTimestamp.HasValue
                && _cachedRecentTracks != null
                && _cachedRecentTracksRequestedCount >= count
                && string.Equals(_lastRecentFetchUsername, username, StringComparison.OrdinalIgnoreCase)
                && (DateTime.Now - _lastRecentFetchTime) < CacheDuration)
            {
                return (true, _cachedRecentTracks.Take(count).ToList());
            }

            var tracks = new List<ScrobbleTrack>();
            bool fetchOk = false;
            try
            {
                string url = $"{BaseUrl}?method=user.getRecentTracks&user={Uri.EscapeDataString(username)}&api_key={Uri.EscapeDataString(ApiKey)}&limit={count}&format=json";
                if (fromTimestamp.HasValue)
                {
                    url += $"&from={fromTimestamp.Value}";
                }

                using var response = await _httpClient.GetAsync(url);
                if (response.IsSuccessStatusCode)
                {
                    string json = await response.Content.ReadAsStringAsync();
                    if (string.IsNullOrWhiteSpace(json) || json.AsSpan().TrimStart()[0] != '{')
                    {
                        LogService.LogWarning($"[Libre.fm] user.getRecentTracks returned non-JSON: {LogService.SummarizeResponseBody(json, response.Content.Headers.ContentType?.MediaType)}");
                    }
                    else
                    {
                        using var doc = JsonDocument.Parse(json);
                        if (doc.RootElement.TryGetProperty("recenttracks", out var recentProp))
                        {
                            fetchOk = true;
                            if (recentProp.TryGetProperty("track", out var trackArr) &&
                                trackArr.ValueKind == JsonValueKind.Array)
                            {
                                foreach (var item in trackArr.EnumerateArray())
                                {
                                    string trackName = item.TryGetProperty("name", out var nameProp) ? nameProp.GetString() ?? string.Empty : string.Empty;
                                    string artistName = string.Empty;
                                    if (item.TryGetProperty("artist", out var artistProp))
                                    {
                                        if (artistProp.ValueKind == JsonValueKind.Object && artistProp.TryGetProperty("#text", out var artistText))
                                        {
                                            artistName = artistText.GetString() ?? string.Empty;
                                        }
                                        else if (artistProp.ValueKind == JsonValueKind.String)
                                        {
                                            artistName = artistProp.GetString() ?? string.Empty;
                                        }
                                    }

                                    string albumName = string.Empty;
                                    if (item.TryGetProperty("album", out var albumProp) &&
                                        albumProp.ValueKind == JsonValueKind.Object &&
                                        albumProp.TryGetProperty("#text", out var albumText))
                                    {
                                        albumName = albumText.GetString() ?? string.Empty;
                                    }

                                    if (string.IsNullOrWhiteSpace(trackName) && string.IsNullOrWhiteSpace(artistName))
                                        continue;

                                    var track = new ScrobbleTrack
                                    {
                                        Name = trackName,
                                        Artist = artistName,
                                        Album = albumName,
                                        IsLoved = LocalHistoryService.Instance.GetCachedLove(trackName, artistName)
                                    };

                                    if (item.TryGetProperty("date", out var dateProp) &&
                                        dateProp.ValueKind == JsonValueKind.Object &&
                                        dateProp.TryGetProperty("uts", out var utsProp))
                                    {
                                        long uts = utsProp.ValueKind == JsonValueKind.Number
                                            ? utsProp.GetInt64()
                                            : long.TryParse(utsProp.GetString(), out long parsedUts) ? parsedUts : 0;
                                        if (uts > 0)
                                        {
                                            track.PlayedAt = DateTimeOffset.FromUnixTimeSeconds(uts);
                                        }
                                    }

                                    if (item.TryGetProperty("loved", out var lovedProp))
                                    {
                                        string? lovedVal = lovedProp.ValueKind == JsonValueKind.String ? lovedProp.GetString() : lovedProp.ToString();
                                        if (lovedVal == "1") track.IsLoved = true;
                                    }

                                    tracks.Add(track);
                                }
                            }
                        }
                    }
                }
            }
            catch (Exception ex) when (ex is not (HttpRequestException or TaskCanceledException or TimeoutException))
            {
                LogService.LogError("[Libre.fm] Failed to fetch recent tracks", ex);
            }

            if (!fetchOk)
            {
                return (false, tracks);
            }

            if (fromTimestamp.HasValue)
            {
                _cachedSinceTracks = tracks;
                _cachedSinceTimestamp = fromTimestamp.Value;
                _cachedSinceUsername = username;
                _lastSinceFetchTime = DateTime.Now;
            }
            else if (tracks.Count > 0)
            {
                bool cacheExpired = (DateTime.Now - _lastRecentFetchTime) >= CacheDuration;
                bool sameUser = string.Equals(_lastRecentFetchUsername, username, StringComparison.OrdinalIgnoreCase);
                if (forceRefresh || _cachedRecentTracks == null || !sameUser || cacheExpired || count >= _cachedRecentTracksRequestedCount)
                {
                    _cachedRecentTracks = tracks;
                    _cachedRecentTracksRequestedCount = count;
                    _lastRecentFetchTime = DateTime.Now;
                    _lastRecentFetchUsername = username;
                }
            }

            return (true, tracks);
        }

        public async Task<bool> SubmitLoveAsync(string track, string artist, bool isLoved)
        {
            var (_, sessionKey) = GetUserSession();
            if (string.IsNullOrEmpty(sessionKey) || string.IsNullOrWhiteSpace(track) || string.IsNullOrWhiteSpace(artist))
            {
                return false;
            }

            var parameters = new Dictionary<string, string>
            {
                { "api_key", ApiKey },
                { "artist", artist },
                { "method", isLoved ? "track.love" : "track.unlove" },
                { "sk", sessionKey },
                { "track", track }
            };

            parameters["api_sig"] = GenerateApiSignature(parameters, ApiSecret);
            parameters["format"] = "json";

            try
            {
                using var content = new FormUrlEncodedContent(parameters);
                using var response = await _httpClient.PostAsync(BaseUrl, content);
                string json = await response.Content.ReadAsStringAsync();

                if (response.IsSuccessStatusCode)
                {
                    bool success = TryParseResult(json, out _, out int errorCode);
                    if (errorCode is 9 or 10 or 26)
                    {
                        InvalidateSession();
                        return false;
                    }
                    return success;
                }

                LogService.LogError($"[Libre.fm] {parameters["method"]} HTTP {(int)response.StatusCode}");
            }
            catch (Exception ex)
            {
                LogService.LogError($"[Libre.fm] {parameters["method"]} failed", ex);
            }

            return false;
        }
    }
}
