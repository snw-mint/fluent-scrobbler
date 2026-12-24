using System;
using System.Collections.Concurrent;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using SQLite;
using FluentScrobbler.Services;

namespace FluentScrobbler.Services.Media
{
    [Table("CoverCache")]
    public class CoverCacheEntry
    {
        [PrimaryKey]
        public string CacheKey { get; set; } = string.Empty;
        public string RemoteUrl { get; set; } = string.Empty;
        public string LocalPath { get; set; } = string.Empty;
        public DateTime LastAccessedUtc { get; set; }
    }

    public class CoverCacheService
    {
        private static readonly Lazy<CoverCacheService> _inst = new(() => new CoverCacheService());
        public static CoverCacheService Instance => _inst.Value;

        private readonly string _dir;
        private readonly SQLiteAsyncConnection _db;
        private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(15) };
        private readonly ConcurrentDictionary<string, Task<bool>> _inFlightDownloads = new(StringComparer.OrdinalIgnoreCase);
        private readonly Task _initTask;

        private CoverCacheService()
        {
            _dir = Path.Combine(AppInfoService.AppDataPath, "Cache", "Covers");
            if (!Directory.Exists(_dir))
            {
                Directory.CreateDirectory(_dir);
            }

            var dbDir = Path.Combine(AppInfoService.AppDataPath, "Data");
            if (!Directory.Exists(dbDir))
            {
                Directory.CreateDirectory(dbDir);
            }

            var dbPath = Path.Combine(dbDir, "covers_cache.db");
            _db = new SQLiteAsyncConnection(dbPath);
            _initTask = _db.CreateTableAsync<CoverCacheEntry>();

            _ = Task.Run(CleanExpiredCacheAsync);
        }

        public async Task<(string? LocalUri, string? RemoteUrl)> GetCachedAsync(string key)
        {
            try
            {
                await _initTask;
                var entry = await _db.Table<CoverCacheEntry>().Where(x => x.CacheKey == key).FirstOrDefaultAsync();
                if (entry != null && File.Exists(entry.LocalPath))
                {
                    if (!IsValidImageFile(entry.LocalPath))
                    {
                        TryDeleteFile(entry.LocalPath);
                        await _db.DeleteAsync(entry);
                        return (null, null);
                    }

                    var now = DateTime.UtcNow;
                    entry.LastAccessedUtc = now;
                    await _db.UpdateAsync(entry);
                    try { File.SetLastWriteTimeUtc(entry.LocalPath, now); } catch { }
                    return (new Uri(entry.LocalPath).AbsoluteUri, entry.RemoteUrl);
                }
            }
            catch
            {
            }
            return (null, null);
        }

        public async Task<(string? LocalUri, string? RemoteUrl)> SaveAndCacheAsync(string key, string remoteUrl)
        {
            try
            {
                await _initTask;
                var hash = Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes(remoteUrl))).ToLowerInvariant();
                var path = Path.Combine(_dir, $"{hash}.jpg");

                if (!IsValidImageFile(path))
                {
                    bool downloaded = await EnsureDownloadedAsync(hash, path, remoteUrl);
                    if (!downloaded)
                    {
                        return (null, null);
                    }
                }

                var now = DateTime.UtcNow;
                try { File.SetLastWriteTimeUtc(path, now); } catch { }

