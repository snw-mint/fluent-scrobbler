using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Timer = System.Timers.Timer;
using ElapsedEventArgs = System.Timers.ElapsedEventArgs;
using FluentScrobbler.Models;

namespace FluentScrobbler.Services
{
    public class LegacyPlayerWatcher : ILegacyPlayerWatcher
    {
        private static readonly Lazy<LegacyPlayerWatcher> _instance = new(() => new LegacyPlayerWatcher());
        public static LegacyPlayerWatcher Instance => _instance.Value;
        private static readonly ConcurrentDictionary<int, (string TechnicalId, string DisplayName, string BinaryPath)> _processMetadataCache = new();

        private const string WinampClassName = "Winamp v1.x";
        private const string QobuzProcessName = "Qobuz";
        private const string ITunesProcessName = "iTunes";
        private const string ITunesProgId = "iTunes.Application";
        private const string VlcProcessName = "vlc";
        private static Type? _iTunesComType;
        private static bool _iTunesComTypeChecked;
        private const uint WM_USER = 0x0400;
        private const uint SMTO_ABORTIFHUNG = 0x0002;
        private const uint IpcTimeoutMs = 500;
        private const int IPC_ISPLAYING = 104;
        private const int IPC_GETOUTPUTTIME = 105;
        private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
        private const int IPC_GETLISTPOS = 125;
        private const int IPC_GETPLAYLISTTITLE = 212;
        private const int IPC_GETPLAYLISTTITLEW = 213;
        private const uint PROCESS_VM_READ = 0x0010;
        private const string ScrollSeparator = " *** ";

