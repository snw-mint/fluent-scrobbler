using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using FluentScrobbler.Models;
using FluentScrobbler.Services;
using FluentScrobbler.Services.Media;

namespace FluentScrobbler.Views
{
    public sealed partial class HomePage : Page
    {
        private readonly LastFmService _lastFmService = new();
        private readonly ListenBrainzProvider _listenBrainzProvider = new();
        private readonly LibreFmService _libreFmService = new();
        private readonly MediaArtResolver _mediaArtResolver = new();
        private readonly WindowsMediaService _windowsMediaService = new();

        private sealed class DailyDashboardSnapshot
        {
            public DateTime Date { get; init; }
            public DateTime UpdatedAtLocal { get; init; }
            public bool IsEmpty { get; init; }
            public int TrackCount { get; init; }
            public string ScrobblesValue { get; init; } = string.Empty;
            public string ScrobblesSubtext { get; init; } = string.Empty;
            public string TimeValue { get; init; } = string.Empty;
            public string TimeSubtext { get; init; } = string.Empty;
            public string TopArtistValue { get; init; } = string.Empty;
            public string TopArtistSubtext { get; init; } = string.Empty;
            public string? TopArtistTooltip { get; init; }
            public string TopAlbumValue { get; init; } = string.Empty;
            public string TopAlbumSubtext { get; init; } = string.Empty;
            public string? TopAlbumTooltip { get; init; }
        }

        private static readonly List<ScrobbleItem> _cachedRecentScrobbles = new();

        private static string? _cachedGreeting;
        private static DailyDashboardSnapshot? _dailySnapshot;
        private static bool _dailySnapshotStaleOnError;
        private static DateTime _cachedVibeDate = DateTime.MinValue;
        private static string? _cachedVibePhrase;
        private static string? _cachedVibeGenreKey;
        private static string? _cachedVibeSignature;

        private static bool _cachedNowPlayingVisible;
        private static string? _cachedNowPlayingTrack;
        private static string? _cachedNowPlayingArtistAlbum;
        private static string? _cachedNowPlayingArtUrl;

        private string _lastNowPlayingTrack = string.Empty;
        private string _lastNowPlayingArtist = string.Empty;
        private string _lastNowPlayingAlbum = string.Empty;
        private static bool _dashboardLoaded;
        private static DateTime _lastDashboardFetchUtc = DateTime.MinValue;
        private static DateTime _lastDashboardFetchDate = DateTime.MinValue;
        private static readonly TimeSpan DashboardStaleDuration = TimeSpan.FromMinutes(2);
        private static bool _isLoadingDashboard;
        private static bool _pendingReload;
        private static bool _pendingForceRefresh;
        private CancellationTokenSource? _vibeCts;
        private int _vibeGeneration;
        private DispatcherTimer? _networkDebounceTimer;
        private DispatcherTimer? _startupRetryTimer;
        private int _startupRetryAttempts;

        private static bool _cachedOfflineBannerOpen;
        private static InfoBarSeverity _cachedOfflineSeverity = InfoBarSeverity.Warning;
        private static string _cachedOfflineTitle = string.Empty;
        private static string _cachedOfflineMessage = string.Empty;
        private static string? _cachedOfflineButtonContent;
        private static string? _cachedOfflineButtonTag;
        private static readonly HashSet<string> _dismissedSourceNames = new(StringComparer.OrdinalIgnoreCase);
        private static List<string> _currentBannerSourceNames = new();

        public static void InvalidateCache()
        {
            _dashboardLoaded = false;
            _lastDashboardFetchUtc = DateTime.MinValue;
            _lastDashboardFetchDate = DateTime.MinValue;
            _dailySnapshot = null;
            _dailySnapshotStaleOnError = false;
            ClearVibeCache();
        }

        private static void InvalidateExpiredDayCache()
        {
            DateTime today = DateTime.Today;
            if (_dailySnapshot != null && _dailySnapshot.Date != today)
            {
                _dailySnapshot = null;
                _dailySnapshotStaleOnError = false;
                _dashboardLoaded = false;
            }

            if (_cachedVibeDate != today)
            {
                ClearVibeCache();
            }
        }

        private static void ClearVibeCache()
        {
            _cachedVibeDate = DateTime.MinValue;
            _cachedVibePhrase = null;
            _cachedVibeGenreKey = null;
            _cachedVibeSignature = null;
        }

        private static bool IsDashboardStale()
        {
            InvalidateExpiredDayCache();
            return !_dashboardLoaded
                || _lastDashboardFetchDate != DateTime.Today
                || (DateTime.UtcNow - _lastDashboardFetchUtc) >= DashboardStaleDuration;
        }

        public Task RefreshIfStaleAsync(bool force = false)
        {
            if (force || IsDashboardStale())
            {
                return LoadDashboardDataAsync(forceRefresh: true);
            }
            return Task.CompletedTask;
        }

        public HomePage()
        {
            this.InitializeComponent();
            ApplyCachedState();
            this.Loaded += HomePage_Loaded;
            this.Unloaded += HomePage_Unloaded;
        }

        private void ApplyCachedState()
        {
            InvalidateExpiredDayCache();

            if (_cachedGreeting != null) DashboardTitleText.Text = _cachedGreeting;

            if (_cachedOfflineBannerOpen)
            {
                OfflineStatusInfoBar.Severity = _cachedOfflineSeverity;
                OfflineStatusInfoBar.Title = _cachedOfflineTitle;
                OfflineStatusInfoBar.Message = _cachedOfflineMessage;
                if (_cachedOfflineButtonContent != null) ForceSyncButton.Content = _cachedOfflineButtonContent;
                if (_cachedOfflineButtonTag != null) ForceSyncButton.Tag = _cachedOfflineButtonTag;
                OfflineStatusInfoBar.Visibility = Visibility.Visible;
                OfflineStatusInfoBar.IsOpen = true;
            }
            else
            {
                OfflineStatusInfoBar.IsOpen = false;
                OfflineStatusInfoBar.Visibility = Visibility.Collapsed;
            }

            if (_dailySnapshot != null)
            {
                if (_dailySnapshotStaleOnError)
                {
                    RenderFailedWithCache(_dailySnapshot);
                }
                else if (_dailySnapshot.IsEmpty)
                {
                    RenderEmptyToday();
                }
                else
                {
                    RenderDailySnapshot(_dailySnapshot);
                }

                if (!_dailySnapshot.IsEmpty && _cachedVibeDate == DateTime.Today && !string.IsNullOrEmpty(_cachedVibePhrase))
                {
                    ShowVibePhrase(_cachedVibePhrase);
                }
                else
                {
                    HideVibePhrase();
                }
            }
            else
            {
                RenderCardsLoading();
                HideVibePhrase();
            }

            if (_cachedNowPlayingVisible)
            {
                NowPlayingPanel.Visibility = Visibility.Visible;
                if (_cachedNowPlayingTrack != null) NowPlayingTrackText.Text = _cachedNowPlayingTrack;
                if (_cachedNowPlayingArtistAlbum != null) NowPlayingArtistAlbumText.Text = _cachedNowPlayingArtistAlbum;
                var cur = ScrobblerBackgroundService.Instance.CurrentTrack;
                bool isBlocked = cur != null && BlockedRulesService.Instance.IsBlocked(cur.Track, cur.Artist);
                IgnoreUiHelper.SetIgnoreVisual(
                    null,
                    null,
                    NowPlayingStatusBadge,
                    NowPlayingStatusText,
                    ScrobblerBackgroundService.Instance.IsCurrentTrackIgnored,
                    ScrobblerBackgroundService.Instance.HasScrobbledCurrentTrack,
                    isBlocked);
                if (!string.IsNullOrEmpty(_cachedNowPlayingArtUrl))
                {
                    try
                    {
                        var bmp = new BitmapImage { DecodePixelWidth = 160, UriSource = new Uri(_cachedNowPlayingArtUrl) };
                        NowPlayingAlbumArtImage.Source = bmp;
                        NowPlayingAlbumArtImage.Visibility = Visibility.Visible;
                        NowPlayingFallbackIcon.Visibility = Visibility.Collapsed;
                    }
                    catch
                    {
                        NowPlayingAlbumArtImage.Visibility = Visibility.Collapsed;
                        NowPlayingFallbackIcon.Visibility = Visibility.Visible;
                    }
                }
                else
                {
                    NowPlayingAlbumArtImage.Visibility = Visibility.Collapsed;
                    NowPlayingFallbackIcon.Visibility = Visibility.Visible;
                }
            }
            else
            {
                SetNowPlayingIdle();
            }

            if (ScrobblesPage.IsCacheValid)
            {
                var recent = ScrobblesPage.CachedScrobbles.Take(5).ToList();
                _cachedRecentScrobbles.Clear();
                _cachedRecentScrobbles.AddRange(recent);
                RenderRecentScrobbles(recent);
            }
            else if (_cachedRecentScrobbles.Count > 0)
            {
                RenderRecentScrobbles(_cachedRecentScrobbles);
            }
        }