                var entry = new CoverCacheEntry
                {
                    CacheKey = key,
                    RemoteUrl = remoteUrl,
                    LocalPath = path,
                    LastAccessedUtc = now
                };
                await _db.InsertOrReplaceAsync(entry);
                return (new Uri(path).AbsoluteUri, remoteUrl);
            }
            catch
            {
            }
            return (null, null);
        }

        private Task<bool> EnsureDownloadedAsync(string hash, string targetPath, string remoteUrl)
        {
            return _inFlightDownloads.GetOrAdd(hash, async key =>
            {
                try
                {
                    if (IsValidImageFile(targetPath)) return true;

                    using var response = await _http.GetAsync(remoteUrl, HttpCompletionOption.ResponseContentRead);
                    if (!response.IsSuccessStatusCode) return false;

                    byte[] bytes = await response.Content.ReadAsByteArrayAsync();
                    if (!IsValidImageBytes(bytes)) return false;

                    string tempPath = Path.Combine(_dir, $"{key}.{Guid.NewGuid():N}.tmp");
                    try
                    {
                        await File.WriteAllBytesAsync(tempPath, bytes);
                        File.Move(tempPath, targetPath, overwrite: true);
                        return true;
                    }
                    finally
                    {
                        TryDeleteFile(tempPath);
                    }
                }
                catch
                {
                    return false;
                }
                finally
                {
                    _inFlightDownloads.TryRemove(key, out _);
                }
            });
        }

        private static bool IsValidImageFile(string path)
        {
            try
            {
                if (!File.Exists(path)) return false;
                var info = new FileInfo(path);
                if (info.Length < 12) return false;

                using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                byte[] header = new byte[12];
                if (fs.Read(header, 0, header.Length) < 12) return false;

                if (header[0] == 0xFF && header[1] == 0xD8)
                {
                    int tailLen = (int)Math.Min(16, info.Length);
                    byte[] tail = new byte[tailLen];
                    fs.Seek(-tailLen, SeekOrigin.End);
                    int read = fs.Read(tail, 0, tailLen);
                    return ContainsJpegEoi(tail, read);
                }

                if (IsPngHeader(header))
                {
                    int tailLen = (int)Math.Min(16, info.Length);
                    byte[] tail = new byte[tailLen];
                    fs.Seek(-tailLen, SeekOrigin.End);
                    int read = fs.Read(tail, 0, tailLen);
                    return ContainsPngIend(tail, read);
                }

                if (IsWebpHeader(header))
                {
                    return true;
                }

                return false;
            }
            catch
            {
                return false;
            }
        }

        private static bool IsValidImageBytes(byte[] bytes)
        {
            if (bytes.Length < 12) return false;

            if (bytes[0] == 0xFF && bytes[1] == 0xD8)
            {
                int start = Math.Max(0, bytes.Length - 16);
                for (int i = bytes.Length - 2; i >= start; i--)
                {
                    if (bytes[i] == 0xFF && bytes[i + 1] == 0xD9) return true;
                }
                return false;
            }

            if (IsPngHeader(bytes))
            {
                int start = Math.Max(0, bytes.Length - 16);
                for (int i = bytes.Length - 8; i >= start; i--)
                {
                    if (bytes[i] == 0x49 && bytes[i + 1] == 0x45 && bytes[i + 2] == 0x4E && bytes[i + 3] == 0x44)
                    {
                        return true;
                    }
                }
                return false;
            }

            return IsWebpHeader(bytes);
        }

        private static bool ContainsJpegEoi(byte[] buffer, int length)
        {
            for (int i = length - 2; i >= 0; i--)
            {
                if (buffer[i] == 0xFF && buffer[i + 1] == 0xD9) return true;
            }
            return false;
        }

        private static bool ContainsPngIend(byte[] buffer, int length)
        {
            for (int i = length - 4; i >= 0; i--)
            {
                if (buffer[i] == 0x49 && buffer[i + 1] == 0x45 && buffer[i + 2] == 0x4E && buffer[i + 3] == 0x44)
                {
                    return true;
                }
            }
            return false;
        }

        private static bool IsPngHeader(byte[] header)
        {
            return header[0] == 0x89 && header[1] == 0x50 && header[2] == 0x4E && header[3] == 0x47
                && header[4] == 0x0D && header[5] == 0x0A && header[6] == 0x1A && header[7] == 0x0A;
        }

        private static bool IsWebpHeader(byte[] header)
        {
            return header[0] == 0x52 && header[1] == 0x49 && header[2] == 0x46 && header[3] == 0x46
                && header[8] == 0x57 && header[9] == 0x45 && header[10] == 0x42 && header[11] == 0x50;
        }

        private static void TryDeleteFile(string path)
        {
            try
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
            catch
            {
            }
        }

        public async Task CleanExpiredCacheAsync()
        {
            try
            {
                await _initTask;
                var cutoff = DateTime.UtcNow.AddDays(-3);
                var expired = await _db.Table<CoverCacheEntry>().Where(x => x.LastAccessedUtc < cutoff).ToListAsync();

                foreach (var entry in expired)
                {
                    TryDeleteFile(entry.LocalPath);
                    await _db.DeleteAsync(entry);
                }

                if (Directory.Exists(_dir))
                {
                    foreach (var f in Directory.GetFiles(_dir, "*.jpg"))
                    {
                        try
                        {
                            if (File.GetLastWriteTimeUtc(f) < cutoff)
                            {
                                File.Delete(f);
                            }
                        }
                        catch
                        {
                        }
                    }

                    foreach (var f in Directory.GetFiles(_dir, "*.tmp"))
                    {
                        TryDeleteFile(f);
                    }
                }
            }
            catch
            {
            }
        }
    }
}
