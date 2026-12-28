using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using SQLite;
using FluentScrobbler.Models;

namespace FluentScrobbler.Services
{
    [Table("LocalScrobbles")]
    public class LocalScrobbleRecord
    {
        [PrimaryKey, AutoIncrement]
        public int Id { get; set; }

        public string Track { get; set; } = string.Empty;

        public string Artist { get; set; } = string.Empty;

        public string Album { get; set; } = string.Empty;

        [Indexed]
        public long Timestamp { get; set; }
    }

    [Table("LovedTracks")]
    public class LovedTrackRecord
    {
        [PrimaryKey]
        public string TrackKey { get; set; } = string.Empty;

        public string Track { get; set; } = string.Empty;

        public string Artist { get; set; } = string.Empty;

        public bool IsLoved { get; set; }
    }

    public class LocalHistoryService
    {
        private static readonly Lazy<LocalHistoryService> _instance = new(() => new LocalHistoryService());
        public static LocalHistoryService Instance => _instance.Value;

        public static event EventHandler<(string Track, string Artist, bool IsLoved)>? TrackLoveChanged;

        private readonly SQLiteAsyncConnection _db;
        private readonly Task _initTask;
        private readonly ConcurrentDictionary<string, bool> _loveCache = new(StringComparer.OrdinalIgnoreCase);

        private LocalHistoryService()
        {
            var dbPath = Path.Combine(AppInfoService.AppDataPath, "Data", "local_history.db");
            var dir = Path.GetDirectoryName(dbPath);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
            {
                Directory.CreateDirectory(dir);
            }

            _db = new SQLiteAsyncConnection(dbPath);
            _initTask = InitializeAsync();
        }

        private async Task InitializeAsync()
        {
            await _db.CreateTableAsync<LocalScrobbleRecord>();
            await _db.CreateTableAsync<LovedTrackRecord>();
            var loved = await _db.Table<LovedTrackRecord>().Where(x => x.IsLoved).ToListAsync();
            foreach (var item in loved)
            {
                _loveCache[item.TrackKey] = true;
            }
        }

        private static string CreateTrackKey(string track, string artist) =>
            $"{artist.Trim().ToLowerInvariant()}|{track.Trim().ToLowerInvariant()}";

        public async Task RecordScrobbleAsync(string track, string artist, string album, long timestamp)
        {
            if (string.IsNullOrWhiteSpace(track) || string.IsNullOrWhiteSpace(artist)) return;

            await _initTask;
            long minTs = timestamp - 60;
            long maxTs = timestamp + 60;

            var recent = await _db.Table<LocalScrobbleRecord>()
                                  .Where(s => s.Timestamp >= minTs && s.Timestamp <= maxTs && s.Track == track && s.Artist == artist)
                                  .FirstOrDefaultAsync();
            if (recent != null) return;

            await _db.InsertAsync(new LocalScrobbleRecord
            {
                Track = track.Trim(),
                Artist = artist.Trim(),
                Album = album.Trim(),
                Timestamp = timestamp
            });
        }

        public async Task UpdateTrackMetadataAsync(string originalTrack, string originalArtist, string newTrack, string newArtist, string newAlbum)
        {
            if (string.IsNullOrWhiteSpace(originalTrack) || string.IsNullOrWhiteSpace(originalArtist)) return;

            await _initTask;
            string cleanOrigTrack = originalTrack.Trim();
            string cleanOrigArtist = originalArtist.Trim();
            string cleanTrack = string.IsNullOrWhiteSpace(newTrack) ? cleanOrigTrack : newTrack.Trim();
            string cleanArtist = string.IsNullOrWhiteSpace(newArtist) ? cleanOrigArtist : newArtist.Trim();
            string cleanAlbum = newAlbum.Trim();

            await _db.ExecuteAsync(
                "UPDATE LocalScrobbles SET Track = ?, Artist = ?, Album = ? WHERE lower(Track) = lower(?) AND lower(Artist) = lower(?)",
                cleanTrack,
                cleanArtist,
                cleanAlbum,
                cleanOrigTrack,
                cleanOrigArtist);
        }

