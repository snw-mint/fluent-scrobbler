using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace FluentScrobbler.Services.Media
{
    public partial class ItunesService : IMediaMetadataProvider
    {
        private static readonly HttpClient SharedHttp = new() { Timeout = TimeSpan.FromSeconds(10) };
        private static readonly ProviderCircuitBreaker CircuitBreaker = new();
        private const string SearchBaseUrl = "https://itunes.apple.com/search";

        public string Name => "iTunes";
        public bool IsAvailable => CircuitBreaker.IsAvailable;

        private static string Clean(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return string.Empty;
            return value.Replace("\"", "").Replace("'", "").Trim();
        }

        [GeneratedRegex(@"\s*[\(\[](remaster|deluxe|bonus|version|edition|mono|stereo|anniversary|feat|ft|single|ep)[\s\S]*?[\)\]]", RegexOptions.IgnoreCase)]
        private static partial Regex StripExtraParensRegex();

        [GeneratedRegex(@"\s*-\s*(remaster|deluxe|bonus|version|edition|single|ep)[\s\S]*$", RegexOptions.IgnoreCase)]
        private static partial Regex StripExtraDashRegex();

        [GeneratedRegex(@"\b(top\s*\d+|summer\s+hits|greatest\s+hits\s+\d{4}|now\s+that'?s\s+what\s+i\s+call|best\s+of\s+\d{4}|hits\s+of\s+\d{4}|party\s+hits|workout\s+hits)\b", RegexOptions.IgnoreCase)]
        private static partial Regex CompilationTitleRegex();

        [GeneratedRegex(@"/\d+x\d+[^/]*(\.[a-zA-Z0-9]+)$", RegexOptions.IgnoreCase)]
        private static partial Regex ArtworkSizeRegex();

        private static string StripExtra(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return string.Empty;
            string cleaned = StripExtraParensRegex().Replace(value, string.Empty);
            cleaned = StripExtraDashRegex().Replace(cleaned, string.Empty);
            return cleaned.Trim();
        }

        private static bool IsVariousArtists(string artistName)
        {
            return string.Equals(artistName.Trim(), "Various Artists", StringComparison.OrdinalIgnoreCase)
                || string.Equals(artistName.Trim(), "Vários Artistas", StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsCompilationTitle(string collectionName)
        {
            return CompilationTitleRegex().IsMatch(collectionName);
        }

        private static string? UpgradeArtworkUrl(string? rawUrl)
        {
            if (string.IsNullOrWhiteSpace(rawUrl)) return null;
            string upgraded = ArtworkSizeRegex().Replace(rawUrl, "/600x600bb$1");
            if (!string.Equals(upgraded, rawUrl, StringComparison.Ordinal))
            {
                return upgraded;
            }
            return rawUrl.Replace("100x100bb", "600x600bb", StringComparison.OrdinalIgnoreCase);
        }

        public async Task<string?> GetAlbumArtUrlAsync(string artist, string album)
        {
            if (!IsAvailable) return null;
            if (string.IsNullOrWhiteSpace(artist) || string.IsNullOrWhiteSpace(album)) return null;

            string? art = await SearchAlbumArtCoreAsync(artist, album);
            if (!string.IsNullOrWhiteSpace(art)) return art;

            string cleanAlbum = StripExtra(album);
            if (!string.Equals(cleanAlbum, album, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(cleanAlbum))
            {
                return await SearchAlbumArtCoreAsync(artist, cleanAlbum);
            }

            return null;
        }

        public async Task<string?> GetTrackArtUrlAsync(string artist, string track, string? album = null)
        {
            if (!IsAvailable) return null;
            if (string.IsNullOrWhiteSpace(artist) || string.IsNullOrWhiteSpace(track)) return null;

            var match = await SearchSongCoreAsync(artist, track, album);
            if (match.HasValue && !string.IsNullOrWhiteSpace(match.Value.ArtworkUrl))
            {
                return match.Value.ArtworkUrl;
            }

            string cleanTrack = StripExtra(track);
            if (!string.Equals(cleanTrack, track, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(cleanTrack))
            {
                match = await SearchSongCoreAsync(artist, cleanTrack, album);
                if (match.HasValue && !string.IsNullOrWhiteSpace(match.Value.ArtworkUrl))
                {
                    return match.Value.ArtworkUrl;
                }
            }

            return null;
        }

        public async Task<TrackMetadataResult?> GetTrackMetadataAsync(string artist, string track, string? album = null)
        {
            if (!IsAvailable) return null;
            if (string.IsNullOrWhiteSpace(artist) || string.IsNullOrWhiteSpace(track)) return null;

            var match = await SearchSongCoreAsync(artist, track, album);
            if (match.HasValue && (match.Value.Duration.HasValue || !string.IsNullOrWhiteSpace(match.Value.Album)))
            {
                return new TrackMetadataResult(match.Value.Duration, match.Value.Album);
            }

            string cleanTrack = StripExtra(track);
            if (!string.Equals(cleanTrack, track, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(cleanTrack))
            {
                match = await SearchSongCoreAsync(artist, cleanTrack, album);
                if (match.HasValue && (match.Value.Duration.HasValue || !string.IsNullOrWhiteSpace(match.Value.Album)))
                {
                    return new TrackMetadataResult(match.Value.Duration, match.Value.Album);
                }
            }

            return null;
        }

        private async Task<string?> SearchAlbumArtCoreAsync(string artist, string album)
        {
            string query = $"{Clean(artist)} {Clean(album)}".Trim();
            if (string.IsNullOrEmpty(query)) return null;

            string url = $"{SearchBaseUrl}?term={Uri.EscapeDataString(query)}&media=music&entity=album&limit=10";
            string? json = await FetchJsonAsync(url);
            if (string.IsNullOrEmpty(json)) return null;

            try
            {
                using var doc = JsonDocument.Parse(json);
                if (!doc.RootElement.TryGetProperty("results", out var results) || results.ValueKind != JsonValueKind.Array)
                {
                    return null;
                }

                string targetArtist = artist.Trim();
                string targetAlbum = album.Trim();
                string cleanTargetAlbum = StripExtra(targetAlbum);
                bool allowVarious = IsVariousArtists(targetArtist);
                var candidates = new List<(int Score, string CoverUrl)>();

                foreach (var entry in results.EnumerateArray())
                {
                    string wrapperType = entry.TryGetProperty("wrapperType", out var wtProp) ? wtProp.GetString() ?? string.Empty : string.Empty;
                    if (!string.Equals(wrapperType, "collection", StringComparison.OrdinalIgnoreCase)) continue;

                    string? artwork = entry.TryGetProperty("artworkUrl100", out var artProp) ? UpgradeArtworkUrl(artProp.GetString()) : null;
                    if (string.IsNullOrWhiteSpace(artwork)) continue;

                    string entryArtist = entry.TryGetProperty("artistName", out var artistProp) ? artistProp.GetString() ?? string.Empty : string.Empty;
                    string entryAlbum = entry.TryGetProperty("collectionName", out var albumProp) ? albumProp.GetString() ?? string.Empty : string.Empty;

                    if (string.IsNullOrWhiteSpace(entryArtist) || string.IsNullOrWhiteSpace(entryAlbum)) continue;
                    if (!allowVarious && IsVariousArtists(entryArtist)) continue;

                    bool exactArtist = string.Equals(entryArtist.Trim(), targetArtist, StringComparison.OrdinalIgnoreCase);
                    bool partialArtist = entryArtist.Contains(targetArtist, StringComparison.OrdinalIgnoreCase)
                        || targetArtist.Contains(entryArtist, StringComparison.OrdinalIgnoreCase);
                    if (!exactArtist && !partialArtist) continue;

                    string cleanEntryAlbum = StripExtra(entryAlbum);
                    bool exactAlbum = string.Equals(entryAlbum.Trim(), targetAlbum, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(cleanEntryAlbum, cleanTargetAlbum, StringComparison.OrdinalIgnoreCase);
                    bool partialAlbum = entryAlbum.Contains(targetAlbum, StringComparison.OrdinalIgnoreCase)
                        || targetAlbum.Contains(entryAlbum, StringComparison.OrdinalIgnoreCase)
                        || (!string.IsNullOrEmpty(cleanTargetAlbum) && cleanEntryAlbum.Contains(cleanTargetAlbum, StringComparison.OrdinalIgnoreCase));
                    if (!exactAlbum && !partialAlbum) continue;

                    if (!exactAlbum && IsCompilationTitle(entryAlbum)) continue;

                    if (exactArtist && exactAlbum) return artwork;

                    int score = 0;
                    score += exactArtist ? 5 : 2;
                    score += exactAlbum ? 5 : 2;
                    candidates.Add((score, artwork));
                }

                if (candidates.Count > 0)
                {
                    candidates.Sort((a, b) => b.Score.CompareTo(a.Score));
                    return candidates[0].CoverUrl;
                }
            }
            catch
            {
            }

            return null;
        }

        private async Task<(string? ArtworkUrl, TimeSpan? Duration, string? Album)?> SearchSongCoreAsync(string artist, string track, string? album)
        {
            string query = $"{Clean(artist)} {Clean(track)}".Trim();
            if (string.IsNullOrEmpty(query)) return null;

            string url = $"{SearchBaseUrl}?term={Uri.EscapeDataString(query)}&media=music&entity=song&limit=10";
            string? json = await FetchJsonAsync(url);
            if (string.IsNullOrEmpty(json)) return null;

            try
            {
                using var doc = JsonDocument.Parse(json);
                if (!doc.RootElement.TryGetProperty("results", out var results) || results.ValueKind != JsonValueKind.Array)
                {
                    return null;
                }

                string targetArtist = artist.Trim();
                string targetTrack = track.Trim();
                string cleanTargetTrack = StripExtra(targetTrack);
                string targetAlbum = album?.Trim() ?? string.Empty;
                string cleanTargetAlbum = StripExtra(targetAlbum);
                bool allowVarious = IsVariousArtists(targetArtist);

                var candidates = new List<(int Score, string? ArtworkUrl, TimeSpan? Duration, string? Album)>();

                foreach (var entry in results.EnumerateArray())
                {
                    string wrapperType = entry.TryGetProperty("wrapperType", out var wtProp) ? wtProp.GetString() ?? string.Empty : string.Empty;
                    string kind = entry.TryGetProperty("kind", out var kindProp) ? kindProp.GetString() ?? string.Empty : string.Empty;
                    if (!string.Equals(wrapperType, "track", StringComparison.OrdinalIgnoreCase)
                        || !string.Equals(kind, "song", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    string entryArtist = entry.TryGetProperty("artistName", out var artistProp) ? artistProp.GetString() ?? string.Empty : string.Empty;
                    string entryTrack = entry.TryGetProperty("trackName", out var trackProp) ? trackProp.GetString() ?? string.Empty : string.Empty;
                    if (string.IsNullOrWhiteSpace(entryArtist) || string.IsNullOrWhiteSpace(entryTrack)) continue;
                    if (!allowVarious && IsVariousArtists(entryArtist)) continue;

                    bool exactArtist = string.Equals(entryArtist.Trim(), targetArtist, StringComparison.OrdinalIgnoreCase);
                    bool partialArtist = entryArtist.Contains(targetArtist, StringComparison.OrdinalIgnoreCase)
                        || targetArtist.Contains(entryArtist, StringComparison.OrdinalIgnoreCase);
                    if (!exactArtist && !partialArtist) continue;

                    string cleanEntryTrack = StripExtra(entryTrack);
                    bool exactTrack = string.Equals(entryTrack.Trim(), targetTrack, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(cleanEntryTrack, cleanTargetTrack, StringComparison.OrdinalIgnoreCase);
                    bool partialTrack = entryTrack.Contains(targetTrack, StringComparison.OrdinalIgnoreCase)
                        || targetTrack.Contains(entryTrack, StringComparison.OrdinalIgnoreCase);
                    if (!exactTrack && !partialTrack) continue;

                    string? entryAlbum = entry.TryGetProperty("collectionName", out var albumProp) ? albumProp.GetString()?.Trim() : null;
                    string? artwork = entry.TryGetProperty("artworkUrl100", out var artProp) ? UpgradeArtworkUrl(artProp.GetString()) : null;
                    TimeSpan? duration = null;
                    if (entry.TryGetProperty("trackTimeMillis", out var millisProp) && millisProp.TryGetInt64(out long millis) && millis > 0)
                    {
                        duration = TimeSpan.FromMilliseconds(millis);
                    }

                    bool albumMatches = !string.IsNullOrEmpty(targetAlbum) && !string.IsNullOrEmpty(entryAlbum)
                        && (string.Equals(entryAlbum, targetAlbum, StringComparison.OrdinalIgnoreCase)
                            || string.Equals(StripExtra(entryAlbum), cleanTargetAlbum, StringComparison.OrdinalIgnoreCase));

                    if (!albumMatches && !string.IsNullOrEmpty(entryAlbum) && IsCompilationTitle(entryAlbum))
                    {
                        continue;
                    }

                    if (exactArtist && exactTrack && (string.IsNullOrEmpty(targetAlbum) || albumMatches))
                    {
                        return (artwork, duration, entryAlbum);
                    }

                    int score = 0;
                    score += exactArtist ? 4 : 1;
                    score += exactTrack ? 4 : 1;
                    if (albumMatches) score += 3;
                    if (duration.HasValue) score += 1;
                    if (!string.IsNullOrWhiteSpace(artwork)) score += 1;

                    candidates.Add((score, artwork, duration, entryAlbum));
                }

                if (candidates.Count > 0)
                {
                    candidates.Sort((a, b) => b.Score.CompareTo(a.Score));
                    var best = candidates[0];
                    return (best.ArtworkUrl, best.Duration, best.Album);
                }
            }
            catch
            {
            }

            return null;
        }

        private static async Task<string?> FetchJsonAsync(string url)
        {
            if (!CircuitBreaker.IsAvailable) return null;

            try
            {
                using var response = await SharedHttp.GetAsync(url);
                if (response.StatusCode == HttpStatusCode.TooManyRequests || response.StatusCode == HttpStatusCode.Forbidden)
                {
                    CircuitBreaker.RecordRateLimit(TimeSpan.FromMinutes(5));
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
        }
    }
}