        [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern IntPtr FindWindow(string? lpClassName, string? lpWindowName);

        [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

        [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern int GetWindowTextLength(IntPtr hWnd);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr SendMessageTimeout(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam, uint fuFlags, uint uTimeout, out IntPtr lpdwResult);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr OpenProcess(uint processAccess, bool bInheritHandle, int processId);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool QueryFullProcessImageName(IntPtr hProcess, int dwFlags, StringBuilder lpExeName, ref int lpdwSize);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr hObject);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool ReadProcessMemory(IntPtr hProcess, IntPtr lpBaseAddress, byte[] lpBuffer, int nSize, out IntPtr lpNumberOfBytesRead);

        private static readonly Regex PlayerSuffixRegex = new(
            @"\s*[-–—]\s*(?:Winamp(?:\s+[\d\.]+)?|AIMP(?:\s+[\d\.]+)?)\s*$",
            RegexOptions.IgnoreCase | RegexOptions.Compiled
        );

        private static readonly Regex TrackNumberPrefixRegex = new(
            @"^\s*\d{1,4}\s*[\.\-–—]\s*",
            RegexOptions.Compiled
        );

        private static readonly Regex ArtistTrackSeparatorRegex = new(
            @"\s+[-–—]\s+",
            RegexOptions.Compiled
        );

        private static readonly Regex VlcSuffixRegex = new(
            @"\s*[-–—]\s*[^-–—]*\bVLC\b[^-–—]*$",
            RegexOptions.IgnoreCase | RegexOptions.Compiled
        );

        private static readonly Regex VlcOnlyTitleRegex = new(
            @"^[^-–—]*\bVLC\b[^-–—]*$",
            RegexOptions.IgnoreCase | RegexOptions.Compiled
        );

        private static readonly Regex VideoExtensionRegex = new(
            @"\.(?:mp4|mkv|avi|mov|wmv|flv|webm|m4v|mpg|mpeg|ts|vob|3gp|ogv)$",
            RegexOptions.IgnoreCase | RegexOptions.Compiled
        );

        private static readonly Regex AudioExtensionRegex = new(
            @"\.(?:mp3|flac|wav|ogg|m4a|aac|wma|opus|alac|aiff|ape|wv)$",
            RegexOptions.IgnoreCase | RegexOptions.Compiled
        );

        private readonly object _stateLock = new();
        private Timer? _pollingTimer;
        private bool _isRunning;
        private LegacyTrackInfo? _lastTrack;

        public event EventHandler<LegacyTrackInfo>? TrackChanged;

        public bool IsRunning
        {
            get
            {
                lock (_stateLock)
                {
                    return _isRunning;
                }
            }
        }

        public LegacyTrackInfo? CurrentTrack
        {
            get
            {
                lock (_stateLock)
                {
                    return _lastTrack;
                }
            }
        }

        public void Start() => SetMonitoringState(true);

        public void Stop() => SetMonitoringState(false);

        public void SetMonitoringState(bool enabled)
        {
            lock (_stateLock)
            {
                if (_isRunning == enabled) return;

                _isRunning = enabled;

                if (_isRunning)
                {
                    _pollingTimer = new Timer(1500)
                    {
                        AutoReset = false
                    };
                    _pollingTimer.Elapsed += OnTimerElapsed;
                    _pollingTimer.Start();
                }
                else
                {
                    if (_pollingTimer != null)
                    {
                        _pollingTimer.Stop();
                        _pollingTimer.Elapsed -= OnTimerElapsed;
                        _pollingTimer.Dispose();
                        _pollingTimer = null;
                    }

                    if (_lastTrack != null && _lastTrack.State != LegacyPlaybackState.NotRunning)
                    {
                        var stoppedTrack = new LegacyTrackInfo
                        {
                            Artist = _lastTrack.Artist,
                            Title = _lastTrack.Title,
                            State = LegacyPlaybackState.NotRunning
                        };
                        _lastTrack = null;
                        TrackChanged?.Invoke(this, stoppedTrack);
                    }
                    else
                    {
                        _lastTrack = null;
                    }
                    return;
                }
            }

            _ = Task.Run(CheckPlayerState);
        }

        private void OnTimerElapsed(object? sender, ElapsedEventArgs e)
        {
            lock (_stateLock)
            {
                if (!_isRunning) return;
            }

            try
            {
                CheckPlayerState();
            }
            catch (Exception ex)
            {
                LogService.LogError("[LegacyPlayerWatcher] Error during polling cycle", ex);
            }
            finally
            {
                lock (_stateLock)
                {
                    if (_isRunning && _pollingTimer != null)
                    {
                        _pollingTimer.Start();
                    }
                }
            }
        }

        public void CheckPlayerState()
        {
            LegacyTrackInfo? winampTrack = TryDetectWinampPlayer(out bool winampTimedOut);
            if (winampTrack is { State: LegacyPlaybackState.Playing })
            {
                PublishTrackState(winampTrack);
                return;
            }

            LegacyTrackInfo? qobuzTrack = TryDetectQobuzPlayer();
            if (qobuzTrack is { State: LegacyPlaybackState.Playing })
            {
                PublishTrackState(qobuzTrack);
                return;
            }

            LegacyTrackInfo? iTunesTrack = TryDetectITunesPlayer();
            if (iTunesTrack is { State: LegacyPlaybackState.Playing })
            {
                PublishTrackState(iTunesTrack);
                return;
            }

            LegacyTrackInfo? vlcTrack = TryDetectVlcPlayer();
            if (vlcTrack is { State: LegacyPlaybackState.Playing })
            {
                PublishTrackState(vlcTrack);
                return;
            }

            if (winampTimedOut && qobuzTrack == null && iTunesTrack == null && vlcTrack == null)
            {
                return;
            }

            LegacyTrackInfo currentInfo = winampTrack ?? qobuzTrack ?? iTunesTrack ?? vlcTrack ?? new LegacyTrackInfo
            {
                State = LegacyPlaybackState.NotRunning
            };

            PublishTrackState(currentInfo);
        }

        private void PublishTrackState(LegacyTrackInfo currentInfo)
        {
            bool changed;
            lock (_stateLock)
            {
                if (!_isRunning) return;
                changed = !Equals(_lastTrack, currentInfo);
                _lastTrack = currentInfo;
            }

            if (changed)
            {
                TrackChanged?.Invoke(this, currentInfo);
            }
        }

        private static LegacyTrackInfo? TryDetectWinampPlayer(out bool timedOut)
        {
            timedOut = false;
            IntPtr hWnd = FindWindow(WinampClassName, null);
            if (hWnd == IntPtr.Zero)
            {
                return null;
            }

            if (!TrySendIpc(hWnd, IntPtr.Zero, IPC_ISPLAYING, out IntPtr playResult))
            {
                LogService.LogWarning("[LegacyPlayerWatcher] Winamp IPC timed out or is hung. Skipping poll.");
                timedOut = true;
                return null;
            }

            GetWindowThreadProcessId(hWnd, out uint pid);
            int processId = (int)pid;
            var (technicalId, displayName, binaryPath) = ResolveProcessMetadata(processId);

            LegacyPlaybackState state = playResult.ToInt32() switch
            {
                1 => LegacyPlaybackState.Playing,
                3 => LegacyPlaybackState.Paused,
                _ => LegacyPlaybackState.Stopped
            };

            string? ipcTitle = TryGetWinampPlaylistTitle(hWnd, processId);
            string rawTitle = ipcTitle ?? NormalizeScrollingTitle(GetWindowTitle(hWnd));
            var (artist, title) = ParseAndCleanTitle(rawTitle, stripTrackNumber: ipcTitle == null);

            TimeSpan? position = null;
            TimeSpan? duration = null;
            if (state != LegacyPlaybackState.Stopped)
            {
                if (TrySendIpc(hWnd, IntPtr.Zero, IPC_GETOUTPUTTIME, out IntPtr positionResult) && positionResult.ToInt32() >= 0)
                {
                    position = TimeSpan.FromMilliseconds(positionResult.ToInt32());
                }
                if (TrySendIpc(hWnd, (IntPtr)1, IPC_GETOUTPUTTIME, out IntPtr lengthResult) && lengthResult.ToInt32() > 0)
                {
                    duration = TimeSpan.FromSeconds(lengthResult.ToInt32());
                }
            }

            return new LegacyTrackInfo
            {
                Artist = artist,
                Title = title,
                State = state,
                ProcessId = processId,
                ProcessName = technicalId,
                DisplayName = displayName,
                BinaryPath = binaryPath,
                SourceApp = LegacyTrackInfo.NormalizeSourceApp(technicalId),
                Position = position,
                Duration = duration
            };
        }

        private static LegacyTrackInfo? TryDetectQobuzPlayer()
        {
            Process[] qobuzProcesses = Process.GetProcessesByName(QobuzProcessName);
            if (qobuzProcesses.Length == 0)
            {
                return null;
            }

            try
            {
                LegacyTrackInfo? pausedFallback = null;

                foreach (Process qobuzProcess in qobuzProcesses)
                {
                    IntPtr hWnd;
                    int processId;
                    try
                    {
                        hWnd = qobuzProcess.MainWindowHandle;
                        processId = qobuzProcess.Id;
                    }
                    catch
                    {
                        continue;
                    }

                    if (hWnd == IntPtr.Zero) continue;

                    string windowTitle = GetWindowTitle(hWnd);
                    if (string.IsNullOrWhiteSpace(windowTitle) ||
                        string.Equals(windowTitle, "OleMainThreadWndName", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    var (technicalId, displayName, binaryPath) = ResolveProcessMetadata(processId);
                    var (artist, title) = ParseQobuzTitle(windowTitle);

                    if (!string.IsNullOrWhiteSpace(artist) && !string.IsNullOrWhiteSpace(title))
                    {
                        return new LegacyTrackInfo
                        {
                            Artist = artist,
                            Title = title,
                            State = LegacyPlaybackState.Playing,
                            ProcessId = processId,
                            ProcessName = technicalId,
                            DisplayName = displayName,
                            BinaryPath = binaryPath,
                            SourceApp = LegacyTrackInfo.NormalizeSourceApp(technicalId)
                        };
                    }

                    pausedFallback ??= new LegacyTrackInfo
                    {
                        State = LegacyPlaybackState.Paused,
                        ProcessId = processId,
                        ProcessName = technicalId,
                        DisplayName = displayName,
                        BinaryPath = binaryPath,
                        SourceApp = LegacyTrackInfo.NormalizeSourceApp(technicalId)
                    };
                }

                return pausedFallback;
            }
            finally
            {
                foreach (Process qobuzProcess in qobuzProcesses)
                {
                    qobuzProcess.Dispose();
                }
            }
        }

        public static (string Artist, string Title) ParseQobuzTitle(string? rawTitle)
        {
            if (string.IsNullOrWhiteSpace(rawTitle))
            {
                return (string.Empty, string.Empty);
            }

            string cleaned = rawTitle.Trim();
            if (string.Equals(cleaned, "Qobuz", StringComparison.OrdinalIgnoreCase))
            {
                return (string.Empty, string.Empty);
            }

            MatchCollection matches = ArtistTrackSeparatorRegex.Matches(cleaned);
            if (matches.Count == 0)
            {
                return (string.Empty, string.Empty);
            }

            Match lastMatch = matches[matches.Count - 1];
            string title = cleaned[..lastMatch.Index].Trim();
            string artist = cleaned[(lastMatch.Index + lastMatch.Length)..].Trim();

            if (string.IsNullOrWhiteSpace(title) ||
                string.IsNullOrWhiteSpace(artist) ||
                string.Equals(artist, "Qobuz", StringComparison.OrdinalIgnoreCase))
            {
                return (string.Empty, string.Empty);
            }

            return (artist, title);
        }

        private static LegacyTrackInfo? TryDetectITunesPlayer()
        {
            Process[] iTunesProcesses = Process.GetProcessesByName(ITunesProcessName);
            if (iTunesProcesses.Length == 0)
            {
                return null;
            }

            int processId = 0;
            try
            {
                foreach (Process iTunesProcess in iTunesProcesses)
                {
                    try
                    {
                        if (!iTunesProcess.HasExited && iTunesProcess.MainWindowHandle != IntPtr.Zero)
                        {
                            processId = iTunesProcess.Id;
                            break;
                        }
                    }
                    catch
                    {
                    }
                }
            }
            finally
            {
                foreach (Process iTunesProcess in iTunesProcesses)
                {
                    iTunesProcess.Dispose();
                }
            }

            if (processId <= 0)
            {
                return null;
            }

            if (!_iTunesComTypeChecked)
            {
                _iTunesComType = Type.GetTypeFromProgID(ITunesProgId, throwOnError: false);
                _iTunesComTypeChecked = true;
            }

            if (_iTunesComType == null)
            {
                return null;
            }

            object? iTunesApp = null;
            object? currentTrack = null;
            try
            {
                iTunesApp = Activator.CreateInstance(_iTunesComType);
                if (iTunesApp == null) return null;

                var (technicalId, displayName, binaryPath) = ResolveProcessMetadata(processId);

                int playerState = Convert.ToInt32(
                    _iTunesComType.InvokeMember("PlayerState", BindingFlags.GetProperty, null, iTunesApp, null)
                );

                if (playerState != 1)
                {
                    return new LegacyTrackInfo
                    {
                        State = LegacyPlaybackState.Paused,
                        ProcessId = processId,
                        ProcessName = technicalId,
                        DisplayName = displayName,
                        BinaryPath = binaryPath,
                        SourceApp = LegacyTrackInfo.NormalizeSourceApp(technicalId)
                    };
                }

                currentTrack = _iTunesComType.InvokeMember("CurrentTrack", BindingFlags.GetProperty, null, iTunesApp, null);
                if (currentTrack == null)
                {
                    return new LegacyTrackInfo
                    {
                        State = LegacyPlaybackState.Stopped,
                        ProcessId = processId,
                        ProcessName = technicalId,
                        DisplayName = displayName,
                        BinaryPath = binaryPath,
                        SourceApp = LegacyTrackInfo.NormalizeSourceApp(technicalId)
                    };
                }

                Type trackType = currentTrack.GetType();
                string title = (trackType.InvokeMember("Name", BindingFlags.GetProperty, null, currentTrack, null) as string)?.Trim() ?? string.Empty;
                string artist = (trackType.InvokeMember("Artist", BindingFlags.GetProperty, null, currentTrack, null) as string)?.Trim() ?? string.Empty;
                string album = (trackType.InvokeMember("Album", BindingFlags.GetProperty, null, currentTrack, null) as string)?.Trim() ?? string.Empty;

                TimeSpan? duration = null;
                object? durationObj = trackType.InvokeMember("Duration", BindingFlags.GetProperty, null, currentTrack, null);
                if (durationObj != null)
                {
                    int durationSeconds = Convert.ToInt32(durationObj);
                    if (durationSeconds > 0)
                    {
                        duration = TimeSpan.FromSeconds(durationSeconds);
                    }
                }

                TimeSpan? position = null;
                object? positionObj = _iTunesComType.InvokeMember("PlayerPosition", BindingFlags.GetProperty, null, iTunesApp, null);
                if (positionObj != null)
                {
                    int positionSeconds = Convert.ToInt32(positionObj);
                    if (positionSeconds >= 0)
                    {
                        position = TimeSpan.FromSeconds(positionSeconds);
                    }
                }

                return new LegacyTrackInfo
                {
                    Artist = artist,
                    Title = title,
                    Album = album,
                    State = LegacyPlaybackState.Playing,
                    ProcessId = processId,
                    ProcessName = technicalId,
                    DisplayName = displayName,
                    BinaryPath = binaryPath,
                    SourceApp = LegacyTrackInfo.NormalizeSourceApp(technicalId),
                    Position = position,
                    Duration = duration
                };
            }
            catch (COMException)
            {
                return null;
            }
            catch (Exception ex)
            {
                LogService.LogWarning($"[LegacyPlayerWatcher] Error reading iTunes COM state: {ex.Message}");
                return null;
            }
            finally
            {
                if (currentTrack != null && Marshal.IsComObject(currentTrack))
                {
                    Marshal.ReleaseComObject(currentTrack);
                }
                if (iTunesApp != null && Marshal.IsComObject(iTunesApp))
                {
                    Marshal.ReleaseComObject(iTunesApp);
                }
            }
        }

        private static LegacyTrackInfo? TryDetectVlcPlayer()
        {
            Process[] vlcProcesses = Process.GetProcessesByName(VlcProcessName);
            if (vlcProcesses.Length == 0)
            {
                return null;
            }

            try
            {
                LegacyTrackInfo? pausedFallback = null;

                foreach (Process vlcProcess in vlcProcesses)
                {
                    IntPtr hWnd;
                    int processId;
                    try
                    {
                        if (vlcProcess.HasExited) continue;
                        hWnd = vlcProcess.MainWindowHandle;
                        processId = vlcProcess.Id;
                    }
                    catch
                    {
                        continue;
                    }

                    if (hWnd == IntPtr.Zero) continue;

                    string windowTitle = GetWindowTitle(hWnd);
                    if (string.IsNullOrWhiteSpace(windowTitle)) continue;

                    var (technicalId, displayName, binaryPath) = ResolveProcessMetadata(processId);
                    var (artist, title) = ParseVlcTitle(windowTitle);

                    if (!string.IsNullOrWhiteSpace(artist) && !string.IsNullOrWhiteSpace(title))
                    {
                        bool isPlayingAudio = AudioSessionProbe.IsProcessPlayingAudio(processId);
                        var trackInfo = new LegacyTrackInfo
                        {
                            Artist = artist,
                            Title = title,
                            State = isPlayingAudio ? LegacyPlaybackState.Playing : LegacyPlaybackState.Paused,
                            ProcessId = processId,
                            ProcessName = technicalId,
                            DisplayName = displayName,
                            BinaryPath = binaryPath,
                            SourceApp = LegacyTrackInfo.NormalizeSourceApp(technicalId)
                        };

                        if (isPlayingAudio)
                        {
                            return trackInfo;
                        }

                        pausedFallback ??= trackInfo;
                        continue;
                    }

                    pausedFallback ??= new LegacyTrackInfo
                    {
                        State = LegacyPlaybackState.Stopped,
                        ProcessId = processId,
                        ProcessName = technicalId,
                        DisplayName = displayName,
                        BinaryPath = binaryPath,
                        SourceApp = LegacyTrackInfo.NormalizeSourceApp(technicalId)
                    };
                }

                return pausedFallback;
            }
            finally
            {
                foreach (Process vlcProcess in vlcProcesses)
                {
                    vlcProcess.Dispose();
                }
            }
        }

        public static (string Artist, string Title) ParseVlcTitle(string? rawTitle)
        {
            if (string.IsNullOrWhiteSpace(rawTitle))
            {
                return (string.Empty, string.Empty);
            }

            string cleaned = rawTitle.Trim();
            if (VlcOnlyTitleRegex.IsMatch(cleaned))
            {
                return (string.Empty, string.Empty);
            }

            cleaned = VlcSuffixRegex.Replace(cleaned, string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(cleaned) || VideoExtensionRegex.IsMatch(cleaned))
            {
                return (string.Empty, string.Empty);
            }

            cleaned = AudioExtensionRegex.Replace(cleaned, string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(cleaned))
            {
                return (string.Empty, string.Empty);
            }

            var parts = ArtistTrackSeparatorRegex.Split(cleaned);
            if (parts.Length >= 2)
            {
                string artist = parts[0].Trim();
                string title = string.Join(" - ", parts.Skip(1)).Trim();
                if (!string.IsNullOrWhiteSpace(artist) && !string.IsNullOrWhiteSpace(title))
                {
                    return (artist, title);
                }
            }

            return (string.Empty, string.Empty);
        }

        private static bool TrySendIpc(IntPtr hWnd, IntPtr wParam, int ipcCommand, out IntPtr result)
        {
            return SendMessageTimeout(hWnd, WM_USER, wParam, (IntPtr)ipcCommand, SMTO_ABORTIFHUNG, IpcTimeoutMs, out result) != IntPtr.Zero;
        }

        private static (string TechnicalId, string DisplayName, string BinaryPath) ResolveProcessMetadata(int processId)
        {
            string binaryPath = string.Empty;
            string technicalId = string.Empty;
            string displayName = string.Empty;

            if (processId <= 0)
            {
                return (string.Empty, string.Empty, string.Empty);
            }

            if (_processMetadataCache.TryGetValue(processId, out var cached))
            {
                return cached;
            }

            try
            {
                IntPtr hProcess = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, processId);
                if (hProcess != IntPtr.Zero)
                {
                    try
                    {
                        var sb = new StringBuilder(1024);
                        int size = sb.Capacity;
                        if (QueryFullProcessImageName(hProcess, 0, sb, ref size))
                        {
                            binaryPath = sb.ToString();
                        }
                    }
                    finally
                    {
                        CloseHandle(hProcess);
                    }
                }

                if (string.IsNullOrEmpty(binaryPath))
                {
                    try
                    {
                        using var proc = Process.GetProcessById(processId);
                        binaryPath = proc.MainModule?.FileName ?? string.Empty;
                    }
                    catch
                    {
                    }
                }

                if (!string.IsNullOrEmpty(binaryPath))
                {
                    technicalId = Path.GetFileName(binaryPath).ToLowerInvariant();
                }
                else
                {
                    try
                    {
                        using var proc = Process.GetProcessById(processId);
                        technicalId = (proc.ProcessName + ".exe").ToLowerInvariant();
                    }
                    catch
                    {
                        technicalId = "legacyplayer.exe";
                    }
                }

                if (!string.IsNullOrEmpty(binaryPath) && File.Exists(binaryPath))
                {
                    try
                    {
                        var versionInfo = FileVersionInfo.GetVersionInfo(binaryPath);
                        if (!string.IsNullOrWhiteSpace(versionInfo.FileDescription))
                        {
                            displayName = versionInfo.FileDescription.Trim();
                        }
                        else if (!string.IsNullOrWhiteSpace(versionInfo.ProductName))
                        {
                            displayName = versionInfo.ProductName.Trim();
                        }
                    }
                    catch
                    {
                    }
                }

                if (string.IsNullOrWhiteSpace(displayName))
                {
                    string rawName = Path.GetFileNameWithoutExtension(technicalId);
                    if (!string.IsNullOrEmpty(rawName))
                    {
                        displayName = char.ToUpperInvariant(rawName[0]) + (rawName.Length > 1 ? rawName.Substring(1) : string.Empty);
                    }
                    else
                    {
                        displayName = "Legacy Player";
                    }
                }
            }
            catch (Exception ex)
            {
                LogService.LogWarning($"[LegacyPlayerWatcher] Error resolving metadata for PID {processId}: {ex.Message}");
                technicalId = string.IsNullOrEmpty(technicalId) ? "legacyplayer.exe" : technicalId;
                displayName = string.IsNullOrEmpty(displayName) ? "Legacy Player" : displayName;
            }

            var result = (technicalId, displayName, binaryPath);
            if (!string.IsNullOrEmpty(technicalId) && technicalId != "legacyplayer.exe")
            {
                if (_processMetadataCache.Count > 100)
                {
                    _processMetadataCache.Clear();
                }
                _processMetadataCache[processId] = result;
            }

            return result;
        }

        public static (string Artist, string Title) ParseAndCleanTitle(string? rawTitle, bool stripTrackNumber = true)
        {
            if (string.IsNullOrWhiteSpace(rawTitle))
            {
                return (string.Empty, string.Empty);
            }

            string cleaned = rawTitle.Trim();

            cleaned = PlayerSuffixRegex.Replace(cleaned, string.Empty).Trim();

            if (string.Equals(cleaned, "Winamp", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(cleaned, "AIMP", StringComparison.OrdinalIgnoreCase))
            {
                return (string.Empty, string.Empty);
            }

            if (stripTrackNumber)

            {
                cleaned = TrackNumberPrefixRegex.Replace(cleaned, string.Empty).Trim();
            }

            if (string.IsNullOrWhiteSpace(cleaned))
            {
                return (string.Empty, string.Empty);
            }

            var parts = ArtistTrackSeparatorRegex.Split(cleaned);
            if (parts.Length >= 2)
            {
                string artist = parts[0].Trim();
                string title = string.Join(" - ", parts.Skip(1)).Trim();
                return (artist, title);
            }

            return (string.Empty, cleaned);
        }

        private static string? TryGetWinampPlaylistTitle(IntPtr hWnd, int processId)
        {
            if (!TrySendIpc(hWnd, IntPtr.Zero, IPC_GETLISTPOS, out IntPtr posResult)) return null;
            int pos = posResult.ToInt32();
            if (pos < 0) return null;

            if (!TrySendIpc(hWnd, (IntPtr)pos, IPC_GETPLAYLISTTITLEW, out IntPtr remoteW)) return null;
            IntPtr remoteA = IntPtr.Zero;
            if (remoteW == IntPtr.Zero && !TrySendIpc(hWnd, (IntPtr)pos, IPC_GETPLAYLISTTITLE, out remoteA)) return null;

            IntPtr remote = remoteW != IntPtr.Zero ? remoteW : remoteA;
            if (remote == IntPtr.Zero) return null;

            IntPtr hProcess = OpenProcess(PROCESS_VM_READ, false, processId);
            if (hProcess == IntPtr.Zero) return null;

            try
            {
                foreach (int size in new[] { 1024, 256 })
                {
                    var buffer = new byte[size];
                    if (!ReadProcessMemory(hProcess, remote, buffer, size, out _)) continue;

                    string text = remoteW != IntPtr.Zero
                        ? Encoding.Unicode.GetString(buffer)
                        : Encoding.Default.GetString(buffer);

                    int nul = text.IndexOf('\0');
                    text = nul >= 0 ? text[..nul] : text;
                    return string.IsNullOrWhiteSpace(text) ? null : text;
                }
                return null;
            }
            finally
            {
                CloseHandle(hProcess);
            }
        }

        private static string NormalizeScrollingTitle(string rawTitle)
        {
            if (string.IsNullOrEmpty(rawTitle)) return rawTitle;

            string doubled = rawTitle + rawTitle;
            int idx = doubled.IndexOf(ScrollSeparator, StringComparison.Ordinal);
            if (idx < 0) return rawTitle;

            int length = rawTitle.Length - ScrollSeparator.Length;
            return length > 0 ? doubled.Substring(idx + ScrollSeparator.Length, length) : rawTitle;
        }

        private static string GetWindowTitle(IntPtr hWnd)
        {
            int length = GetWindowTextLength(hWnd);
            if (length <= 0) return string.Empty;

            var sb = new StringBuilder(length + 1);
            GetWindowText(hWnd, sb, sb.Capacity);
            return sb.ToString();
        }

        public void Dispose()
        {
            Stop();
        }
    }
}
