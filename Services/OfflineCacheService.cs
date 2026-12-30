using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using SQLite;
using FluentScrobbler.Models;

namespace FluentScrobbler.Services
{
    public class OfflineCacheService
    {
        private static readonly Lazy<OfflineCacheService> _instance = new(() => new OfflineCacheService());
        public static OfflineCacheService Instance => _instance.Value;

        private readonly SQLiteAsyncConnection _db;
        private readonly Task _initTask;
        
        private OfflineCacheService()
        {
            var dbPath = Path.Combine(AppInfoService.AppDataPath, "Data", "offline_cache.db");
            var dir = Path.GetDirectoryName(dbPath);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
            {
                Directory.CreateDirectory(dir);
            }
            
            _db = new SQLiteAsyncConnection(dbPath);
            _initTask = _db.CreateTableAsync<ScrobbleEntry>();
        }

        public async Task AddScrobbleAsync(string track, string artist, string album, long timestamp, string provider = "Last.fm")
        {
            if (string.IsNullOrWhiteSpace(track) || string.IsNullOrWhiteSpace(artist))
            {
                return;
            }

            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            if (timestamp <= 0 || (now - timestamp) > 1209600 || timestamp > now + 3600)
            {
                return;
            }

            string targetProvider = string.IsNullOrWhiteSpace(provider) ? "Last.fm" : provider;

            await _initTask;
            var existing = await _db.Table<ScrobbleEntry>()
                                    .Where(s => s.Status == "Pending" && s.Track == track && s.Artist == artist && s.Provider == targetProvider)
                                    .ToListAsync();
            if (existing.Any(e => Math.Abs(e.Timestamp - timestamp) <= 60))
            {
                return;
            }

            var entry = new ScrobbleEntry
            {
                Track = track,
                Artist = artist,
                Album = album,
                Timestamp = timestamp,
                Provider = targetProvider,
                Status = "Pending"
            };
            await _db.InsertAsync(entry);
        }

        public async Task<List<ScrobbleEntry>> GetPendingScrobblesAsync(int limit = 50)
        {
            await _initTask;
            return await _db.Table<ScrobbleEntry>()
                            .Where(s => s.Status == "Pending")
                            .OrderBy(s => s.Timestamp)
                            .Take(limit)
                            .ToListAsync();
        }

        public async Task<List<ScrobbleEntry>> GetPendingScrobblesByProviderAsync(string provider, int limit = 50)
        {
            await _initTask;
            if (string.Equals(provider, "Last.fm", StringComparison.OrdinalIgnoreCase))
            {
                return await _db.Table<ScrobbleEntry>()
                                .Where(s => s.Status == "Pending" && (s.Provider == "Last.fm" || s.Provider == null || s.Provider == ""))
                                .OrderBy(s => s.Timestamp)
                                .Take(limit)
                                .ToListAsync();
            }

            return await _db.Table<ScrobbleEntry>()
                            .Where(s => s.Status == "Pending" && s.Provider == provider)
                            .OrderBy(s => s.Timestamp)
                            .Take(limit)
                            .ToListAsync();
        }

        public async Task RemoveScrobbleAsync(int id)
        {
            await _initTask;
            await _db.DeleteAsync<ScrobbleEntry>(id);
        }

        public async Task RemoveScrobblesAsync(IEnumerable<int> ids)
        {
            var idList = ids as List<int> ?? ids.ToList();
            if (idList.Count == 0) return;

            await _initTask;
            await _db.RunInTransactionAsync(conn =>
            {
                foreach (var id in idList)
                {
                    conn.Delete<ScrobbleEntry>(id);
                }
            });
        }

        public async Task<int> PurgeExpiredScrobblesAsync(long cutoffTimestamp)
        {
            await _initTask;
            return await _db.ExecuteAsync("DELETE FROM ScrobbleEntries WHERE Timestamp < ?", cutoffTimestamp);
        }

        private sealed class ProviderPendingCount
        {
            public string Provider { get; set; } = string.Empty;
            public int Count { get; set; }
        }

        public async Task<int> GetPendingCountAsync()
        {
            await _initTask;
            return await _db.Table<ScrobbleEntry>().Where(s => s.Status == "Pending").CountAsync();
        }

        public async Task<Dictionary<string, int>> GetPendingCountsByProviderAsync()
        {
            await _initTask;
            var rows = await _db.QueryAsync<ProviderPendingCount>(
                "SELECT CASE WHEN Provider IS NULL OR Provider = '' THEN 'Last.fm' ELSE Provider END AS Provider, COUNT(*) AS Count FROM ScrobbleEntries WHERE Status = 'Pending' GROUP BY CASE WHEN Provider IS NULL OR Provider = '' THEN 'Last.fm' ELSE Provider END");

            var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var row in rows)
            {
                if (row.Count > 0)
                {
                    counts[row.Provider] = row.Count;
                }
            }
            return counts;
        }

        public async Task ClearCacheAsync()
        {
            await _initTask;
            await _db.DeleteAllAsync<ScrobbleEntry>();
        }
    }
}