        private void SetNowPlayingIdle()
        {
            _lastNowPlayingTrack = string.Empty;
            _lastNowPlayingArtist = string.Empty;
            _cachedNowPlayingVisible = false;
            _cachedNowPlayingTrack = null;
            _cachedNowPlayingArtistAlbum = null;
            _cachedNowPlayingArtUrl = null;

            NowPlayingPanel.Visibility = Visibility.Collapsed;
            NowPlayingAlbumArtImage.Source = null;
            NowPlayingAlbumArtImage.Visibility = Visibility.Collapsed;
            NowPlayingFallbackIcon.Visibility = Visibility.Collapsed;
        }

        private void SetRefreshButtonLoading(bool isLoading)
        {
            RefreshButton.IsEnabled = !isLoading;
            RefreshIcon.Visibility = isLoading ? Visibility.Collapsed : Visibility.Visible;
            RefreshRing.Visibility = isLoading ? Visibility.Visible : Visibility.Collapsed;
            RefreshRing.IsActive = isLoading;
        }

        private void ShowVibePhrase(string phrase)
        {
            DashboardSubtitleText.Text = phrase;
            DashboardSubtitleText.Visibility = Visibility.Visible;
        }

        private void HideVibePhrase()
        {
            DashboardSubtitleText.Text = string.Empty;
            DashboardSubtitleText.Visibility = Visibility.Collapsed;
        }

        private void SetCardLoadingRings(bool isLoading)
        {
            Visibility ringVisibility = isLoading ? Visibility.Visible : Visibility.Collapsed;
            Visibility textVisibility = isLoading ? Visibility.Collapsed : Visibility.Visible;

            ScrobblesTodayLoadingRing.IsActive = isLoading;
            ScrobblesTodayLoadingRing.Visibility = ringVisibility;
            ScrobblesTodayText.Visibility = textVisibility;

            TimeListenedLoadingRing.IsActive = isLoading;
            TimeListenedLoadingRing.Visibility = ringVisibility;
            TimeListenedText.Visibility = textVisibility;

            TopArtistLoadingRing.IsActive = isLoading;
            TopArtistLoadingRing.Visibility = ringVisibility;
            TopArtistText.Visibility = textVisibility;

            TopAlbumLoadingRing.IsActive = isLoading;
            TopAlbumLoadingRing.Visibility = ringVisibility;
            TopAlbumText.Visibility = textVisibility;
        }

        private void HideLastUpdatedText()
        {
            LastUpdatedText.Text = string.Empty;
            LastUpdatedText.Visibility = Visibility.Collapsed;
        }

        private void RenderCardsLoading()
        {
            HideLastUpdatedText();
            SetCardLoadingRings(true);
            ScrobblesTodaySubtext.Text = string.Empty;
            TimeListenedSubtext.Text = string.Empty;
            TopArtistSubtext.Text = string.Empty;
            TopAlbumSubtext.Text = string.Empty;
            ToolTipService.SetToolTip(TopArtistText, null);
            ToolTipService.SetToolTip(TopAlbumText, null);
        }

        private void RenderDailySnapshot(DailyDashboardSnapshot snapshot)
        {
            HideLastUpdatedText();
            SetCardLoadingRings(false);

            ScrobblesTodayText.Text = snapshot.ScrobblesValue;
            ScrobblesTodaySubtext.Text = snapshot.ScrobblesSubtext;

            TimeListenedText.Text = snapshot.TimeValue;
            TimeListenedSubtext.Text = snapshot.TimeSubtext;

            TopArtistText.Text = snapshot.TopArtistValue;
            TopArtistSubtext.Text = snapshot.TopArtistSubtext;
            ToolTipService.SetToolTip(TopArtistText, snapshot.TopArtistTooltip);

            TopAlbumText.Text = snapshot.TopAlbumValue;
            TopAlbumSubtext.Text = snapshot.TopAlbumSubtext;
            ToolTipService.SetToolTip(TopAlbumText, snapshot.TopAlbumTooltip);
        }

        private void RenderFailedWithCache(DailyDashboardSnapshot snapshot)
        {
            RenderDailySnapshot(snapshot);
            LastUpdatedText.Text = LocalizationService.Format("Home_UpdatedAt", snapshot.UpdatedAtLocal.ToString("HH:mm"));
            LastUpdatedText.Visibility = Visibility.Visible;
        }

        private void RenderFailedNoCache()
        {
            HideLastUpdatedText();
            SetCardLoadingRings(false);

            ScrobblesTodayText.Text = "—";
            ScrobblesTodaySubtext.Text = string.Empty;

            TimeListenedText.Text = "—";
            TimeListenedSubtext.Text = string.Empty;

            TopArtistText.Text = "—";
            TopArtistSubtext.Text = string.Empty;
            ToolTipService.SetToolTip(TopArtistText, null);

            TopAlbumText.Text = "—";
            TopAlbumSubtext.Text = string.Empty;
            ToolTipService.SetToolTip(TopAlbumText, null);
        }

        private void RenderEmptyToday()
        {
            HideLastUpdatedText();
            SetCardLoadingRings(false);
            string emptyText = LocalizationService.GetString("Home_EmptyToday");

            ScrobblesTodayText.Text = "0";
            ScrobblesTodaySubtext.Text = emptyText;

            TimeListenedText.Text = LocalizationService.Format("Home_MinutesOnly", 0);
            TimeListenedSubtext.Text = emptyText;

            TopArtistText.Text = "—";
            TopArtistSubtext.Text = emptyText;
            ToolTipService.SetToolTip(TopArtistText, null);

            TopAlbumText.Text = "—";
            TopAlbumSubtext.Text = emptyText;
            ToolTipService.SetToolTip(TopAlbumText, null);
        }

        private async void HomePage_Loaded(object sender, RoutedEventArgs e)
        {
            ScrobblesPage.RecentScrobblesUpdated += OnRecentScrobblesUpdated;
            BlockedRulesService.Instance.BlockedRulesChanged += OnBlockedRulesChanged;
            if (ScrobblesPage.IsCacheValid)
            {
                var recent = ScrobblesPage.CachedScrobbles.Take(5).ToList();
                _cachedRecentScrobbles.Clear();
                _cachedRecentScrobbles.AddRange(recent);
                RenderRecentScrobbles(recent);
            }
            ScrobblerBackgroundService.Instance.TrackScrobbled += OnTrackScrobbled;
            ScrobblerBackgroundService.Instance.NowPlayingChanged += OnNowPlayingChanged;
            System.Net.NetworkInformation.NetworkChange.NetworkAddressChanged += OnNetworkAddressChanged;
            Windows.Networking.Connectivity.NetworkInformation.NetworkStatusChanged += OnNetworkStatusChanged;

            ApplyCachedState();
            if (IsDashboardStale() || (_dailySnapshot != null && !_dailySnapshot.IsEmpty && _cachedVibeDate != DateTime.Today))
            {
                await LoadDashboardDataAsync(forceRefresh: _lastDashboardFetchUtc != DateTime.MinValue);
            }

            var currentTrack = ScrobblerBackgroundService.Instance.CurrentTrack;
            if (currentTrack != null)
            {
                if (_lastNowPlayingTrack != currentTrack.Track || _lastNowPlayingArtist != currentTrack.Artist || NowPlayingPanel.Visibility != Visibility.Visible)
                {
                    _lastNowPlayingTrack = currentTrack.Track;
                    _lastNowPlayingArtist = currentTrack.Artist;
                    await ApplyNowPlayingAsync(currentTrack.Artist, currentTrack.Album, currentTrack.Track, null);
                }
            }
            else
            {
                SetNowPlayingIdle();
            }

            OfflineCacheWorker.Instance.OfflineModeChanged += OnOfflineModeChanged;
            OfflineCacheWorker.Instance.CacheCountChanged += OnCacheCountChanged;
            OfflineCacheWorker.Instance.CacheSynced += OnCacheSynced;
            ScrobblerBackgroundService.Instance.NewSourceDetected += OnNewSourceDetected;
            ScrobblerBackgroundService.Instance.CurrentTrackIgnoredChanged += OnCurrentTrackIgnoredChanged;
            ScrobblerBackgroundService.Instance.StatusChanged += OnScrobbleStatusChanged;

            await RefreshOfflineStatusAsync(OfflineCacheWorker.Instance.OfflineMode);
            await CheckUnconfiguredSourcesAsync();
        }

