using System;
using System.Collections.Concurrent;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace FluentScrobbler.Services.Media
{
    public partial class ListenBrainzService : IMediaMetadataProvider
    {
        private const string VariousArtistsMbid = "89ad4ac3-39f7-470e-963a-56509c546377";

        private static readonly HttpClient SharedHttp = CreateHttpClient();
        private static readonly ProviderCircuitBreaker CircuitBreaker = new();
        private static readonly ConcurrentDictionary<string, string?> _memoryCache = new(StringComparer.OrdinalIgnoreCase);
        private static readonly ConcurrentDictionary<string, Task<string?>> _inFlightTasks = new(StringComparer.OrdinalIgnoreCase);
        private static readonly ConcurrentDictionary<string, TrackMetadataResult?> _metadataCache = new(StringComparer.OrdinalIgnoreCase);
        private static readonly SemaphoreSlim _mbRateLimiter = new(1, 1);
        private static readonly SemaphoreSlim _diskCacheLock = new(1, 1);
        private static long _lastMbRequestTicks;

        private static readonly FrozenSet<string> DisallowedSecondaryTypes = FrozenSet.ToFrozenSet<string>(
            [
                "Compilation",
                "DJ-mix",
                "Mixtape/Street",
                "Bootleg",
                "Interview",
                "Audio drama",
                "Spokenword"
            ],
            StringComparer.OrdinalIgnoreCase);

        private static readonly string DiskCachePath = Path.Combine(
            AppInfoService.AppDataPath,
            "art_cache.json"
        );

        private static bool _diskCacheLoaded;
        private static readonly Dictionary<string, DiskCacheEntry> _diskCache = new(StringComparer.OrdinalIgnoreCase);

        internal record DiskCacheEntry(string? Url, long ExpiresAtUnix);

        public string Name => "MusicBrainz";
        public bool IsAvailable => CircuitBreaker.IsAvailable;

        public ListenBrainzService()
        {
            EnsureDiskCacheLoaded();
        }

        private static HttpClient CreateHttpClient()
        {
            var client = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
            client.DefaultRequestHeaders.Add("User-Agent", $"FluentScrobbler/{AppInfoService.Version} (contact@snw-mint.app)");
            return client;
        }

        private static void EnsureDiskCacheLoaded()
        {
            if (_diskCacheLoaded) return;
            _diskCacheLoaded = true;

            try
            {
                if (!File.Exists(DiskCachePath)) return;

                string json = File.ReadAllText(DiskCachePath);
                var loaded = JsonSerializer.Deserialize(json, AppJsonContext.Default.DictionaryStringDiskCacheEntry);
                if (loaded == null) return;

                long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                foreach (var kv in loaded)
                {
                    if (kv.Value.ExpiresAtUnix > now)
                    {
                        _diskCache[kv.Key] = kv.Value;
                    }
                }
            }
            catch
            {
            }
        }

        private static async Task PersistDiskCacheAsync()
        {
            await _diskCacheLock.WaitAsync();
            try
            {
                string? dir = Path.GetDirectoryName(DiskCachePath);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                await File.WriteAllTextAsync(DiskCachePath, JsonSerializer.Serialize(_diskCache, AppJsonContext.Default.DictionaryStringDiskCacheEntry));
            }
            catch
            {
            }
            finally
            {
                _diskCacheLock.Release();
            }
        }

        public Task<string?> GetAlbumCoverUrlAsync(string? albumName, string artistName)
        {
            if (string.IsNullOrWhiteSpace(artistName) || string.IsNullOrWhiteSpace(albumName))
            {
                return Task.FromResult<string?>(null);
            }

            return GetAlbumArtUrlAsync(artistName, albumName);
        }

        public Task<string?> GetAlbumArtUrlAsync(string artist, string album)
        {
            if (!IsAvailable) return Task.FromResult<string?>(null);
            if (string.IsNullOrWhiteSpace(artist) || string.IsNullOrWhiteSpace(album))
            {
                return Task.FromResult<string?>(null);
            }

            string cacheKey = $"album|{artist.Trim().ToLowerInvariant()}|{album.Trim().ToLowerInvariant()}";
            return GetOrFetchCoverAsync(cacheKey, () => TryCoverArtArchiveAsync(artist, album, singleOnly: false));
        }

        public Task<string?> GetTrackArtUrlAsync(string artist, string track, string? album = null)
        {
            if (!IsAvailable) return Task.FromResult<string?>(null);
            if (string.IsNullOrWhiteSpace(artist) || string.IsNullOrWhiteSpace(track))
            {
                return Task.FromResult<string?>(null);
            }

            string cacheKey = $"single|{artist.Trim().ToLowerInvariant()}|{track.Trim().ToLowerInvariant()}";
            return GetOrFetchCoverAsync(cacheKey, () => TryCoverArtArchiveAsync(artist, track, singleOnly: true));
        }

        public async Task<TrackMetadataResult?> GetTrackMetadataAsync(string artist, string track, string? album = null)
        {
            if (!IsAvailable) return null;
            if (string.IsNullOrWhiteSpace(artist) || string.IsNullOrWhiteSpace(track)) return null;

            string cacheKey = $"{artist.Trim().ToLowerInvariant()}|{track.Trim().ToLowerInvariant()}|{album?.Trim().ToLowerInvariant() ?? string.Empty}";
            if (_metadataCache.TryGetValue(cacheKey, out var cached))
            {
                return cached;
            }

            var resolved = await SearchRecordingMetadataCoreAsync(artist, track, album);
            if (!resolved.HasValue)
            {
                string cleanTrack = StripExtra(track);
                if (!string.Equals(cleanTrack, track, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(cleanTrack))
                {
                    resolved = await SearchRecordingMetadataCoreAsync(artist, cleanTrack, album);
                }
            }

            _metadataCache[cacheKey] = resolved;
            return resolved;
        }

        private Task<string?> GetOrFetchCoverAsync(string cacheKey, Func<Task<string?>> fetcher)
        {
            if (_memoryCache.TryGetValue(cacheKey, out var memHit))
            {
                return Task.FromResult(memHit);
            }

            if (_diskCache.TryGetValue(cacheKey, out var diskHit))
            {
                _memoryCache[cacheKey] = diskHit.Url;
                return Task.FromResult(diskHit.Url);
            }

            return _inFlightTasks.GetOrAdd(cacheKey, async key =>
            {
                try
                {
                    string? resolved = await fetcher();
                    _memoryCache[key] = resolved;
                    _diskCache[key] = new DiskCacheEntry(resolved, DateTimeOffset.UtcNow.AddHours(24).ToUnixTimeSeconds());
                    _ = PersistDiskCacheAsync();
                    return resolved;
                }
                finally
                {
                    _inFlightTasks.TryRemove(key, out _);
                }
            });
        }

        private async Task<string?> TryCoverArtArchiveAsync(string artistName, string title, bool singleOnly)
        {
            string? cover = await SearchReleaseGroupCoverCoreAsync(artistName, title, singleOnly);
            if (!string.IsNullOrWhiteSpace(cover)) return cover;

            string cleanTitle = StripExtra(title);
            if (!string.Equals(cleanTitle, title, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(cleanTitle))
            {
                return await SearchReleaseGroupCoverCoreAsync(artistName, cleanTitle, singleOnly);
            }

            return null;
        }

        private async Task<string?> SearchReleaseGroupCoverCoreAsync(string artistName, string title, bool singleOnly)
        {
            try
            {
                string cleanTitle = EscapeLucene(title.Trim());
                string cleanArtist = EscapeLucene(artistName.Trim());
                string primaryFilter = singleOnly ? "primarytype:Single" : "(primarytype:Album OR primarytype:EP)";
                string rawQuery = $"releasegroup:\"{cleanTitle}\" AND artist:\"{cleanArtist}\" AND {primaryFilter} AND NOT secondarytype:Compilation AND NOT secondarytype:DJ-mix AND NOT secondarytype:\"Mixtape/Street\"";
                string searchUrl = $"https://musicbrainz.org/ws/2/release-group/?query={Uri.EscapeDataString(rawQuery)}&fmt=json&limit=8";

                string? json = await ExecuteMbThrottledAsync(searchUrl);
                if (string.IsNullOrEmpty(json)) return null;

                using var doc = JsonDocument.Parse(json);
                if (!doc.RootElement.TryGetProperty("release-groups", out var releaseGroups) || releaseGroups.ValueKind != JsonValueKind.Array)
                {
                    return null;
                }

                string targetArtist = artistName.Trim();
                string targetTitle = title.Trim();
                string cleanTargetTitle = StripExtra(targetTitle);
                bool allowVarious = IsVariousArtists(targetArtist);
                var candidates = new List<(int Score, string ReleaseGroupId)>();

                foreach (var rg in releaseGroups.EnumerateArray())
                {
                    if (!rg.TryGetProperty("id", out var idProp) || idProp.GetString() is not string rgId || string.IsNullOrWhiteSpace(rgId))
                    {
                        continue;
                    }

                    int mbScore = rg.TryGetProperty("score", out var scoreProp) && scoreProp.TryGetInt32(out int parsedScore) ? parsedScore : 0;
                    if (mbScore < 85) continue;

                    if (HasDisallowedSecondaryType(rg)) continue;

                    if (!MatchesArtistCredit(rg, targetArtist, allowVarious, out bool exactArtist)) continue;

                    string rgTitle = rg.TryGetProperty("title", out var titleProp) ? titleProp.GetString() ?? string.Empty : string.Empty;
                    if (string.IsNullOrWhiteSpace(rgTitle)) continue;

                    string cleanRgTitle = StripExtra(rgTitle);
                    bool exactTitle = string.Equals(rgTitle.Trim(), targetTitle, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(cleanRgTitle, cleanTargetTitle, StringComparison.OrdinalIgnoreCase);
                    bool partialTitle = rgTitle.Contains(targetTitle, StringComparison.OrdinalIgnoreCase)
                        || targetTitle.Contains(rgTitle, StringComparison.OrdinalIgnoreCase);
                    if (!exactTitle && !partialTitle) continue;

                    int score = mbScore;
                    score += exactArtist ? 20 : 5;
                    score += exactTitle ? 20 : 5;
                    candidates.Add((score, rgId));
                }

                candidates.Sort((a, b) => b.Score.CompareTo(a.Score));

                foreach (var candidate in candidates)
                {
                    string? cover = await FetchCaaFrontAsync($"https://coverartarchive.org/release-group/{candidate.ReleaseGroupId}");
                    if (!string.IsNullOrEmpty(cover)) return cover;
                }
            }
            catch
            {
            }

            return null;
        }

        private async Task<TrackMetadataResult?> SearchRecordingMetadataCoreAsync(string artistName, string trackTitle, string? albumName)
        {
            try
            {
                string cleanTrack = EscapeLucene(trackTitle.Trim());
                string cleanArtist = EscapeLucene(artistName.Trim());
                string rawQuery = $"recording:\"{cleanTrack}\" AND artist:\"{cleanArtist}\"";
                string searchUrl = $"https://musicbrainz.org/ws/2/recording/?query={Uri.EscapeDataString(rawQuery)}&fmt=json&limit=8";

                string? json = await ExecuteMbThrottledAsync(searchUrl);
                if (string.IsNullOrEmpty(json)) return null;

                using var doc = JsonDocument.Parse(json);
                if (!doc.RootElement.TryGetProperty("recordings", out var recordings) || recordings.ValueKind != JsonValueKind.Array)
                {
                    return null;
                }

                string targetArtist = artistName.Trim();
                string targetTrack = trackTitle.Trim();
                string cleanTargetTrack = StripExtra(targetTrack);
                string targetAlbum = albumName?.Trim() ?? string.Empty;
                bool allowVarious = IsVariousArtists(targetArtist);

                var candidates = new List<(int Score, TimeSpan? Duration, string? Album)>();

                foreach (var rec in recordings.EnumerateArray())
                {
                    int mbScore = rec.TryGetProperty("score", out var scoreProp) && scoreProp.TryGetInt32(out int parsedScore) ? parsedScore : 0;
                    if (mbScore < 85) continue;

                    if (!MatchesArtistCredit(rec, targetArtist, allowVarious, out bool exactArtist)) continue;

                    string recTitle = rec.TryGetProperty("title", out var titleProp) ? titleProp.GetString() ?? string.Empty : string.Empty;
                    if (string.IsNullOrWhiteSpace(recTitle)) continue;

                    string cleanRecTitle = StripExtra(recTitle);
                    bool exactTrack = string.Equals(recTitle.Trim(), targetTrack, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(cleanRecTitle, cleanTargetTrack, StringComparison.OrdinalIgnoreCase);
                    bool partialTrack = recTitle.Contains(targetTrack, StringComparison.OrdinalIgnoreCase)
                        || targetTrack.Contains(recTitle, StringComparison.OrdinalIgnoreCase);
                    if (!exactTrack && !partialTrack) continue;

                    TimeSpan? duration = null;
                    if (rec.TryGetProperty("length", out var lenProp) && lenProp.TryGetInt64(out long lenMs) && lenMs > 0)
                    {
                        duration = TimeSpan.FromMilliseconds(lenMs);
                    }

                    string? resolvedAlbum = ExtractPreferredAlbum(rec, targetAlbum);
                    if (!duration.HasValue && string.IsNullOrWhiteSpace(resolvedAlbum)) continue;

                    int score = mbScore;
                    score += exactArtist ? 15 : 5;
                    score += exactTrack ? 15 : 5;
                    if (duration.HasValue) score += 5;
                    if (!string.IsNullOrWhiteSpace(resolvedAlbum)) score += 5;
                    if (!string.IsNullOrEmpty(targetAlbum) && string.Equals(resolvedAlbum, targetAlbum, StringComparison.OrdinalIgnoreCase))
                    {
                        score += 10;
                    }

                    candidates.Add((score, duration, resolvedAlbum));
                }

                if (candidates.Count > 0)
                {
                    candidates.Sort((a, b) => b.Score.CompareTo(a.Score));
                    var best = candidates[0];
                    return new TrackMetadataResult(best.Duration, best.Album);
                }
            }
            catch
            {
            }

            return null;
        }

        private static string? ExtractPreferredAlbum(JsonElement recording, string targetAlbum)
        {
            if (!recording.TryGetProperty("releases", out var releases) || releases.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            string? bestTitle = null;
            int bestScore = int.MinValue;

            foreach (var release in releases.EnumerateArray())
            {
                string? title = release.TryGetProperty("title", out var titleProp) ? titleProp.GetString()?.Trim() : null;
                if (string.IsNullOrWhiteSpace(title)) continue;

                int score = 0;
                if (release.TryGetProperty("status", out var statusProp) && string.Equals(statusProp.GetString(), "Official", StringComparison.OrdinalIgnoreCase))
                {
                    score += 5;
                }

                if (release.TryGetProperty("release-group", out var rg))
                {
                    if (HasDisallowedSecondaryType(rg)) continue;

                    string primaryType = rg.TryGetProperty("primary-type", out var ptProp) ? ptProp.GetString() ?? string.Empty : string.Empty;
                    if (string.Equals(primaryType, "Album", StringComparison.OrdinalIgnoreCase)) score += 6;
                    else if (string.Equals(primaryType, "EP", StringComparison.OrdinalIgnoreCase)) score += 4;
                    else if (string.Equals(primaryType, "Single", StringComparison.OrdinalIgnoreCase)) score += 2;
                }

                if (!string.IsNullOrEmpty(targetAlbum) && string.Equals(title, targetAlbum, StringComparison.OrdinalIgnoreCase))
                {
                    score += 10;
                }

                if (score > bestScore)
                {
                    bestScore = score;
                    bestTitle = title;
                }
            }

            return bestTitle;
        }

        private static bool HasDisallowedSecondaryType(JsonElement releaseGroup)
        {
            if (!releaseGroup.TryGetProperty("secondary-types", out var secondaryTypes) || secondaryTypes.ValueKind != JsonValueKind.Array)
            {
                return false;
            }

            foreach (var st in secondaryTypes.EnumerateArray())
            {
                string? value = st.GetString();
                if (!string.IsNullOrWhiteSpace(value) && DisallowedSecondaryTypes.Contains(value))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool MatchesArtistCredit(JsonElement element, string targetArtist, bool allowVarious, out bool exactArtist)
        {
            exactArtist = false;

            if (!element.TryGetProperty("artist-credit", out var credits) || credits.ValueKind != JsonValueKind.Array)
            {
                return false;
            }

            bool partialMatch = false;

            foreach (var credit in credits.EnumerateArray())
            {
                string creditName = credit.TryGetProperty("name", out var nameProp) ? nameProp.GetString() ?? string.Empty : string.Empty;
                string artistName = string.Empty;
                string artistId = string.Empty;

                if (credit.TryGetProperty("artist", out var artistObj))
                {
                    if (artistObj.TryGetProperty("name", out var innerNameProp))
                    {
                        artistName = innerNameProp.GetString() ?? string.Empty;
                    }
                    if (artistObj.TryGetProperty("id", out var idProp))
                    {
                        artistId = idProp.GetString() ?? string.Empty;
                    }
                }

                if (!allowVarious && (string.Equals(artistId, VariousArtistsMbid, StringComparison.OrdinalIgnoreCase)
                    || IsVariousArtists(creditName)
                    || IsVariousArtists(artistName)))
                {
                    return false;
                }

                if (string.Equals(creditName.Trim(), targetArtist, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(artistName.Trim(), targetArtist, StringComparison.OrdinalIgnoreCase))
                {
                    exactArtist = true;
                    partialMatch = true;
                }
                else if ((!string.IsNullOrWhiteSpace(creditName) && (creditName.Contains(targetArtist, StringComparison.OrdinalIgnoreCase) || targetArtist.Contains(creditName, StringComparison.OrdinalIgnoreCase)))
                    || (!string.IsNullOrWhiteSpace(artistName) && (artistName.Contains(targetArtist, StringComparison.OrdinalIgnoreCase) || targetArtist.Contains(artistName, StringComparison.OrdinalIgnoreCase))))
                {
                    partialMatch = true;
                }
            }

            return partialMatch;
        }

        private async Task<string?> FetchCaaFrontAsync(string caaUrl)
        {
            try
            {
                using var response = await SharedHttp.GetAsync(caaUrl);
                if (!response.IsSuccessStatusCode) return null;

                string json = await response.Content.ReadAsStringAsync();
                using var doc = JsonDocument.Parse(json);
                if (!doc.RootElement.TryGetProperty("images", out var images) || images.ValueKind != JsonValueKind.Array)
                {
                    return null;
                }

                foreach (var img in images.EnumerateArray())
                {
                    bool isFront = img.TryGetProperty("front", out var frontProp) && frontProp.GetBoolean();
                    if (!isFront) continue;

                    if (img.TryGetProperty("thumbnails", out var thumbs))
                    {
                        foreach (string size in new[] { "500", "1200", "large", "250" })
                        {
                            if (thumbs.TryGetProperty(size, out var thumbProp) && thumbProp.GetString() is string thumbUrl && !string.IsNullOrEmpty(thumbUrl))
                            {
                                return thumbUrl;
                            }
                        }
                    }

                    if (img.TryGetProperty("image", out var imgProp) && imgProp.GetString() is string imageUrl && !string.IsNullOrEmpty(imageUrl))
                    {
                        return imageUrl;
                    }
                }
            }
            catch
            {
            }

            return null;
        }

        private static async Task<string?> ExecuteMbThrottledAsync(string url)
        {
            if (!CircuitBreaker.IsAvailable) return null;

            await _mbRateLimiter.WaitAsync();
            try
            {
                if (!CircuitBreaker.IsAvailable) return null;

                long nowTicks = DateTimeOffset.UtcNow.UtcTicks;
                long elapsedMs = (nowTicks - Interlocked.Read(ref _lastMbRequestTicks)) / TimeSpan.TicksPerMillisecond;
                if (elapsedMs < 1100)
                {
                    await Task.Delay((int)(1100 - elapsedMs));
                }

                Interlocked.Exchange(ref _lastMbRequestTicks, DateTimeOffset.UtcNow.UtcTicks);

                using var response = await SharedHttp.GetAsync(url);
                if (response.StatusCode == HttpStatusCode.TooManyRequests || response.StatusCode == HttpStatusCode.ServiceUnavailable)
                {
                    CircuitBreaker.RecordRateLimit(TimeSpan.FromMinutes(3));
                    return null;
                }

                if (!response.IsSuccessStatusCode)
                {
                    if ((int)response.StatusCode >= 500)
                    {
                        CircuitBreaker.RecordFailure(3, TimeSpan.FromMinutes(3));
                    }
                    return null;
                }

                CircuitBreaker.RecordSuccess();
                return await response.Content.ReadAsStringAsync();
            }
            catch
            {
                CircuitBreaker.RecordFailure(3, TimeSpan.FromMinutes(3));
                return null;
            }
            finally
            {
                _mbRateLimiter.Release();
            }
        }

        private static bool IsVariousArtists(string artistName)
        {
            return string.Equals(artistName.Trim(), "Various Artists", StringComparison.OrdinalIgnoreCase)
                || string.Equals(artistName.Trim(), "Vários Artistas", StringComparison.OrdinalIgnoreCase);
        }

        [GeneratedRegex(@"\s*[\(\[](remaster|deluxe|bonus|version|edition|mono|stereo|anniversary|feat|ft|single|ep)[\s\S]*?[\)\]]", RegexOptions.IgnoreCase)]
        private static partial Regex StripExtraParensRegex();

        [GeneratedRegex(@"\s*-\s*(remaster|deluxe|bonus|version|edition|single|ep)[\s\S]*$", RegexOptions.IgnoreCase)]
        private static partial Regex StripExtraDashRegex();

        [GeneratedRegex(@"([+\-&|!(){}\[\]^""~*?:\\/])")]
        private static partial Regex EscapeLuceneRegex();

        private static string StripExtra(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return string.Empty;
            string cleaned = StripExtraParensRegex().Replace(value, string.Empty);
            cleaned = StripExtraDashRegex().Replace(cleaned, string.Empty);
            return cleaned.Trim();
        }

        private static string EscapeLucene(string input)
        {
            return EscapeLuceneRegex().Replace(input, @"\$1");
        }
    }
}
