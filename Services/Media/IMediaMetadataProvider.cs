using System;
using System.Threading.Tasks;

namespace FluentScrobbler.Services.Media
{
    public readonly record struct TrackMetadataResult(TimeSpan? Duration, string? Album);

    public interface IMediaMetadataProvider
    {
        string Name { get; }
        bool IsAvailable { get; }
        Task<string?> GetAlbumArtUrlAsync(string artist, string album);
        Task<string?> GetTrackArtUrlAsync(string artist, string track, string? album = null);
        Task<TrackMetadataResult?> GetTrackMetadataAsync(string artist, string track, string? album = null);
    }
}
