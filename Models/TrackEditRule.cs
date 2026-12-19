using System;

namespace FluentScrobbler.Models
{
    public sealed class TrackEditRule
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string OriginalTrack { get; set; } = string.Empty;
        public string OriginalArtist { get; set; } = string.Empty;
        public string Track { get; set; } = string.Empty;
        public string Artist { get; set; } = string.Empty;
        public string Album { get; set; } = string.Empty;
        public string AlbumArtist { get; set; } = string.Empty;
        public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    }
}
