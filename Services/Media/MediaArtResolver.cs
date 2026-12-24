using System;
using System.Collections.Concurrent;
using System.Threading.Tasks;

namespace FluentScrobbler.Services.Media
{
    public class MediaArtResolver
    {
        private static readonly IMediaMetadataProvider[] Providers =
        [
            new ItunesService(),
            new ListenBrainzService(),
            new DeezerService()
        ];

        private readonly CoverCacheService _cache = CoverCacheService.Instance;
        private static readonly ConcurrentDictionary<string, (string LocalUri, string RemoteUrl)> _mem = new(StringComparer.OrdinalIgnoreCase);
        private static readonly ConcurrentDictionary<string, Task<(string? LocalUri, string? RemoteUrl)>> _inFlightArt = new(StringComparer.OrdinalIgnoreCase);
        private static readonly ConcurrentDictionary<string, (TimeSpan? Duration, string? Album)?> _metadataMem = new(StringComparer.OrdinalIgnoreCase);

        public async Task<string?> ResolveAlbumArtAsync(string artist, string album, string? trackTitle = null, string? lastFmArtUrl = null)
        {
            var res = await ResolveArtCoreAsync(artist, album, trackTitle);
            return res.LocalUri;
        }

        public async Task<string?> ResolveRemoteArtUrlAsync(string artist, string album, string? trackTitle = null)
        {
            var res = await ResolveArtCoreAsync(artist, album, trackTitle);
            return res.RemoteUrl;
        }

        public async Task<(TimeSpan? Duration, string? Album)?> ResolveTrackMetadataAsync(string artist, string track, string? album = null)
        {
            if (string.IsNullOrWhiteSpace(artist) || string.IsNullOrWhiteSpace(track)) return null;

            string key = $"{artist.Trim()}|{track.Trim()}|{album?.Trim() ?? string.Empty}";
            if (_metadataMem.TryGetValue(key, out var cached))
            {
                return cached;
            }

            TimeSpan? resolvedDuration = null;
            string? resolvedAlbum = null;

            foreach (var provider in Providers)
            {
                if (!provider.IsAvailable) continue;

                var result = await provider.GetTrackMetadataAsync(artist, track, album);
                if (!result.HasValue) continue;

                if (!resolvedDuration.HasValue && result.Value.Duration is { } dur && dur > TimeSpan.Zero)
                {
                    resolvedDuration = dur;
                }

                if (string.IsNullOrWhiteSpace(resolvedAlbum) && !string.IsNullOrWhiteSpace(result.Value.Album))
                {
                    resolvedAlbum = result.Value.Album.Trim();
                }

                if (resolvedDuration.HasValue && !string.IsNullOrWhiteSpace(resolvedAlbum))
                {
                    break;
                }
            }

            (TimeSpan? Duration, string? Album)? finalResult = resolvedDuration.HasValue || !string.IsNullOrWhiteSpace(resolvedAlbum)
                ? (resolvedDuration, resolvedAlbum)
                : null;

            _metadataMem[key] = finalResult;
            return finalResult;
        }

        private async Task<(string? LocalUri, string? RemoteUrl)> ResolveArtCoreAsync(string artist, string album, string? trackTitle)
        {
            if (string.IsNullOrWhiteSpace(artist)) return (null, null);

            var key = !string.IsNullOrWhiteSpace(album)
                ? $"{artist.Trim()}|{album.Trim()}".ToLowerInvariant()
                : $"{artist.Trim()}||{trackTitle?.Trim()}".ToLowerInvariant();

            if (_mem.TryGetValue(key, out var m) && !string.IsNullOrEmpty(m.LocalUri))
            {
                return m;
            }

            return await _inFlightArt.GetOrAdd(key, async cacheKey =>
            {
                try
                {
                    var cached = await _cache.GetCachedAsync(cacheKey);
                    if (!string.IsNullOrEmpty(cached.LocalUri))
                    {
                        _mem[cacheKey] = (cached.LocalUri, cached.RemoteUrl ?? string.Empty);
                        return cached;
                    }

                    string? remote = null;

                    foreach (var provider in Providers)
                    {
                        if (!provider.IsAvailable) continue;

                        if (!string.IsNullOrWhiteSpace(album))
                        {
                            remote = await provider.GetAlbumArtUrlAsync(artist, album);
                        }

                        if (string.IsNullOrWhiteSpace(remote) && !string.IsNullOrWhiteSpace(trackTitle))
                        {
                            remote = await provider.GetTrackArtUrlAsync(artist, trackTitle, album);
                        }

                        if (!string.IsNullOrWhiteSpace(remote))
                        {
                            break;
                        }
                    }

                    if (!string.IsNullOrWhiteSpace(remote))
                    {
                        var saved = await _cache.SaveAndCacheAsync(cacheKey, remote);
                        if (!string.IsNullOrEmpty(saved.LocalUri))
                        {
                            _mem[cacheKey] = (saved.LocalUri, saved.RemoteUrl ?? remote);
                            return saved;
                        }
                        return (remote, remote);
                    }

                    return (null, null);
                }
                finally
                {
                    _inFlightArt.TryRemove(cacheKey, out _);
                }
            });
        }
    }
}