        private void HomePage_Unloaded(object sender, RoutedEventArgs e)
        {
            ScrobblesPage.RecentScrobblesUpdated -= OnRecentScrobblesUpdated;
            BlockedRulesService.Instance.BlockedRulesChanged -= OnBlockedRulesChanged;
            ScrobblerBackgroundService.Instance.TrackScrobbled -= OnTrackScrobbled;
            ScrobblerBackgroundService.Instance.NowPlayingChanged -= OnNowPlayingChanged;
            ScrobblerBackgroundService.Instance.NewSourceDetected -= OnNewSourceDetected;
            ScrobblerBackgroundService.Instance.CurrentTrackIgnoredChanged -= OnCurrentTrackIgnoredChanged;
            ScrobblerBackgroundService.Instance.StatusChanged -= OnScrobbleStatusChanged;
            System.Net.NetworkInformation.NetworkChange.NetworkAddressChanged -= OnNetworkAddressChanged;
            Windows.Networking.Connectivity.NetworkInformation.NetworkStatusChanged -= OnNetworkStatusChanged;
            OfflineCacheWorker.Instance.OfflineModeChanged -= OnOfflineModeChanged;
            OfflineCacheWorker.Instance.CacheCountChanged -= OnCacheCountChanged;
            OfflineCacheWorker.Instance.CacheSynced -= OnCacheSynced;
            _networkDebounceTimer?.Stop();
            _networkDebounceTimer = null;
            _startupRetryTimer?.Stop();
            _startupRetryTimer = null;
            _vibeGeneration++;
            _vibeCts?.Cancel();
            _vibeCts?.Dispose();
            _vibeCts = null;
        }

        private void OnRecentScrobblesUpdated(object? sender, EventArgs e)
        {
            this.DispatcherQueue?.TryEnqueue(() =>
            {
                var recent = ScrobblesPage.CachedScrobbles.Take(5).ToList();
                if (recent.Count > 0)
                {
                    _cachedRecentScrobbles.Clear();
                    _cachedRecentScrobbles.AddRange(recent);
                    RenderRecentScrobbles(recent);
                }
            });
        }

        private void ViewAllScrobblesButton_Click(object sender, RoutedEventArgs e)
        {
            Frame?.Navigate(typeof(ScrobblesPage));
        }

        private async void RefreshButton_Click(object sender, RoutedEventArgs e)
        {
            if (_isLoadingDashboard) return;

            try
            {
                await LoadDashboardDataAsync(forceRefresh: true);
                var cur = ScrobblerBackgroundService.Instance.CurrentTrack;
                if (cur != null)
                {
                    _lastNowPlayingTrack = cur.Track;
                    _lastNowPlayingArtist = cur.Artist;
                    await ApplyNowPlayingAsync(cur.Artist, cur.Album, cur.Track, null);
                }
                else
                {
                    SetNowPlayingIdle();
                }
            }
            catch (Exception ex)
            {
                LogService.LogError("[HomePage] Refresh failed", ex);
            }
        }

        private async void OnOfflineModeChanged(object? sender, bool isOffline)
        {
            await RefreshOfflineStatusAsync(isOffline);
        }

        private async void OnCacheCountChanged(object? sender, int count)
        {
            await RefreshOfflineStatusAsync(OfflineCacheWorker.Instance.OfflineMode);
        }

        private async Task RefreshOfflineStatusAsync(bool isOffline)
        {
            var pendingByProvider = await OfflineCacheService.Instance.GetPendingCountsByProviderAsync();
            bool hasInternet = OfflineCacheWorker.IsInternetAvailable();
            this.DispatcherQueue?.TryEnqueue(() =>
            {
                SetOfflineStatus(isOffline, pendingByProvider, hasInternet);
            });
        }

        private void SetNewSourceBanner(bool isOpen, string? message = null, IEnumerable<string>? sourceNames = null)
        {
            if (NewSourceInfoBar == null) return;
            if (isOpen)
            {
                if (!string.IsNullOrEmpty(message))
                {
                    NewSourceInfoBar.Message = message;
                }
                _currentBannerSourceNames = sourceNames?.ToList() ?? new List<string>();
                NewSourceInfoBar.Visibility = Visibility.Visible;
                NewSourceInfoBar.IsOpen = true;
            }
            else
            {
                NewSourceInfoBar.IsOpen = false;
                NewSourceInfoBar.Visibility = Visibility.Collapsed;
            }
        }

        private void NewSourceInfoBar_Closed(InfoBar sender, InfoBarClosedEventArgs args)
        {
            sender.Visibility = Visibility.Collapsed;
            foreach (var name in _currentBannerSourceNames)
            {
                _dismissedSourceNames.Add(name);
            }
        }

        private async Task CheckUnconfiguredSourcesAsync()
        {
            try
            {
                var sources = await _windowsMediaService.GetDetectedSourcesAsync();
                var unallowed = sources?.Where(s => !s.IsAllowed && !_dismissedSourceNames.Contains(s.DisplayName))
                                        .Select(s => s.DisplayName).ToList() ?? new List<string>();

                if (unallowed.Count > 0)
                {
                    string names = string.Join(", ", unallowed);
                    string key = unallowed.Count > 1 ? "Home_NewSourcesMultiple" : "Home_NewSourcesSingle";
                    SetNewSourceBanner(true, LocalizationService.Format(key, names), unallowed);
                }
                else
                {
                    SetNewSourceBanner(false);
                }
            }
            catch { }
        }

        private void OnNewSourceDetected(object? sender, string appName)
        {
            this.DispatcherQueue?.TryEnqueue(() =>
            {
                if (_dismissedSourceNames.Contains(appName)) return;
                SetNewSourceBanner(true, LocalizationService.Format("Home_NewSourceDetectedSingle", appName), new[] { appName });
            });
        }

        private void ConfigureSourceButton_Click(object sender, RoutedEventArgs e)
        {
            SetNewSourceBanner(false);
            MainWindow.Current?.NavigateToSourceSettings();
        }

        private void OnNetworkStatusChanged(object sender)
        {
            TriggerNetworkDebounce();
        }

        private void OnNetworkAddressChanged(object? sender, EventArgs e)
        {
            TriggerNetworkDebounce();
        }

