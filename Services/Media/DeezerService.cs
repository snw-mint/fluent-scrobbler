using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace FluentScrobbler.Services.Media
{
    public partial class DeezerService : IMediaMetadataProvider
    {
        private static readonly HttpClient SharedHttp = new() { Timeout = TimeSpan.FromSeconds(10) };
        private static readonly ProviderCircuitBreaker CircuitBreaker = new();
        private const string BaseUrl = "https://api.deezer.com";
        private const string PlaceholderHash = "d41d8cd98f00b204e9800998ecf8427e";

        public string Name => "Deezer";
        public bool IsAvailable => CircuitBreaker.IsAvailable;

        private static bool IsPlaceholder(string? url)
        {
            if (string.IsNullOrWhiteSpace(url)) return true;
            return url.Contains(PlaceholderHash, StringComparison.OrdinalIgnoreCase);
        }

        private static string Clean(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return string.Empty;
            return s.Replace("\"", "").Replace("'", "").Trim();
        }

        [GeneratedRegex(@"\s*[\(\[](remaster|deluxe|bonus|version|edition|mono|stereo|anniversary|feat|ft)[\s\S]*?[\)\]]", RegexOptions.IgnoreCase)]
        private static partial Regex StripExtraParensRegex();

        [GeneratedRegex(@"\s*-\s*(remaster|deluxe|bonus|version|edition)[\s\S]*$", RegexOptions.IgnoreCase)]
        private static partial Regex StripExtraDashRegex();

        private static string StripExtra(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return string.Empty;
            var r = StripExtraParensRegex().Replace(s, string.Empty);
            r = StripExtraDashRegex().Replace(r, string.Empty);
            return r.Trim();
        }

        public async Task<string?> GetAlbumArtUrlAsync(string artist, string album)
        {
            if (!IsAvailable) return null;
            if (string.IsNullOrWhiteSpace(artist) && string.IsNullOrWhiteSpace(album)) return null;

            var art = await SearchAlbumCoreAsync(artist, album);
            if (!string.IsNullOrWhiteSpace(art)) return art;

            var cleanAlbum = StripExtra(album);
            if (!string.Equals(cleanAlbum, album, StringComparison.OrdinalIgnoreCase))
            {
                art = await SearchAlbumCoreAsync(artist, cleanAlbum);
                if (!string.IsNullOrWhiteSpace(art)) return art;
            }

            return null;
        }

        public async Task<string?> GetTrackArtUrlAsync(string artist, string track, string? album = null)
        {
            if (!IsAvailable) return null;
            if (string.IsNullOrWhiteSpace(artist) && string.IsNullOrWhiteSpace(track)) return null;

            var art = await SearchTrackCoreAsync(artist, track, album);
            if (!string.IsNullOrWhiteSpace(art)) return art;

            var cleanTrack = StripExtra(track);
            if (!string.Equals(cleanTrack, track, StringComparison.OrdinalIgnoreCase))
            {
                art = await SearchTrackCoreAsync(artist, cleanTrack, album);
                if (!string.IsNullOrWhiteSpace(art)) return art;
            }

            return null;
        }

        public async Task<TrackMetadataResult?> GetTrackMetadataAsync(string artist, string track, string? album = null)
        {
            if (!IsAvailable) return null;
            if (string.IsNullOrWhiteSpace(artist) || string.IsNullOrWhiteSpace(track)) return null;

            var metadata = await SearchTrackMetadataCoreAsync(artist, track, album);
            if (metadata.HasValue) return metadata;

            var cleanTrack = StripExtra(track);
            if (!string.Equals(cleanTrack, track, StringComparison.OrdinalIgnoreCase))
            {
                metadata = await SearchTrackMetadataCoreAsync(artist, cleanTrack, album);
                if (metadata.HasValue) return metadata;
            }

            return null;
        }

        private static async Task<string?> FetchJsonAsync(string url)
        {
            if (!CircuitBreaker.IsAvailable) return null;

            try
            {
                using var response = await SharedHttp.GetAsync(url);
                if (response.StatusCode == HttpStatusCode.Forbidden
                    || response.StatusCode == HttpStatusCode.NotFound
                    || response.StatusCode == HttpStatusCode.Gone)
                {
                    CircuitBreaker.RecordUnavailable(TimeSpan.FromMinutes(30));
                    return null;
                }

                if (response.StatusCode == HttpStatusCode.TooManyRequests
                    || response.StatusCode == HttpStatusCode.ServiceUnavailable)
                {
                    CircuitBreaker.RecordRateLimit(TimeSpan.FromMinutes(5));
                    return null;
                }

                if (!response.IsSuccessStatusCode)
                {
                    if ((int)response.StatusCode >= 500)
                    {
                        CircuitBreaker.RecordFailure(3, TimeSpan.FromMinutes(5));
                    }
                    return null;
                }

                string json = await response.Content.ReadAsStringAsync();
                if (json.Contains("\"error\"", StringComparison.Ordinal))
                {
                    using var checkDoc = JsonDocument.Parse(json);
                    if (checkDoc.RootElement.TryGetProperty("error", out var errProp))
                    {
                        int code = errProp.TryGetProperty("code", out var codeProp) && codeProp.TryGetInt32(out int parsedCode) ? parsedCode : 0;
                        if (code == 4)
                        {
                            CircuitBreaker.RecordRateLimit(TimeSpan.FromMinutes(5));
                        }
                        else
                        {
                            CircuitBreaker.RecordUnavailable(TimeSpan.FromMinutes(15));
                        }
                        return null;
                    }
                }

                CircuitBreaker.RecordSuccess();
                return json;
            }
            catch
            {
                CircuitBreaker.RecordFailure(3, TimeSpan.FromMinutes(5));
                return null;
            }
        }

        private async Task<TrackMetadataResult?> SearchTrackMetadataCoreAsync(string artist, string track, string? album)
        {
            try
            {
                var query = $"{Clean(track)} {Clean(artist)}".Trim();
                if (string.IsNullOrEmpty(query)) return null;

                var url = $"{BaseUrl}/search/track?q={Uri.EscapeDataString(query)}";
                var json = await FetchJsonAsync(url);
                if (string.IsNullOrEmpty(json)) return null;

                using var document = JsonDocument.Parse(json);
                if (!document.RootElement.TryGetProperty("data", out var trackArray) || trackArray.ValueKind != JsonValueKind.Array)
                    return null;

                var candidates = new List<(int Score, TimeSpan? Duration, string? Album)>();
                var targetArtist = artist.Trim();
                var targetTrack = track.Trim();
                var targetAlbum = album?.Trim() ?? string.Empty;

                foreach (var entry in trackArray.EnumerateArray())
                {
                    TimeSpan? duration = null;
                    if (entry.TryGetProperty("duration", out var durationProp) && durationProp.TryGetInt32(out int durationSeconds) && durationSeconds > 0)
                    {
                        duration = TimeSpan.FromSeconds(durationSeconds);
                    }

                    string? albumTitle = null;
                    if (entry.TryGetProperty("album", out var albumProp) && albumProp.TryGetProperty("title", out var albumTitleProp))
                    {
                        albumTitle = albumTitleProp.GetString()?.Trim();
                    }

                    if (!duration.HasValue && string.IsNullOrWhiteSpace(albumTitle)) continue;

                    var entryTitle = entry.TryGetProperty("title", out var titleProp) ? titleProp.GetString() ?? string.Empty : string.Empty;
                    var entryArtist = entry.TryGetProperty("artist", out var artistProp) && artistProp.TryGetProperty("name", out var nameProp)
                        ? nameProp.GetString() ?? string.Empty
                        : string.Empty;

                    bool exactArtist = string.Equals(entryArtist.Trim(), targetArtist, StringComparison.OrdinalIgnoreCase);
                    bool partialArtist = !string.IsNullOrWhiteSpace(entryArtist) &&
                        (entryArtist.Contains(targetArtist, StringComparison.OrdinalIgnoreCase) || targetArtist.Contains(entryArtist, StringComparison.OrdinalIgnoreCase));

                    if (!exactArtist && !partialArtist) continue;

                    bool exactTrack = string.Equals(entryTitle.Trim(), targetTrack, StringComparison.OrdinalIgnoreCase);
                    bool partialTrack = !string.IsNullOrWhiteSpace(entryTitle) &&
                        (entryTitle.Contains(targetTrack, StringComparison.OrdinalIgnoreCase) || targetTrack.Contains(entryTitle, StringComparison.OrdinalIgnoreCase));

                    if (!exactTrack && !partialTrack) continue;

                    if (exactArtist && exactTrack &&
                        (string.IsNullOrEmpty(targetAlbum) || string.Equals(albumTitle, targetAlbum, StringComparison.OrdinalIgnoreCase)))
                    {
                        return new TrackMetadataResult(duration, albumTitle);
                    }

                    int score = 0;
                    score += exactArtist ? 4 : 1;
                    score += exactTrack ? 4 : 1;

                    if (!string.IsNullOrEmpty(targetAlbum) && string.Equals(albumTitle, targetAlbum, StringComparison.OrdinalIgnoreCase))
                    {
                        score += 3;
                    }

                    if (duration.HasValue) score += 1;

                    candidates.Add((score, duration, albumTitle));
                }

                if (candidates.Count > 0)
                {
                    candidates.Sort((a, b) => b.Score.CompareTo(a.Score));
                    return new TrackMetadataResult(candidates[0].Duration, candidates[0].Album);
                }
            }
            catch
            {
            }

            return null;
        }

        private async Task<string?> SearchAlbumCoreAsync(string artist, string album)
        {
            try
            {
                var q = $"{Clean(album)} {Clean(artist)}".Trim();
                if (string.IsNullOrEmpty(q)) return null;

                var url = $"{BaseUrl}/search/album?q={Uri.EscapeDataString(q)}";
                var json = await FetchJsonAsync(url);
                if (string.IsNullOrEmpty(json)) return null;

                using var doc = JsonDocument.Parse(json);
                if (!doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
                    return null;

                var cands = new List<(int score, string cover)>();
                var targetArtist = artist.Trim();
                var targetAlbum = album.Trim();

                foreach (var el in data.EnumerateArray())
                {
                    string? cov = null;
                    if (el.TryGetProperty("cover_big", out var cbProp))
                        cov = cbProp.GetString();
                    if (string.IsNullOrWhiteSpace(cov) && el.TryGetProperty("cover_medium", out var cmProp))
                        cov = cmProp.GetString();
                    if (string.IsNullOrWhiteSpace(cov) && el.TryGetProperty("cover", out var cProp))
                        cov = cProp.GetString();

                    if (IsPlaceholder(cov) || string.IsNullOrWhiteSpace(cov)) continue;

                    var itemTitle = el.TryGetProperty("title", out var tProp) ? tProp.GetString() ?? "" : "";
                    var itemArtist = el.TryGetProperty("artist", out var aProp) && aProp.TryGetProperty("name", out var nProp) ? nProp.GetString() ?? "" : "";

                    bool matchArt = !string.IsNullOrWhiteSpace(targetArtist) && string.Equals(itemArtist.Trim(), targetArtist, StringComparison.OrdinalIgnoreCase);
                    bool partialArt = !string.IsNullOrWhiteSpace(targetArtist) && !string.IsNullOrWhiteSpace(itemArtist) &&
                        (itemArtist.Contains(targetArtist, StringComparison.OrdinalIgnoreCase) || targetArtist.Contains(itemArtist, StringComparison.OrdinalIgnoreCase));

                    if (!matchArt && !partialArt) continue;

                    bool matchAlb = !string.IsNullOrWhiteSpace(targetAlbum) && string.Equals(itemTitle.Trim(), targetAlbum, StringComparison.OrdinalIgnoreCase);

                    if (matchArt && matchAlb)
                    {
                        return cov;
                    }

                    int sc = 0;
                    if (matchArt) sc += 5;
                    else if (partialArt) sc += 2;

                    if (matchAlb) sc += 5;
                    else if (!string.IsNullOrWhiteSpace(targetAlbum) && (itemTitle.Contains(targetAlbum, StringComparison.OrdinalIgnoreCase) || targetAlbum.Contains(itemTitle, StringComparison.OrdinalIgnoreCase))) sc += 2;

                    if (sc > 0)
                    {
                        cands.Add((sc, cov));
                    }
                }

                if (cands.Count > 0)
                {
                    cands.Sort((a, b) => b.score.CompareTo(a.score));
                    if (cands[0].score > 0)
                        return cands[0].cover;
                }
            }
            catch
            {
            }
            return null;
        }

        private async Task<string?> SearchTrackCoreAsync(string artist, string track, string? album)
        {
            try
            {
                var q = $"{Clean(track)} {Clean(artist)}".Trim();
                if (string.IsNullOrEmpty(q)) return null;

                var url = $"{BaseUrl}/search/track?q={Uri.EscapeDataString(q)}";
                var json = await FetchJsonAsync(url);
                if (string.IsNullOrEmpty(json)) return null;

                using var doc = JsonDocument.Parse(json);
                if (!doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
                    return null;

                var cands = new List<(int score, string cover)>();
                var targetArtist = artist.Trim();
                var targetTrack = track.Trim();
                var targetAlbum = album?.Trim() ?? string.Empty;

                foreach (var el in data.EnumerateArray())
                {
                    string? cov = null;
                    string albTitle = "";
                    if (el.TryGetProperty("album", out var albProp))
                    {
                        if (albProp.TryGetProperty("cover_big", out var cbProp))
                            cov = cbProp.GetString();
                        if (string.IsNullOrWhiteSpace(cov) && albProp.TryGetProperty("cover_medium", out var cmProp))
                            cov = cmProp.GetString();
                        if (string.IsNullOrWhiteSpace(cov) && albProp.TryGetProperty("cover", out var cProp))
                            cov = cProp.GetString();
                        if (albProp.TryGetProperty("title", out var atProp))
                            albTitle = atProp.GetString() ?? "";
                    }

                    if (string.IsNullOrWhiteSpace(cov) && el.TryGetProperty("cover_big", out var tcbProp))
                        cov = tcbProp.GetString();
                    if (string.IsNullOrWhiteSpace(cov) && el.TryGetProperty("cover_medium", out var tcmProp))
                        cov = tcmProp.GetString();

                    if (IsPlaceholder(cov) || string.IsNullOrWhiteSpace(cov)) continue;

                    var itemTitle = el.TryGetProperty("title", out var tProp) ? tProp.GetString() ?? "" : "";
                    var itemArtist = el.TryGetProperty("artist", out var aProp) && aProp.TryGetProperty("name", out var nProp) ? nProp.GetString() ?? "" : "";

                    bool matchArt = !string.IsNullOrWhiteSpace(targetArtist) && string.Equals(itemArtist.Trim(), targetArtist, StringComparison.OrdinalIgnoreCase);
                    bool partialArt = !string.IsNullOrWhiteSpace(targetArtist) && !string.IsNullOrWhiteSpace(itemArtist) &&
                        (itemArtist.Contains(targetArtist, StringComparison.OrdinalIgnoreCase) || targetArtist.Contains(itemArtist, StringComparison.OrdinalIgnoreCase));

                    if (!matchArt && !partialArt) continue;

                    bool matchTrk = !string.IsNullOrWhiteSpace(targetTrack) && string.Equals(itemTitle.Trim(), targetTrack, StringComparison.OrdinalIgnoreCase);
                    bool partialTrk = !string.IsNullOrWhiteSpace(targetTrack) && !string.IsNullOrWhiteSpace(itemTitle) &&
                        (itemTitle.Contains(targetTrack, StringComparison.OrdinalIgnoreCase) || targetTrack.Contains(itemTitle, StringComparison.OrdinalIgnoreCase));

                    if (matchArt && matchTrk)
                    {
                        if (string.IsNullOrEmpty(targetAlbum) || string.Equals(albTitle.Trim(), targetAlbum, StringComparison.OrdinalIgnoreCase))
                        {
                            return cov;
                        }
                    }

                    int sc = 0;
                    if (matchArt) sc += 4;
                    else if (partialArt) sc += 1;

                    if (matchTrk) sc += 4;
                    else if (partialTrk) sc += 1;

                    if (!string.IsNullOrEmpty(targetAlbum) && string.Equals(albTitle.Trim(), targetAlbum, StringComparison.OrdinalIgnoreCase))
                        sc += 3;

                    if (sc > 0)
                    {
                        cands.Add((sc, cov));
                    }
                }

                if (cands.Count > 0)
                {
                    cands.Sort((a, b) => b.score.CompareTo(a.score));
                    if (cands[0].score > 0)
                        return cands[0].cover;
                }
            }
            catch
            {
            }
            return null;
        }
    }
}
