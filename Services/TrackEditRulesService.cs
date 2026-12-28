using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading;
using FluentScrobbler.Models;

namespace FluentScrobbler.Services
{
    public sealed class TrackEditRulesService
    {
        private static readonly Lazy<TrackEditRulesService> _lazy = new(() => new TrackEditRulesService());
        public static TrackEditRulesService Instance => _lazy.Value;

        private static readonly string FilePath = Path.Combine(AppInfoService.AppDataPath, "track_edit_rules.json");
        private readonly Lock _lock = new();
        private readonly List<TrackEditRule> _rules = new();
        private readonly Dictionary<string, TrackEditRule> _lookup = new(StringComparer.OrdinalIgnoreCase);

        public event EventHandler? TrackEditRulesChanged;

        private TrackEditRulesService()
        {
            Load();
        }

        private static string CreateKey(string artist, string track)
        {
            return $"{artist.Trim().ToLowerInvariant()}|{track.Trim().ToLowerInvariant()}";
        }

        public TrackEditRule? FindRule(string? artist, string? track)
        {
            if (string.IsNullOrWhiteSpace(track)) return null;
            string key = CreateKey(artist ?? string.Empty, track);
            lock (_lock)
            {
                return _lookup.TryGetValue(key, out var rule) ? rule : null;
            }
        }

        public (string Track, string Artist, string Album, string AlbumArtist) Apply(
            string track,
            string artist,
            string album,
            string albumArtist)
        {
            var rule = FindRule(artist, track);
            if (rule == null)
            {
                return (track, artist, album, albumArtist);
            }

            string finalTrack = !string.IsNullOrWhiteSpace(rule.Track) ? rule.Track : track;
            string finalArtist = !string.IsNullOrWhiteSpace(rule.Artist) ? rule.Artist : artist;
            return (finalTrack, finalArtist, rule.Album, rule.AlbumArtist);
        }

        public void SaveRule(
            string originalTrack,
            string originalArtist,
            string track,
            string artist,
            string album,
            string albumArtist)
        {
            if (string.IsNullOrWhiteSpace(originalTrack)) return;

            string cleanOrigTrack = originalTrack.Trim();
            string cleanOrigArtist = originalArtist.Trim();
            string cleanTrack = string.IsNullOrWhiteSpace(track) ? cleanOrigTrack : track.Trim();
            string cleanArtist = string.IsNullOrWhiteSpace(artist) ? cleanOrigArtist : artist.Trim();
            string cleanAlbum = album.Trim();
            string cleanAlbumArtist = albumArtist.Trim();
            string key = CreateKey(cleanOrigArtist, cleanOrigTrack);

            lock (_lock)
            {
                if (_lookup.TryGetValue(key, out var existing))
                {
                    existing.Track = cleanTrack;
                    existing.Artist = cleanArtist;
                    existing.Album = cleanAlbum;
                    existing.AlbumArtist = cleanAlbumArtist;
                }
                else
                {
                    var rule = new TrackEditRule
                    {
                        OriginalTrack = cleanOrigTrack,
                        OriginalArtist = cleanOrigArtist,
                        Track = cleanTrack,
                        Artist = cleanArtist,
                        Album = cleanAlbum,
                        AlbumArtist = cleanAlbumArtist
                    };
                    _rules.Add(rule);
                    _lookup[key] = rule;
                }

                SaveLocked();
            }

            TrackEditRulesChanged?.Invoke(this, EventArgs.Empty);
        }

        public void RemoveRule(string id)
        {
            bool changed = false;
            lock (_lock)
            {
                int index = _rules.FindIndex(r => r.Id == id);
                if (index >= 0)
                {
                    var rule = _rules[index];
                    _rules.RemoveAt(index);
                    _lookup.Remove(CreateKey(rule.OriginalArtist, rule.OriginalTrack));
                    changed = true;
                    SaveLocked();
                }
            }

            if (changed)
            {
                TrackEditRulesChanged?.Invoke(this, EventArgs.Empty);
            }
        }

        public IReadOnlyList<TrackEditRule> GetRules()
        {
            lock (_lock)
            {
                return _rules.ToArray();
            }
        }

        private void Load()
        {
            lock (_lock)
            {
                _rules.Clear();
                _lookup.Clear();

                if (!File.Exists(FilePath)) return;

                try
                {
                    string json = File.ReadAllText(FilePath);
                    var items = JsonSerializer.Deserialize(json, AppJsonContext.Default.ListTrackEditRule);
                    if (items != null)
                    {
                        foreach (var item in items)
                        {
                            if (string.IsNullOrWhiteSpace(item.OriginalTrack)) continue;
                            item.OriginalTrack = item.OriginalTrack.Trim();
                            item.OriginalArtist = item.OriginalArtist.Trim();
                            item.Track = item.Track.Trim();
                            item.Artist = item.Artist.Trim();
                            item.Album = item.Album.Trim();
                            item.AlbumArtist = item.AlbumArtist.Trim();
                            _rules.Add(item);
                            _lookup[CreateKey(item.OriginalArtist, item.OriginalTrack)] = item;
                        }
                    }
                }
                catch (Exception ex)
                {
                    LogService.LogError("[TrackEditRules] Failed to load rules", ex);
                }
            }
        }

        private void SaveLocked()
        {
            try
            {
                Directory.CreateDirectory(AppInfoService.AppDataPath);
                string tempPath = FilePath + ".tmp";
                string json = JsonSerializer.Serialize(_rules, AppJsonContext.Default.ListTrackEditRule);
                File.WriteAllText(tempPath, json);

                if (File.Exists(FilePath))
                {
                    File.Replace(tempPath, FilePath, null);
                }
                else
                {
                    File.Move(tempPath, FilePath);
                }
            }
            catch (Exception ex)
            {
                LogService.LogError("[TrackEditRules] Failed to save rules", ex);
            }
        }
    }
}