        public async Task<List<ScrobbleTrack>> GetRecentScrobblesAsync(int limit = 50, long? fromTimestamp = null)
        {
            await _initTask;
            var query = _db.Table<LocalScrobbleRecord>();
            if (fromTimestamp.HasValue)
            {
                long ts = fromTimestamp.Value;
                query = query.Where(s => s.Timestamp >= ts);
            }

            var records = await query.OrderByDescending(s => s.Timestamp)
                                     .Take(limit)
                                     .ToListAsync();

            return records.Select(r => new ScrobbleTrack
            {
                Name = r.Track,
                Artist = r.Artist,
                Album = r.Album,
                PlayedAt = DateTimeOffset.FromUnixTimeSeconds(r.Timestamp),
                IsLoved = GetCachedLove(r.Track, r.Artist)
            }).ToList();
        }

        public async Task<int> GetTotalCountAsync()
        {
            await _initTask;
            return await _db.Table<LocalScrobbleRecord>().CountAsync();
        }

        public async Task<int> GetCountSinceAsync(long fromTimestamp)
        {
            await _initTask;
            return await _db.Table<LocalScrobbleRecord>()
                            .Where(s => s.Timestamp >= fromTimestamp)
                            .CountAsync();
        }

        public bool GetCachedLove(string track, string artist)
        {
            if (string.IsNullOrWhiteSpace(track) || string.IsNullOrWhiteSpace(artist)) return false;
            return _loveCache.TryGetValue(CreateTrackKey(track, artist), out bool isLoved) && isLoved;
        }

        public async Task<bool> IsTrackLovedAsync(string track, string artist)
        {
            if (string.IsNullOrWhiteSpace(track) || string.IsNullOrWhiteSpace(artist)) return false;
            await _initTask;
            return GetCachedLove(track, artist);
        }

        public async Task SetTrackLovedAsync(string track, string artist, bool isLoved)
        {
            if (string.IsNullOrWhiteSpace(track) || string.IsNullOrWhiteSpace(artist)) return;

            await _initTask;
            string key = CreateTrackKey(track, artist);
            _loveCache[key] = isLoved;

            await _db.InsertOrReplaceAsync(new LovedTrackRecord
            {
                TrackKey = key,
                Track = track.Trim(),
                Artist = artist.Trim(),
                IsLoved = isLoved
            });

            TrackLoveChanged?.Invoke(this, (track.Trim(), artist.Trim(), isLoved));
        }

        public async Task<(List<LocalScrobbleRecord> Scrobbles, List<LovedTrackRecord> Loved)> ExportAllAsync()
        {
            await _initTask;
            var scrobbles = await _db.Table<LocalScrobbleRecord>().OrderBy(s => s.Timestamp).ToListAsync();
            var loved = await _db.Table<LovedTrackRecord>().Where(x => x.IsLoved).ToListAsync();
            return (scrobbles, loved);
        }

        public async Task ImportRecordsAsync(List<LocalScrobbleRecord>? scrobbles, List<LovedTrackRecord>? loved)
        {
            await _initTask;

            if (scrobbles != null && scrobbles.Count > 0)
            {
                var existing = await _db.Table<LocalScrobbleRecord>().ToListAsync();
                var existingKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var e in existing)
                {
                    existingKeys.Add($"{e.Artist.Trim()}|{e.Track.Trim()}|{e.Timestamp / 60}");
                }

                var toInsert = new List<LocalScrobbleRecord>();
                foreach (var item in scrobbles)
                {
                    if (string.IsNullOrWhiteSpace(item.Track) || string.IsNullOrWhiteSpace(item.Artist) || item.Timestamp <= 0)
                        continue;

                    string key = $"{item.Artist.Trim()}|{item.Track.Trim()}|{item.Timestamp / 60}";
                    if (existingKeys.Add(key))
                    {
                        toInsert.Add(new LocalScrobbleRecord
                        {
                            Track = item.Track.Trim(),
                            Artist = item.Artist.Trim(),
                            Album = item.Album?.Trim() ?? string.Empty,
                            Timestamp = item.Timestamp
                        });
                    }
                }

                if (toInsert.Count > 0)
                {
                    await _db.InsertAllAsync(toInsert);
                }
            }

            if (loved != null && loved.Count > 0)
            {
                foreach (var item in loved)
                {
                    if (string.IsNullOrWhiteSpace(item.Track) || string.IsNullOrWhiteSpace(item.Artist) || !item.IsLoved)
                        continue;

                    string key = CreateTrackKey(item.Track, item.Artist);
                    _loveCache[key] = true;
                    await _db.InsertOrReplaceAsync(new LovedTrackRecord
                    {
                        TrackKey = key,
                        Track = item.Track.Trim(),
                        Artist = item.Artist.Trim(),
                        IsLoved = true
                    });
                }
            }
        }
    }
}
