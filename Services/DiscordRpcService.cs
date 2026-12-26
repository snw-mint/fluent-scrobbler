using System;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace FluentScrobbler.Services
{
    public class DiscordRpcService
    {
        public const string DisplayTypeKey = "DiscordRpcDisplayType";
        public const string Line1Key = "DiscordRpcLine1";
        public const string Line2Key = "DiscordRpcLine2";
        public const string Line3Key = "DiscordRpcLine3";
        public const string ButtonModeKey = "DiscordRpcButtonMode";

        public const int DisplayTypeAppName = 0;
        public const int DisplayTypeState = 1;
        public const int DisplayTypeDetails = 2;

        public const string DefaultLine1 = "$title";
        public const string DefaultLine2 = "$artist";
        public const string DefaultLine3 = "$album";
        public const string ButtonModeHide = "hide";
        public const string ButtonModeLastFm = "lastfm";
        public const string ButtonModeListenBrainz = "listenbrainz";
        public const string ButtonModeLibreFm = "librefm";

        private const string AppId = "1547589924251902073";
        private static readonly Lazy<DiscordRpcService> _inst = new(() => new DiscordRpcService());
        public static DiscordRpcService Instance => _inst.Value;

        private NamedPipeClientStream? _pipe;
        private readonly SemaphoreSlim _lock = new(1, 1);
        private readonly SemaphoreSlim _writeLock = new(1, 1);
        private bool _isReady;
        private DateTime _lastAttempt = DateTime.MinValue;

        public bool IsConnected => _pipe?.IsConnected == true && _isReady;

        private async Task<bool> ConnectAsync()
        {
            if (IsConnected) return true;

            if (DateTime.UtcNow - _lastAttempt < TimeSpan.FromSeconds(5))
            {
                return false;
            }
            _lastAttempt = DateTime.UtcNow;

            ClosePipe();

            var existingPipes = new System.Collections.Generic.List<string>();
            try
            {
                foreach (var pipePath in Directory.EnumerateFiles(@"\\.\pipe\", "discord-ipc-*"))
                {
                    string name = Path.GetFileName(pipePath);
                    if (!string.IsNullOrWhiteSpace(name))
                    {
                        existingPipes.Add(name);
                    }
                }
            }
            catch
            {
            }

            if (existingPipes.Count == 0)
            {
                return false;
            }

            foreach (var pipeName in existingPipes)
            {
                try
                {
                    var p = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
                    using var cts = new CancellationTokenSource(1000);
                    await p.ConnectAsync(cts.Token);

                    _pipe = p;
                    if (await HandshakeAsync())
                    {
                        _isReady = true;
                        LogService.LogInfo($"[Discord RPC] Handshake successful on {pipeName}");
                        _ = ReadLoopAsync(_pipe);
                        return true;
                    }
                    ClosePipe();
                }
                catch
                {
                    ClosePipe();
                }
            }

            return false;
        }

        private async Task<bool> HandshakeAsync()
        {
            if (_pipe == null || !_pipe.IsConnected) return false;

            string json = $"{{\"v\":1,\"client_id\":\"{AppId}\"}}";
            await WriteFrameAsync(0, json);

            using var cts = new CancellationTokenSource(3000);
            var (op, resp) = await ReadFrameAsync(_pipe, cts.Token);
            LogService.LogInfo($"[Discord RPC] Handshake response: op={op}");
            return op == 1 && resp.Contains("\"READY\"");
        }

        private async Task WriteFrameAsync(int op, string json)
        {
            var p = _pipe;
            if (p == null || !p.IsConnected)
            {
                LogService.LogWarning("[Discord RPC] WriteFrame skipped, pipe not connected");
                return;
            }

            byte[] b = Encoding.UTF8.GetBytes(json);
            byte[] buf = new byte[8 + b.Length];

            BitConverter.GetBytes(op).CopyTo(buf, 0);
            BitConverter.GetBytes(b.Length).CopyTo(buf, 4);
            Buffer.BlockCopy(b, 0, buf, 8, b.Length);

            await _writeLock.WaitAsync();
            try
            {
                if (p.IsConnected)
                {
                    await p.WriteAsync(buf, 0, buf.Length);
                    await p.FlushAsync();
                    LogService.LogInfo($"[Discord RPC] Frame written: op={op}, len={b.Length}");
                }
            }
            catch (Exception ex)
            {
                LogService.LogError("[Discord RPC] Failed writing frame to pipe", ex);
                ClosePipe();
            }
            finally
            {
                _writeLock.Release();
            }
        }

        private async Task<(int op, string payload)> ReadFrameAsync(Stream s, CancellationToken ct = default)
        {
            byte[] h = new byte[8];
            int read = 0;
            while (read < 8)
            {
                int r = await s.ReadAsync(h.AsMemory(read, 8 - read), ct);
                if (r == 0) return (-1, string.Empty);
                read += r;
            }

            int op = BitConverter.ToInt32(h, 0);
            int len = BitConverter.ToInt32(h, 4);

            if (len <= 0 || len > 1048576) return (op, string.Empty);

            byte[] b = new byte[len];
            read = 0;
            while (read < len)
            {
                int r = await s.ReadAsync(b.AsMemory(read, len - read), ct);
                if (r == 0) return (op, string.Empty);
                read += r;
            }

            return (op, Encoding.UTF8.GetString(b));
        }

        private async Task ReadLoopAsync(NamedPipeClientStream p)
        {
            try
            {
                while (p.IsConnected && _isReady)
                {
                    var (op, json) = await ReadFrameAsync(p);
                    if (op == -1 || op == 2)
                    {
                        LogService.LogInfo($"[Discord RPC] Connection closed by Discord: op={op}");
                        break;
                    }
                    if (json.Contains("\"ERROR\"", StringComparison.OrdinalIgnoreCase))
                    {
                        LogService.LogWarning($"[Discord RPC] Error response from Discord: {json}");
                    }
                    else
                    {
                        LogService.LogInfo($"[Discord RPC] Received from Discord: op={op}, len={json.Length}");
                    }
                    if (op == 3)
                    {
                        LogService.LogInfo("[Discord RPC] Received Ping, sending Pong");
                        await WriteFrameAsync(4, json);
                    }
                }
            }
            catch (Exception ex)
            {
                LogService.LogInfo($"[Discord RPC] ReadLoop ended: {ex.Message}");
            }
            finally
            {
                if (ReferenceEquals(_pipe, p))
                {
                    ClosePipe();
                }
            }
        }

        public async Task UpdateActivityAsync(
            string title,
            string artist,
            string? album,
            string? albumArtist,
            string? mediaPlayer,
            string? imgUrl,
            long? startSec = null,
            long? endSec = null,
            string? buttonLabel = null,
            string? buttonUrl = null)
        {
            LogService.LogInfo($"[Discord RPC] UpdateActivity requested: title='{title}', artist='{artist}', album='{album}', player='{mediaPlayer}', img='{imgUrl}', start={startSec}, end={endSec}");
            await _lock.WaitAsync();
            try
            {
                if (!await ConnectAsync())
                {
                    LogService.LogWarning("[Discord RPC] UpdateActivity aborted: not connected");
                    return;
                }

                int pid = Environment.ProcessId;
                long start = startSec ?? DateTimeOffset.UtcNow.ToUnixTimeSeconds();

                string line1Template = GetLineTemplate(Line1Key, DefaultLine1);
                string line2Template = GetLineTemplate(Line2Key, DefaultLine2);
                string line3Template = GetLineTemplate(Line3Key, DefaultLine3);

                string safeAlbum = album ?? string.Empty;
                string safeAlbumArtist = !string.IsNullOrWhiteSpace(albumArtist) ? albumArtist : artist;
                string safePlayer = mediaPlayer ?? string.Empty;

                string rawDetails = FormatTemplate(line1Template, title, artist, safeAlbumArtist, safeAlbum, safePlayer);
                string rawState = FormatTemplate(line2Template, title, artist, safeAlbumArtist, safeAlbum, safePlayer);
                string rawLargeText = FormatTemplate(line3Template, title, artist, safeAlbumArtist, safeAlbum, safePlayer);

                bool hasDetails = !string.IsNullOrWhiteSpace(rawDetails);
                bool hasState = !string.IsNullOrWhiteSpace(rawState);
                string details = hasDetails ? SanitizeRpcString(rawDetails, 2, 128) : string.Empty;
                string state = hasState ? SanitizeRpcString(rawState, 2, 128) : string.Empty;

                int displayType = GetDisplayType();
                if (displayType == DisplayTypeDetails && !hasDetails) displayType = DisplayTypeAppName;
                if (displayType == DisplayTypeState && !hasState) displayType = DisplayTypeAppName;

                bool hasImg = !string.IsNullOrWhiteSpace(imgUrl) && (imgUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || imgUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase));
                if (hasImg && imgUrl != null)
                {
                    imgUrl = imgUrl.Replace("lastfm-img.freetls.fastly.net", "lastfm.freetls.fastly.net");
                }

                bool hasButton = !string.IsNullOrWhiteSpace(buttonLabel) && !string.IsNullOrWhiteSpace(buttonUrl);

                using var ms = new MemoryStream();
                using (var w = new Utf8JsonWriter(ms))
                {
                    w.WriteStartObject();
                    w.WriteString("cmd", "SET_ACTIVITY");
                    w.WriteStartObject("args");
                    w.WriteNumber("pid", pid);
                    w.WriteStartObject("activity");
                    w.WriteNumber("type", 2);
                    w.WriteNumber("status_display_type", displayType);
                    if (hasDetails) w.WriteString("details", details);
                    if (hasState) w.WriteString("state", state);

                    w.WriteStartObject("timestamps");
                    w.WriteNumber("start", start);
                    if (endSec.HasValue && endSec.Value > start)
                    {
                        w.WriteNumber("end", endSec.Value);
                    }
                    w.WriteEndObject();

                    if (hasImg)
                    {
                        w.WriteStartObject("assets");
                        w.WriteString("large_image", imgUrl);
                        if (!string.IsNullOrWhiteSpace(rawLargeText))
                        {
                            string lt = TruncateWithoutBreakingSurrogates(rawLargeText.Trim(), 128);
                            w.WriteString("large_text", lt);
                        }
                        w.WriteEndObject();
                    }

                    if (hasButton)
                    {
                        w.WriteStartArray("buttons");
                        w.WriteStartObject();
                        w.WriteString("label", TruncateWithoutBreakingSurrogates(buttonLabel!.Trim(), 32));
                        w.WriteString("url", buttonUrl!.Trim());
                        w.WriteEndObject();
                        w.WriteEndArray();
                    }

                    w.WriteEndObject();
                    w.WriteEndObject();
                    w.WriteString("nonce", Guid.NewGuid().ToString("N"));
                    w.WriteEndObject();
                }

                string pld = Encoding.UTF8.GetString(ms.ToArray());
                LogService.LogInfo($"[Discord RPC] Sending SET_ACTIVITY: details='{details}', state='{state}', displayType={displayType}, button={hasButton}");
                await WriteFrameAsync(1, pld);
            }
            catch (Exception ex)
            {
                LogService.LogError("[Discord RPC] Error during UpdateActivity", ex);
                ClosePipe();
            }
            finally
            {
                _lock.Release();
            }
        }

        public static int GetDisplayType()
        {
            string? saved = SettingsService.GetSetting(DisplayTypeKey);
            return int.TryParse(saved, out int val) && val is DisplayTypeAppName or DisplayTypeState or DisplayTypeDetails
                ? val
                : DisplayTypeAppName;
        }

        public static string GetButtonMode()
        {
            string? saved = SettingsService.GetSetting(ButtonModeKey);
            return saved is ButtonModeLastFm or ButtonModeListenBrainz or ButtonModeLibreFm ? saved : ButtonModeHide;
        }

        public static string GetLineTemplate(string key, string fallback)
        {
            string? saved = SettingsService.GetSetting(key);
            return saved ?? fallback;
        }

        public static void ResetCustomSettings()
        {
            SettingsService.SetSetting(DisplayTypeKey, DisplayTypeAppName.ToString());
            SettingsService.SetSetting(Line1Key, DefaultLine1);
            SettingsService.SetSetting(Line2Key, DefaultLine2);
            SettingsService.SetSetting(Line3Key, DefaultLine3);
            SettingsService.SetSetting(ButtonModeKey, ButtonModeHide);
        }

        private static string FormatTemplate(string template, string title, string artist, string albumArtist, string album, string mediaPlayer)
        {
            if (string.IsNullOrEmpty(template)) return string.Empty;

            return template
                .Replace("$albumArtist", albumArtist, StringComparison.OrdinalIgnoreCase)
                .Replace("$mediaPlayer", mediaPlayer, StringComparison.OrdinalIgnoreCase)
                .Replace("$artist", artist, StringComparison.OrdinalIgnoreCase)
                .Replace("$title", title, StringComparison.OrdinalIgnoreCase)
                .Replace("$album", album, StringComparison.OrdinalIgnoreCase)
                .Trim();
        }

        public async Task ClearActivityAsync()
        {
            LogService.LogInfo("[Discord RPC] ClearActivity requested");
            await _lock.WaitAsync();
            try
            {
                if (!IsConnected)
                {
                    LogService.LogInfo("[Discord RPC] ClearActivity skipped: not connected");
                    return;
                }

                int pid = Environment.ProcessId;
                using var ms = new MemoryStream();
                using (var w = new Utf8JsonWriter(ms))
                {
                    w.WriteStartObject();
                    w.WriteString("cmd", "SET_ACTIVITY");
                    w.WriteStartObject("args");
                    w.WriteNumber("pid", pid);
                    w.WriteNull("activity");
                    w.WriteEndObject();
                    w.WriteString("nonce", Guid.NewGuid().ToString("N"));
                    w.WriteEndObject();
                }

                string pld = Encoding.UTF8.GetString(ms.ToArray());
                LogService.LogInfo("[Discord RPC] Sending CLEAR");
                await WriteFrameAsync(1, pld);
            }
            catch (Exception ex)
            {
                LogService.LogError("[Discord RPC] Error during ClearActivity", ex);
                ClosePipe();
            }
            finally
            {
                _lock.Release();
            }
        }

        public void Disconnect()
        {
            LogService.LogInfo("[Discord RPC] Disconnect requested");
            ClosePipe();
        }

        public async Task DisconnectAsync()
        {
            await _lock.WaitAsync();
            try
            {
                LogService.LogInfo("[Discord RPC] Disconnect requested");
                ClosePipe();
            }
            finally
            {
                _lock.Release();
            }
        }

        private static string TruncateWithoutBreakingSurrogates(string value, int maxLength)
        {
            if (string.IsNullOrEmpty(value) || value.Length <= maxLength)
            {
                return value;
            }

            if (char.IsHighSurrogate(value[maxLength - 1]))
            {
                maxLength--;
            }

            return value.Substring(0, maxLength);
        }

        private static string SanitizeRpcString(string? value, int minLength = 2, int maxLength = 128)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return new string(' ', minLength);
            }

            string trimmed = value.Trim();
            string truncated = TruncateWithoutBreakingSurrogates(trimmed, maxLength);
            return truncated.Length < minLength ? truncated.PadRight(minLength) : truncated;
        }

        private void ClosePipe()
        {
            _isReady = false;
            try
            {
                _pipe?.Dispose();
            }
            catch
            {
            }
            _pipe = null;
        }
    }
}