        private void TriggerNetworkDebounce()
        {
            this.DispatcherQueue?.TryEnqueue(() =>
            {
                _networkDebounceTimer?.Stop();
                _networkDebounceTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.5) };
                _networkDebounceTimer.Tick += async (s, args) =>
                {
                    _networkDebounceTimer?.Stop();
                    _networkDebounceTimer = null;

                    _dashboardLoaded = false;
                    await LoadDashboardDataAsync(forceRefresh: true);
                };
                _networkDebounceTimer.Start();
            });
        }

        private void OnCacheSynced(object? sender, EventArgs e)
        {
            this.DispatcherQueue?.TryEnqueue(async () =>
            {
                _dashboardLoaded = false;
                await LoadDashboardDataAsync(forceRefresh: true);
            });
        }

        private void OnNowPlayingChanged(object? sender, NowPlayingInfo? info)
        {
            this.DispatcherQueue?.TryEnqueue(async () =>
            {
                if (info == null)
                {
                    SetNowPlayingIdle();
                    return;
                }

                if (info.Track == _lastNowPlayingTrack &&
                    info.Artist == _lastNowPlayingArtist &&
                    info.Album == _lastNowPlayingAlbum &&
                    NowPlayingPanel.Visibility == Visibility.Visible) return;

                _lastNowPlayingTrack = info.Track;
                _lastNowPlayingArtist = info.Artist;
                _lastNowPlayingAlbum = info.Album;
                await ApplyNowPlayingAsync(info.Artist, info.Album, info.Track, null);
            });
        }

        private void OnTrackScrobbled(object? sender, EventArgs e)
        {
            this.DispatcherQueue?.TryEnqueue(async () =>
            {
                _dashboardLoaded = false;
                await LoadDashboardDataAsync(forceRefresh: true);
                var cur = ScrobblerBackgroundService.Instance.CurrentTrack;
                bool isBlocked = cur != null && BlockedRulesService.Instance.IsBlocked(cur.Track, cur.Artist);
                IgnoreUiHelper.SetIgnoreVisual(
                    null,
                    null,
                    NowPlayingStatusBadge,
                    NowPlayingStatusText,
                    ScrobblerBackgroundService.Instance.IsCurrentTrackIgnored,
                    ScrobblerBackgroundService.Instance.HasScrobbledCurrentTrack,
                    isBlocked);
            });
        }

        private string GetActiveSourcesLabel()
        {
            var sources = new List<string>(3);
            if (_listenBrainzProvider.IsLoggedIn()) sources.Add("ListenBrainz");
            if (_lastFmService.IsLoggedIn()) sources.Add("Last.fm");
            if (_libreFmService.IsLoggedIn()) sources.Add("Libre.fm");
            return sources.Count > 0 ? string.Join(" • ", sources) : LocalizationService.GetString("Status_Offline");
        }

        private async Task ApplyNowPlayingAsync(string artist, string album, string track, string? lastFmArtUrl)
        {
            NowPlayingPanel.Visibility = Visibility.Visible;
            NowPlayingSourceText.Text = GetActiveSourcesLabel();
            NowPlayingTrackText.Text = track;
            bool isBlocked = BlockedRulesService.Instance.IsBlocked(track, artist);
            IgnoreUiHelper.SetIgnoreVisual(
                null,
                null,
                NowPlayingStatusBadge,
                NowPlayingStatusText,
                ScrobblerBackgroundService.Instance.IsCurrentTrackIgnored,
                ScrobblerBackgroundService.Instance.HasScrobbledCurrentTrack,
                isBlocked);
            string artistAlbumStr = string.IsNullOrEmpty(album) ? artist : $"{artist} • {album}";
            NowPlayingArtistAlbumText.Text = artistAlbumStr;

            NowPlayingAlbumArtImage.Visibility = Visibility.Collapsed;
            NowPlayingFallbackIcon.Visibility = Visibility.Visible;

            string? artUrl = await _mediaArtResolver.ResolveAlbumArtAsync(artist, album, track, lastFmArtUrl);
            if (!string.IsNullOrEmpty(artUrl))
            {
                try
                {
                    var bmp = new BitmapImage { DecodePixelWidth = 160, UriSource = new Uri(artUrl) };
                    NowPlayingAlbumArtImage.Source = bmp;
                    NowPlayingAlbumArtImage.Visibility = Visibility.Visible;
                    NowPlayingFallbackIcon.Visibility = Visibility.Collapsed;
                }
                catch
                {
                    NowPlayingAlbumArtImage.Visibility = Visibility.Collapsed;
                    NowPlayingFallbackIcon.Visibility = Visibility.Visible;
                }
            }

            _cachedNowPlayingVisible = true;
            _cachedNowPlayingTrack = track;
            _cachedNowPlayingArtistAlbum = artistAlbumStr;
            _cachedNowPlayingArtUrl = artUrl;
        }

        private async Task LoadDashboardDataAsync(bool forceRefresh = false)
        {
            if (_isLoadingDashboard)
            {
                _pendingReload = true;
                _pendingForceRefresh |= forceRefresh;
                return;
            }
            _isLoadingDashboard = true;
            SetRefreshButtonLoading(true);

            try
            {
                while (true)
                {
                    _pendingReload = false;
                    bool currentForceRefresh = forceRefresh || _pendingForceRefresh;
                    _pendingForceRefresh = false;
                    forceRefresh = false;

                    InvalidateExpiredDayCache();

                    if (_dailySnapshot == null)
                    {
                        RenderCardsLoading();
                        HideVibePhrase();
                    }

                    try
                    {
                        bool isLbLoggedIn = _listenBrainzProvider.IsLoggedIn();
                        bool isLibreFmLoggedIn = _libreFmService.IsLoggedIn();
                        var (lbUsername, _) = _listenBrainzProvider.GetUserSession();
                        var (lfmUsername, _) = _lastFmService.GetUserSession();
                        var (libreUsername, _) = _libreFmService.GetUserSession();

                        string displayName = ResolveDisplayName(lbUsername, lfmUsername, libreUsername);
                        if (_cachedGreeting == null || currentForceRefresh || _lastDashboardFetchDate != DateTime.Today)
                        {
                            _cachedGreeting = BuildDashboardGreeting(displayName);
                        }
                        DashboardTitleText.Text = _cachedGreeting;

                        DateTime todayMidnight = DateTime.Today;
                        long todayUts = new DateTimeOffset(todayMidnight).ToUnixTimeSeconds();

                        bool useListenBrainz = isLbLoggedIn && !string.IsNullOrEmpty(lbUsername);
                        bool useLibreFm = !useListenBrainz && isLibreFmLoggedIn && !string.IsNullOrEmpty(libreUsername);
                        bool remoteExpected = useListenBrainz || useLibreFm;

                        var localTodayTask = LocalHistoryService.Instance.GetRecentScrobblesAsync(500, todayUts);
                        var localRecentTask = LocalHistoryService.Instance.GetRecentScrobblesAsync(5);
                        await Task.WhenAll(localTodayTask, localRecentTask);

                        var localToday = NormalizeTracksForDailyStats(await localTodayTask);
                        var localRecent = await localRecentTask;

                        if (localToday.Count > 0 && (_dailySnapshot == null || _dailySnapshot.IsEmpty || !remoteExpected || localToday.Count >= _dailySnapshot.TrackCount))
                        {
                            var localSnapshot = BuildDailySnapshot(localToday, DateTime.Now);
                            _dailySnapshot = localSnapshot;
                            _dailySnapshotStaleOnError = false;
                            RenderDailySnapshot(localSnapshot);
                        }

                        if (localRecent.Count > 0 && _cachedRecentScrobbles.Count == 0)
                        {
                            ApplyRecentScrobbles(localRecent);
                        }

                        if (!remoteExpected)
                        {
                            _startupRetryAttempts = 0;
                            _startupRetryTimer?.Stop();
                            _startupRetryTimer = null;

                            if (localToday.Count == 0)
                            {
                                _dailySnapshot = BuildEmptySnapshot(DateTime.Now);
                                _dailySnapshotStaleOnError = false;
                                ClearVibeCache();
                                RenderEmptyToday();
                                HideVibePhrase();
                            }
                            else
                            {
                                StartVibeFetch(localToday, useListenBrainz: false, forceRefresh: currentForceRefresh);
                            }

                            ApplyRecentScrobbles(localRecent);

                            _dashboardLoaded = true;
                            _lastDashboardFetchUtc = DateTime.UtcNow;
                            _lastDashboardFetchDate = DateTime.Today;
                        }
                        else
                        {
                            bool todayOk = false;
                            bool recentOk = false;
                            List<ScrobbleTrack> remoteToday = new();
                            List<ScrobbleTrack> remoteRecent = new();

                            if (useListenBrainz)
                            {
                                var todayTask = _listenBrainzProvider.TryGetRecentListensAsync(lbUsername!, count: 200, minTimestamp: todayUts, forceRefresh: currentForceRefresh);
                                var recentTask = _listenBrainzProvider.TryGetRecentListensAsync(lbUsername!, count: 5, forceRefresh: currentForceRefresh);
                                await Task.WhenAll(todayTask, recentTask);

                                (todayOk, remoteToday) = await todayTask;
                                (recentOk, remoteRecent) = await recentTask;
                            }
                            else if (useLibreFm)
                            {
                                var todayTask = _libreFmService.TryGetRecentTracksAsync(libreUsername!, count: 200, fromTimestamp: todayUts, forceRefresh: currentForceRefresh);
                                var recentTask = _libreFmService.TryGetRecentTracksAsync(libreUsername!, count: 5, forceRefresh: currentForceRefresh);
                                await Task.WhenAll(todayTask, recentTask);

                                (todayOk, remoteToday) = await todayTask;
                                (recentOk, remoteRecent) = await recentTask;
                            }

                            if (todayOk)
                            {
                                _startupRetryAttempts = 0;
                                _startupRetryTimer?.Stop();
                                _startupRetryTimer = null;

                                var normalizedRemoteToday = NormalizeTracksForDailyStats(remoteToday);
                                var effectiveToday = normalizedRemoteToday.Count >= localToday.Count
                                    ? normalizedRemoteToday
                                    : localToday;

                                if (effectiveToday.Count == 0)
                                {
                                    _dailySnapshot = BuildEmptySnapshot(DateTime.Now);
                                    _dailySnapshotStaleOnError = false;
                                    ClearVibeCache();
                                    RenderEmptyToday();
                                    HideVibePhrase();
                                }
                                else
                                {
                                    var snapshot = BuildDailySnapshot(effectiveToday, DateTime.Now);
                                    _dailySnapshot = snapshot;
                                    _dailySnapshotStaleOnError = false;
                                    RenderDailySnapshot(snapshot);

                                    var vibeSource = normalizedRemoteToday.Count > 0 ? normalizedRemoteToday : effectiveToday;
                                    StartVibeFetch(vibeSource, useListenBrainz, forceRefresh: currentForceRefresh);
                                }

                                if (recentOk && (remoteRecent.Count > 0 || localRecent.Count == 0))
                                {
                                    ApplyRecentScrobbles(remoteRecent);
                                }
                                else if (localRecent.Count > 0)
                                {
                                    ApplyRecentScrobbles(localRecent);
                                }

                                _dashboardLoaded = true;
                                _lastDashboardFetchUtc = DateTime.UtcNow;
                                _lastDashboardFetchDate = DateTime.Today;
                            }
                            else
                            {
                                ScheduleStartupRetry();
                                ApplyFailedState();
                            }
                        }

                        await RefreshOfflineStatusAsync(OfflineCacheWorker.Instance.OfflineMode);
                    }
                    catch (Exception ex)
                    {
                        LogService.LogError("[Dashboard Error] Failed to load dashboard data", ex);
                        ApplyFailedState();
                        await RefreshOfflineStatusAsync(isOffline: true);
                    }

                    if (!_pendingReload) break;
                }
            }
            finally
            {
                _isLoadingDashboard = false;
                SetRefreshButtonLoading(false);
            }
        }

        private void ApplyFailedState()
        {
            InvalidateExpiredDayCache();
            if (_dailySnapshot != null)
            {
                _dailySnapshotStaleOnError = true;
                RenderFailedWithCache(_dailySnapshot);
                if (!_dailySnapshot.IsEmpty && _cachedVibeDate == DateTime.Today && !string.IsNullOrEmpty(_cachedVibePhrase))
                {
                    ShowVibePhrase(_cachedVibePhrase);
                }
                else
                {
                    HideVibePhrase();
                }
            }
            else
            {
                RenderFailedNoCache();
                HideVibePhrase();
            }
        }

        private static string ResolveDisplayName(string? lbUsername, string? lfmUsername, string? libreUsername)
        {
            string? customDisplayName = SettingsService.GetDisplayName();
            if (!string.IsNullOrEmpty(customDisplayName)) return customDisplayName;
            if (!string.IsNullOrEmpty(lbUsername)) return lbUsername;
            if (!string.IsNullOrEmpty(lfmUsername)) return lfmUsername;
            if (!string.IsNullOrEmpty(libreUsername)) return libreUsername;
            return LocalizationService.GetString("Common_User");
        }

        private static List<ScrobbleTrack> NormalizeTracksForDailyStats(List<ScrobbleTrack> rawTracks)
        {
            var result = new List<ScrobbleTrack>(rawTracks.Count);
            foreach (var track in rawTracks)
            {
                if (track.IsNowPlaying) continue;
                var (editedTrack, editedArtist, editedAlbum, _) = TrackEditRulesService.Instance.Apply(track.Name, track.Artist, track.Album, string.Empty);
                result.Add(new ScrobbleTrack
                {
                    Name = editedTrack,
                    Artist = editedArtist,
                    Album = editedAlbum,
                    AlbumArtUrl = track.AlbumArtUrl,
                    IsLoved = track.IsLoved,
                    PlayedAt = track.PlayedAt,
                    RecordingMsid = track.RecordingMsid,
                    RecordingMbid = track.RecordingMbid
                });
            }
            return result;
        }

        private static DailyDashboardSnapshot BuildEmptySnapshot(DateTime updatedAtLocal)
        {
            string emptyText = LocalizationService.GetString("Home_EmptyToday");
            return new DailyDashboardSnapshot
            {
                Date = DateTime.Today,
                UpdatedAtLocal = updatedAtLocal,
                IsEmpty = true,
                TrackCount = 0,
                ScrobblesValue = "0",
                ScrobblesSubtext = emptyText,
                TimeValue = LocalizationService.Format("Home_MinutesOnly", 0),
                TimeSubtext = emptyText,
                TopArtistValue = "—",
                TopArtistSubtext = emptyText,
                TopAlbumValue = "—",
                TopAlbumSubtext = emptyText
            };
        }

        private static DailyDashboardSnapshot BuildDailySnapshot(List<ScrobbleTrack> tracksToday, DateTime updatedAtLocal)
        {
            var artistGroups = tracksToday
                .Where(t => !string.IsNullOrWhiteSpace(t.Artist))
                .GroupBy(t => t.Artist.Trim(), StringComparer.OrdinalIgnoreCase)
                .OrderByDescending(g => g.Count())
                .ToList();

            int scrobblesCount = tracksToday.Count;
            string scrobblesValue = $"{scrobblesCount:N0}";
            string scrobblesSubtext = artistGroups.Count switch
            {
                0 => scrobblesCount == 1
                    ? LocalizationService.GetString("Home_TrackScrobbledSingular")
                    : LocalizationService.Format("Home_TracksScrobbledPlural", scrobblesValue),
                1 => LocalizationService.GetString("Home_DifferentArtistsSingular"),
                _ => LocalizationService.Format("Home_DifferentArtistsPlural", $"{artistGroups.Count:N0}")
            };

            int minutesToday = (int)Math.Round(scrobblesCount * 3.5);
            string timeValue;
            if (minutesToday >= 60)
            {
                int hrs = minutesToday / 60;
                int mins = minutesToday % 60;
                timeValue = mins > 0
                    ? LocalizationService.Format("Home_HoursMinutes", hrs, mins)
                    : LocalizationService.Format("Home_HoursOnly", hrs);
            }
            else
            {
                timeValue = LocalizationService.Format("Home_MinutesOnly", minutesToday);
            }
            string timeSubtext = LocalizationService.GetString("Home_EstimatedListeningTime");

            string topArtistValue;
            string topArtistSubtext;
            string? topArtistTooltip = null;

            if (artistGroups.Count == 0)
            {
                topArtistValue = "—";
                topArtistSubtext = string.Empty;
            }
            else if (artistGroups.Count > 1 && artistGroups[0].Count() == 1)
            {
                topArtistValue = $"{artistGroups.Count:N0}";
                topArtistSubtext = LocalizationService.GetString("Home_DistinctArtistsToday");
            }
            else
            {
                var topArtist = artistGroups[0];
                string artistName = topArtist.First().Artist.Trim();
                int plays = topArtist.Count();
                topArtistValue = artistName;
                topArtistTooltip = artistName;
                topArtistSubtext = plays == 1
                    ? LocalizationService.GetString("Home_PlaysTodaySingular")
                    : LocalizationService.Format("Home_PlaysTodayPlural", $"{plays:N0}");
            }

            var albumGroups = tracksToday
                .Where(t => !string.IsNullOrWhiteSpace(t.Album))
                .GroupBy(t => t.Album.Trim(), StringComparer.OrdinalIgnoreCase)
                .OrderByDescending(g => g.Count())
                .ToList();

            string topAlbumValue;
            string topAlbumSubtext;
            string? topAlbumTooltip = null;

            if (albumGroups.Count == 0)
            {
                topAlbumValue = "—";
                topAlbumSubtext = LocalizationService.GetString("Home_NoAlbumMetadataToday");
            }
            else if (albumGroups.Count > 1 && albumGroups[0].Count() == 1)
            {
                topAlbumValue = $"{albumGroups.Count:N0}";
                topAlbumSubtext = LocalizationService.GetString("Home_DistinctAlbumsToday");
            }
            else
            {
                var topAlbum = albumGroups[0];
                string albumName = topAlbum.First().Album.Trim();
                int plays = topAlbum.Count();
                topAlbumValue = albumName;
                topAlbumTooltip = albumName;
                topAlbumSubtext = plays == 1
                    ? LocalizationService.GetString("Home_PlaysTodaySingular")
                    : LocalizationService.Format("Home_PlaysTodayPlural", $"{plays:N0}");
            }

            return new DailyDashboardSnapshot
            {
                Date = DateTime.Today,
                UpdatedAtLocal = updatedAtLocal,
                IsEmpty = false,
                TrackCount = scrobblesCount,
                ScrobblesValue = scrobblesValue,
                ScrobblesSubtext = scrobblesSubtext,
                TimeValue = timeValue,
                TimeSubtext = timeSubtext,
                TopArtistValue = topArtistValue,
                TopArtistSubtext = topArtistSubtext,
                TopArtistTooltip = topArtistTooltip,
                TopAlbumValue = topAlbumValue,
                TopAlbumSubtext = topAlbumSubtext,
                TopAlbumTooltip = topAlbumTooltip
            };
        }

        private void ApplyRecentScrobbles(List<ScrobbleTrack> recentHistory)
        {
            var historyTracks = recentHistory.Where(t => !t.IsNowPlaying).Take(5).ToList();
            var historyItems = historyTracks.Select(t =>
            {
                var (editedTrack, editedArtist, editedAlbum, _) = TrackEditRulesService.Instance.Apply(t.Name, t.Artist, t.Album, string.Empty);
                var cached = _cachedRecentScrobbles.FirstOrDefault(c => c.TrackName == editedTrack && c.ArtistName == editedArtist && !string.IsNullOrEmpty(c.CoverUrl));
                return new ScrobbleItem
                {
                    TrackName = editedTrack,
                    ArtistName = editedArtist,
                    AlbumName = editedAlbum,
                    CoverUrl = cached?.CoverUrl ?? string.Empty,
                    Timestamp = t.PlayedAt?.LocalDateTime ?? DateTime.Now,
                    IsNowPlaying = false,
                    IsFavorite = t.IsLoved
                };
            }).ToList();

            bool recentChanged = historyItems.Count > 0 && (
                ScrobblesPage.CachedScrobbles.Count == 0
                || ScrobblesPage.CachedScrobbles[0].TrackName != historyItems[0].TrackName
                || ScrobblesPage.CachedScrobbles[0].ArtistName != historyItems[0].ArtistName
                || Math.Abs((ScrobblesPage.CachedScrobbles[0].Timestamp - historyItems[0].Timestamp).TotalSeconds) > 5);

            _cachedRecentScrobbles.Clear();
            _cachedRecentScrobbles.AddRange(historyItems);
            RenderRecentScrobbles(historyItems);
            if (recentChanged)
            {
                ScrobblesPage.InvalidateCache();
            }
            if (historyItems.Count > 0)
            {
                var trackInfos = historyItems.Select((item, idx) =>
                    (item.ArtistName, (string?)item.AlbumName, item.TrackName, (string?)historyTracks[idx].AlbumArtUrl)).ToList();
                LoadArtProgressively(historyItems, trackInfos);
            }
        }

        private void StartVibeFetch(List<ScrobbleTrack> tracksToday, bool useListenBrainz, bool forceRefresh)
        {
            if (tracksToday.Count == 0)
            {
                ClearVibeCache();
                HideVibePhrase();
                return;
            }

            string signature = $"{DateTime.Today:yyyyMMdd}|{tracksToday.Count}|{tracksToday[0].Artist}|{tracksToday[0].Name}";
            if (!forceRefresh
                && _cachedVibeDate == DateTime.Today
                && _cachedVibeSignature == signature
                && !string.IsNullOrEmpty(_cachedVibePhrase))
            {
                ShowVibePhrase(_cachedVibePhrase);
                return;
            }

            _vibeCts?.Cancel();
            _vibeCts?.Dispose();
            _vibeCts = new CancellationTokenSource();
            var ct = _vibeCts.Token;
            int generation = ++_vibeGeneration;
            var tracksSnapshot = tracksToday.ToList();
            var dq = this.DispatcherQueue;

            _ = Task.Run(async () =>
            {
                try
                {
                    var vibe = await ResolveDailyVibeAsync(tracksSnapshot, useListenBrainz, ct);
                    if (ct.IsCancellationRequested || generation != _vibeGeneration) return;

                    dq?.TryEnqueue(() =>
                    {
                        if (ct.IsCancellationRequested || generation != _vibeGeneration) return;
                        InvalidateExpiredDayCache();
                        if (_dailySnapshot == null || _dailySnapshot.IsEmpty)
                        {
                            HideVibePhrase();
                            return;
                        }

                        if (vibe.Kind == DailyVibeKind.None)
                        {
                            if (_cachedVibeDate == DateTime.Today && !string.IsNullOrEmpty(_cachedVibePhrase))
                            {
                                ShowVibePhrase(_cachedVibePhrase);
                            }
                            else
                            {
                                HideVibePhrase();
                            }
                            return;
                        }

                        string genreKey = vibe.Kind == DailyVibeKind.Eclectic ? "__eclectic__" : vibe.Genre ?? string.Empty;
                        string phrase;
                        if (!forceRefresh
                            && _cachedVibeDate == DateTime.Today
                            && string.Equals(_cachedVibeGenreKey, genreKey, StringComparison.OrdinalIgnoreCase)
                            && !string.IsNullOrEmpty(_cachedVibePhrase))
                        {
                            phrase = _cachedVibePhrase;
                        }
                        else
                        {
                            phrase = BuildVibePhrase(vibe);
                        }

                        _cachedVibeDate = DateTime.Today;
                        _cachedVibeGenreKey = genreKey;
                        _cachedVibeSignature = signature;
                        _cachedVibePhrase = phrase;
                        ShowVibePhrase(phrase);
                    });
                }
                catch (OperationCanceledException)
                {
                }
                catch (Exception ex)
                {
                    LogService.LogError("[HomePage] Failed to resolve daily vibe", ex);
                }
            }, ct);
        }

        private async Task<DailyVibeResult> ResolveDailyVibeAsync(List<ScrobbleTrack> tracksToday, bool useListenBrainz, CancellationToken cancellationToken)
        {
            if (useListenBrainz)
            {
                var mbids = tracksToday
                    .Where(t => !string.IsNullOrWhiteSpace(t.RecordingMbid))
                    .Select(t => t.RecordingMbid!)
                    .ToList();

                if (mbids.Count > 0)
                {
                    var lbVibe = await _listenBrainzProvider.GetDailyVibeForRecordingsAsync(mbids, cancellationToken);
                    if (lbVibe.Kind != DailyVibeKind.None)
                    {
                        return lbVibe;
                    }
                }
            }

            var topArtists = tracksToday
                .Where(t => !string.IsNullOrWhiteSpace(t.Artist))
                .GroupBy(t => t.Artist.Trim(), StringComparer.OrdinalIgnoreCase)
                .OrderByDescending(g => g.Count())
                .Take(5)
                .Select(g => (Artist: g.First().Artist.Trim(), Plays: g.Count(), SampleTrack: g.First().Name))
                .ToList();

            if (topArtists.Count == 0)
            {
                return new DailyVibeResult(DailyVibeKind.None);
            }

            var tagTasks = topArtists.Select(a => _lastFmService.GetArtistPrimaryTagAsync(a.Artist, cancellationToken)).ToList();
            var artistTags = await Task.WhenAll(tagTasks);

            var primaryGenreCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < topArtists.Count; i++)
            {
                string? tag = artistTags[i];
                if (!string.IsNullOrWhiteSpace(tag))
                {
                    primaryGenreCounts[tag] = primaryGenreCounts.TryGetValue(tag, out int existing)
                        ? existing + topArtists[i].Plays
                        : topArtists[i].Plays;
                }
            }

            if (primaryGenreCounts.Count > 0)
            {
                return ListenBrainzProvider.ClassifyVibeFromGenreCounts(primaryGenreCounts);
            }

            var lookupCandidates = topArtists
                .Where(a => !string.IsNullOrWhiteSpace(a.SampleTrack))
                .Take(4)
                .ToList();

            if (lookupCandidates.Count > 0)
            {
                var lookupTasks = lookupCandidates.Select(c => _listenBrainzProvider.LookupRecordingMbidAsync(c.Artist, c.SampleTrack, cancellationToken)).ToList();
                var resolvedMbids = await Task.WhenAll(lookupTasks);
                var weightedMbids = new List<string>();
                for (int i = 0; i < lookupCandidates.Count; i++)
                {
                    string? mbid = resolvedMbids[i];
                    if (string.IsNullOrWhiteSpace(mbid)) continue;
                    for (int p = 0; p < lookupCandidates[i].Plays; p++)
                    {
                        weightedMbids.Add(mbid);
                    }
                }

                if (weightedMbids.Count > 0)
                {
                    return await _listenBrainzProvider.GetDailyVibeForRecordingsAsync(weightedMbids, cancellationToken);
                }
            }

            return new DailyVibeResult(DailyVibeKind.None);
        }

        private static string BuildVibePhrase(DailyVibeResult vibe)
        {
            if (vibe.Kind == DailyVibeKind.Eclectic)
            {
                string[] mixedKeys = new[]
                {
                    "Home_VibeMixed1",
                    "Home_VibeMixed2"
                };
                return LocalizationService.GetString(mixedKeys[Random.Shared.Next(mixedKeys.Length)]);
            }

            string[] tagKeys = new[]
            {
                "Home_VibeTag1",
                "Home_VibeTag2",
                "Home_VibeTag3",
                "Home_VibeTag4"
            };
            string key = tagKeys[Random.Shared.Next(tagKeys.Length)];
            return LocalizationService.Format(key, vibe.Genre ?? string.Empty);
        }

        private void ScheduleStartupRetry()
        {
            if (_startupRetryAttempts >= 3 || _startupRetryTimer != null) return;
            _startupRetryAttempts++;

            _startupRetryTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
            _startupRetryTimer.Tick += async (s, args) =>
            {
                _startupRetryTimer?.Stop();
                _startupRetryTimer = null;
                await LoadDashboardDataAsync(forceRefresh: true);
            };
            _startupRetryTimer.Start();
        }

        private static string BuildDashboardGreeting(string displayName)
        {
            int hour = DateTime.Now.Hour;
            string[] keys = hour switch
            {
                >= 5 and < 12 => new[]
                {
                    "Home_GreetingMorning1",
                    "Home_GreetingMorning2",
                    "Home_GreetingMorning3"
                },
                >= 12 and < 18 => new[]
                {
                    "Home_GreetingAfternoon1",
                    "Home_GreetingAfternoon2",
                    "Home_GreetingAfternoon3"
                },
                >= 18 and < 23 => new[]
                {
                    "Home_GreetingEvening1",
                    "Home_GreetingEvening2",
                    "Home_GreetingEvening3"
                },
                _ => new[]
                {
                    "Home_GreetingNight1",
                    "Home_GreetingNight2",
                    "Home_GreetingNight3"
                }
            };

            string key = keys[Random.Shared.Next(keys.Length)];
            return LocalizationService.Format(key, displayName);
        }

        private void ExternalLink_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button button && button.Tag is string url && !string.IsNullOrEmpty(url))
            {
                try
                {
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                    {
                        FileName = url,
                        UseShellExecute = true
                    });
                }
                catch
                {
                    try
                    {
                        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                        {
                            FileName = "cmd",
                            Arguments = $"/c start \"\" \"{url.Replace("&", "^&")}\"",
                            UseShellExecute = false,
                            CreateNoWindow = true
                        });
                    }
                    catch
                    {
                    }
                }
            }
        }

        public void SetOfflineStatus(bool isOffline, IReadOnlyDictionary<string, int>? pendingByProvider = null, bool? hasInternetOverride = null, bool isAuthError = false, string? customMessage = null)
        {
            var orderedProviders = new List<(string Name, int Count)>();
            if (pendingByProvider != null && pendingByProvider.Count > 0)
            {
                string[] preferredOrder = new[] { "Last.fm", "ListenBrainz", "Libre.fm" };
                foreach (string name in preferredOrder)
                {
                    if (pendingByProvider.TryGetValue(name, out int providerCount) && providerCount > 0)
                    {
                        orderedProviders.Add((name, providerCount));
                    }
                }
                foreach (var kv in pendingByProvider)
                {
                    if (kv.Value > 0 && !orderedProviders.Any(p => string.Equals(p.Name, kv.Key, StringComparison.OrdinalIgnoreCase)))
                    {
                        orderedProviders.Add((kv.Key, kv.Value));
                    }
                }
            }

            int pendingCount = orderedProviders.Sum(p => p.Count);
            if (!isOffline && !isAuthError && pendingCount == 0)
            {
                OfflineStatusInfoBar.IsOpen = false;
                OfflineStatusInfoBar.Visibility = Visibility.Collapsed;
                _cachedOfflineBannerOpen = false;
                return;
            }

            bool hasInternet = hasInternetOverride ?? OfflineCacheWorker.IsInternetAvailable();

            if (isAuthError)
            {
                OfflineStatusInfoBar.Severity = InfoBarSeverity.Error;
                OfflineStatusInfoBar.Title = LocalizationService.GetString("Home_AuthErrorTitle");
                OfflineStatusInfoBar.Message = customMessage ?? LocalizationService.GetString("Home_AuthErrorMessage");
                ForceSyncButton.Content = LocalizationService.GetString("Home_GoToAccount");
                ForceSyncButton.Tag = "AccountPage";
            }
            else if (pendingCount > 0)
            {
                OfflineStatusInfoBar.Severity = InfoBarSeverity.Warning;
                if (!hasInternet)
                {
                    OfflineStatusInfoBar.Title = LocalizationService.GetString("Home_NoInternetTitle");
                    if (orderedProviders.Count == 1)
                    {
                        var single = orderedProviders[0];
                        string countText = single.Count == 1
                            ? LocalizationService.GetString("Common_OneScrobble")
                            : LocalizationService.Format("Common_ManyScrobbles", single.Count);
                        OfflineStatusInfoBar.Message = customMessage ?? LocalizationService.Format("Home_NoInternetPendingSingle", countText, single.Name);
                    }
                    else
                    {
                        string breakdown = string.Join(", ", orderedProviders.Select(p => $"{p.Name}: {p.Count}"));
                        OfflineStatusInfoBar.Message = customMessage ?? LocalizationService.Format("Home_NoInternetPendingMultiple", breakdown);
                    }
                }
                else if (orderedProviders.Count == 1)
                {
                    var single = orderedProviders[0];
                    string countText = single.Count == 1
                        ? LocalizationService.GetString("Common_OneScrobble")
                        : LocalizationService.Format("Common_ManyScrobbles", single.Count);
                    OfflineStatusInfoBar.Title = LocalizationService.Format("Home_ProviderOfflineTitle", single.Name);
                    OfflineStatusInfoBar.Message = customMessage ?? LocalizationService.Format("Home_ProviderOfflineSingleMessage", single.Name, countText);
                }
                else
                {
                    string providerNames = string.Join(", ", orderedProviders.Select(p => p.Name));
                    string breakdown = string.Join(", ", orderedProviders.Select(p => $"{p.Name} ({p.Count})"));
                    OfflineStatusInfoBar.Title = LocalizationService.Format("Home_ProviderOfflineTitle", providerNames);
                    OfflineStatusInfoBar.Message = customMessage ?? LocalizationService.Format("Home_ProviderOfflineMultipleMessage", breakdown);
                }

                ForceSyncButton.Content = LocalizationService.GetString("Common_SyncNow");
                ForceSyncButton.Tag = "Sync";
            }
            else
            {
                OfflineStatusInfoBar.Severity = InfoBarSeverity.Warning;
                OfflineStatusInfoBar.Title = LocalizationService.GetString(hasInternet ? "Home_OfflineTitle" : "Home_NoInternetTitle");
                OfflineStatusInfoBar.Message = customMessage ?? LocalizationService.GetString("Home_OfflineMessage");
                ForceSyncButton.Content = LocalizationService.GetString("Home_ForceSync");
                ForceSyncButton.Tag = "Sync";
            }

            OfflineStatusInfoBar.Visibility = Visibility.Visible;
            OfflineStatusInfoBar.IsOpen = true;
            _cachedOfflineBannerOpen = true;
            _cachedOfflineSeverity = OfflineStatusInfoBar.Severity;
            _cachedOfflineTitle = OfflineStatusInfoBar.Title;
            _cachedOfflineMessage = OfflineStatusInfoBar.Message;
            _cachedOfflineButtonContent = ForceSyncButton.Content as string;
            _cachedOfflineButtonTag = ForceSyncButton.Tag as string;
        }

        private async void ForceSyncButton_Click(object sender, RoutedEventArgs e)
        {
            if (ForceSyncButton.Tag is string tag && tag == "AccountPage")
            {
                Frame?.Navigate(typeof(AccountPage));
                return;
            }

            ForceSyncButton.IsEnabled = false;
            await OfflineCacheWorker.Instance.ForceSyncAsync();
            ForceSyncButton.IsEnabled = true;
        }

        private void OnCurrentTrackIgnoredChanged(object? sender, bool isIgnored)
        {
            this.DispatcherQueue?.TryEnqueue(() =>
            {
                var cur = ScrobblerBackgroundService.Instance.CurrentTrack;
                bool isBlocked = cur != null && BlockedRulesService.Instance.IsBlocked(cur.Track, cur.Artist);
                IgnoreUiHelper.SetIgnoreVisual(
                    null,
                    null,
                    NowPlayingStatusBadge,
                    NowPlayingStatusText,
                    isIgnored,
                    ScrobblerBackgroundService.Instance.HasScrobbledCurrentTrack,
                    isBlocked);
            });
        }

        private void OnScrobbleStatusChanged(object? sender, ScrobbleStatusInfo e)
        {
            this.DispatcherQueue?.TryEnqueue(() =>
            {
                var cur = ScrobblerBackgroundService.Instance.CurrentTrack;
                bool isBlocked = cur != null && BlockedRulesService.Instance.IsBlocked(cur.Track, cur.Artist);
                IgnoreUiHelper.SetIgnoreVisual(
                    null,
                    null,
                    NowPlayingStatusBadge,
                    NowPlayingStatusText,
                    ScrobblerBackgroundService.Instance.IsCurrentTrackIgnored,
                    ScrobblerBackgroundService.Instance.HasScrobbledCurrentTrack,
                    isBlocked);
            });
        }

        private void OnBlockedRulesChanged(object? sender, EventArgs e)
        {
            this.DispatcherQueue?.TryEnqueue(() =>
            {
                var cur = ScrobblerBackgroundService.Instance.CurrentTrack;
                bool isBlocked = cur != null && BlockedRulesService.Instance.IsBlocked(cur.Track, cur.Artist);
                IgnoreUiHelper.SetIgnoreVisual(
                    null,
                    null,
                    NowPlayingStatusBadge,
                    NowPlayingStatusText,
                    ScrobblerBackgroundService.Instance.IsCurrentTrackIgnored,
                    ScrobblerBackgroundService.Instance.HasScrobbledCurrentTrack,
                    isBlocked);
            });
        }

        private void NowPlayingCard_PointerPressed(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
        {
            Frame?.Navigate(typeof(ScrobblesPage));
        }

        private void RenderRecentScrobbles(List<ScrobbleItem> items)
        {
            if (RecentScrobblesContainer == null || EmptyRecentScrobblesContainer == null) return;
            RecentScrobblesContainer.Children.Clear();

            if (items.Count == 0)
            {
                EmptyRecentScrobblesContainer.Visibility = Visibility.Visible;
                RecentScrobblesContainer.Visibility = Visibility.Collapsed;
                return;
            }

            EmptyRecentScrobblesContainer.Visibility = Visibility.Collapsed;
            RecentScrobblesContainer.Visibility = Visibility.Visible;
            foreach (var item in items)
            {
                var card = CreateScrobbleCardUI(item);
                RecentScrobblesContainer.Children.Add(card);
            }
        }

        private Border CreateScrobbleCardUI(ScrobbleItem item)
        {
            var grid = new Grid { ColumnSpacing = 16 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var artBorder = (Border)Microsoft.UI.Xaml.Markup.XamlReader.Load(@"
<Border xmlns=""http://schemas.microsoft.com/winfx/2006/xaml/presentation""
        Width=""52"" Height=""52"" CornerRadius=""6""
        Background=""{ThemeResource LayerFillColorDefaultBrush}"" />");

            var artGrid = new Grid();
            var icon = new FluentIcons.WinUI.SymbolIcon
            {
                Symbol = FluentIcons.Common.Symbol.MusicNote1,
                FontSize = 24,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            artGrid.Children.Add(icon);

            var img = new Image
            {
                Width = 52,
                Height = 52,
                Stretch = Microsoft.UI.Xaml.Media.Stretch.UniformToFill,
                Visibility = Visibility.Collapsed
            };

            Action updateImageAction = () =>
            {
                if (!string.IsNullOrEmpty(item.CoverUrl))
                {
                    try
                    {
                        var bmp = new BitmapImage { DecodePixelWidth = 104, UriSource = new Uri(item.CoverUrl) };
                        img.Source = bmp;
                        img.Visibility = Visibility.Visible;
                        icon.Visibility = Visibility.Collapsed;
                    }
                    catch
                    {
                        img.Visibility = Visibility.Collapsed;
                        icon.Visibility = Visibility.Visible;
                    }
                }
            };

            updateImageAction();

            item.PropertyChanged += (s, e) =>
            {
                if (e.PropertyName == nameof(ScrobbleItem.CoverUrl))
                {
                    this.DispatcherQueue?.TryEnqueue(() => updateImageAction());
                }
            };

            artGrid.Children.Add(img);
            artBorder.Child = artGrid;
            Grid.SetColumn(artBorder, 0);
            grid.Children.Add(artBorder);

            var infoStack = new StackPanel
            {
                VerticalAlignment = VerticalAlignment.Center,
                Spacing = 2
            };

            var titleText = new TextBlock
            {
                Text = item.TrackName,
                Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"],
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            infoStack.Children.Add(titleText);

            var subStack = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 4
            };

            var artistText = new TextBlock
            {
                Text = item.ArtistName,
                Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            subStack.Children.Add(artistText);

            if (!string.IsNullOrWhiteSpace(item.AlbumName))
            {
                var dotText = new TextBlock
                {
                    Text = "•",
                    Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"]
                };

                var albumText = new TextBlock
                {
                    Text = item.AlbumName,
                    Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
                    TextTrimming = TextTrimming.CharacterEllipsis
                };

                subStack.Children.Add(dotText);
                subStack.Children.Add(albumText);
            }

            infoStack.Children.Add(subStack);

            Grid.SetColumn(infoStack, 1);
            grid.Children.Add(infoStack);

            var rightStack = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                VerticalAlignment = VerticalAlignment.Center
            };

            var timeText = new TextBlock
            {
                Text = item.TimeFormatted,
                VerticalAlignment = VerticalAlignment.Center,
                Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
                Margin = new Thickness(8, 0, 0, 0)
            };
            rightStack.Children.Add(timeText);



            Grid.SetColumn(rightStack, 2);
            grid.Children.Add(rightStack);

            var outerBorder = (Border)Microsoft.UI.Xaml.Markup.XamlReader.Load(@"
<Border xmlns=""http://schemas.microsoft.com/winfx/2006/xaml/presentation""
        Background=""{ThemeResource CardBackgroundFillColorDefaultBrush}""
        BorderBrush=""{ThemeResource CardStrokeColorDefaultBrush}""
        BorderThickness=""1""
        CornerRadius=""8""
        Padding=""14""
        Margin=""0,0,0,8"" />");

            outerBorder.PointerPressed += (s, ev) => Frame?.Navigate(typeof(ScrobblesPage));
            ToolTipService.SetToolTip(outerBorder, LocalizationService.GetString("Home_ViewInScrobbles"));
            outerBorder.Child = grid;
            return outerBorder;
        }

        private void LoadArtProgressively(
            List<ScrobbleItem> items,
            List<(string Artist, string? Album, string Name, string? AlbumArtUrl)> trackInfos)
        {
            var dq = this.DispatcherQueue;
            for (int i = 0; i < items.Count; i++)
            {
                var item = items[i];
                var (artist, album, name, artUrl) = trackInfos[i];
                if (!string.IsNullOrEmpty(item.CoverUrl)) continue;

                _ = Task.Run(async () =>
                {
                    try
                    {
                        string? resolved = await _mediaArtResolver.ResolveAlbumArtAsync(artist, album ?? string.Empty, name, artUrl);
                        if (!string.IsNullOrEmpty(resolved) && dq != null)
                        {
                            dq.TryEnqueue(() =>
                            {
                                item.CoverUrl = resolved;
                            });
                        }
                    }
                    catch { }
                });
            }
        }

        private void ScrollViewer_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (MainContentPanel == null) return;
            MainContentPanel.HorizontalAlignment = HorizontalAlignment.Center;
            MainContentPanel.Width = Math.Max(0, (e.NewSize.Width - 64) * 0.9);
        }
    }
}
