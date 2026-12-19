using System;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using FluentScrobbler.Services;

namespace FluentScrobbler.Models
{
    public class ScrobbleItem : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler? PropertyChanged;

        private void OnPropertyChanged([CallerMemberName] string? name = null)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

        public string TrackName { get; set; } = string.Empty;
        public string ArtistName { get; set; } = string.Empty;
        public string AlbumName { get; set; } = string.Empty;

        private string _coverUrl = string.Empty;
        public string CoverUrl
        {
            get => _coverUrl;
            set
            {
                if (_coverUrl != value)
                {
                    _coverUrl = value;
                    OnPropertyChanged();
                }
            }
        }

        public int ScrobbleCount { get; set; }
        public DateTime Timestamp { get; set; }
        public bool IsNowPlaying { get; set; }
        public bool IsFavorite { get; set; }
        public string? RecordingMsid { get; set; }
        public string? RecordingMbid { get; set; }

        public string TimeFormatted => IsNowPlaying
            ? LocalizationService.GetString("Time_ScrobblingNow")
            : FormatTimeAgo(Timestamp);
        public string ScrobbleCountText => LocalizationService.Format("Common_ManyScrobbles", ScrobbleCount);

        private static string FormatTimeAgo(DateTime dt)
        {
            var span = DateTime.Now - dt;
            if (span.TotalMinutes < 1) return LocalizationService.GetString("Time_JustNow");
            if (span.TotalMinutes < 60) return LocalizationService.Format("Time_MinutesAgo", (int)span.TotalMinutes);
            if (span.TotalHours < 24) return LocalizationService.Format("Time_HoursAgo", (int)span.TotalHours);
            return dt.ToString("MMM dd, HH:mm");
        }
    }
}