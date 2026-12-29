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

        private static readonly List<ScrobbleItem> _cachedRecentScrobbles = new();

        private static string? _cachedTitle;
        private static string? _cachedSubtitle;
        private static string? _cachedScrobblesToday;
        private static string? _cachedScrobblesTodaySub;
        private static string? _cachedMinutesToday;
        private static string? _cachedMinutesTodaySub;
        private static string? _cachedVibeCardTitle;
        private static bool _cachedVibeIsArtistMode;
        private static string? _cachedVibeToday;
        private static string? _cachedVibeTodaySub;
        private static string? _cachedTotalScrobbles;
        private static string? _cachedTotalScrobblesSub;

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
        private bool _isRefreshing;
        private CancellationTokenSource? _refreshCts;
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
        }

        private static bool IsDashboardStale()
        {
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
            if (_cachedTitle != null) DashboardTitleText.Text = _cachedTitle;
            if (_cachedSubtitle != null) DashboardSubtitleText.Text = _cachedSubtitle;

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
            if (_cachedScrobblesToday != null) ScrobblesTodayText.Text = _cachedScrobblesToday;
            if (_cachedScrobblesTodaySub != null) ScrobblesTodaySubtext.Text = _cachedScrobblesTodaySub;
            if (_cachedMinutesToday != null) MinutesTodayText.Text = _cachedMinutesToday;
            if (_cachedMinutesTodaySub != null) MinutesTodaySubtext.Text = _cachedMinutesTodaySub;
            if (_cachedVibeCardTitle != null) VibeCardTitleText.Text = _cachedVibeCardTitle;
            VibeCardIcon.Symbol = _cachedVibeIsArtistMode ? FluentIcons.Common.Symbol.Person : FluentIcons.Common.Symbol.Sparkle;
            if (_cachedVibeToday != null)
            {
                TodayVibeText.Text = _cachedVibeToday;
                ToolTipService.SetToolTip(TodayVibeText, _cachedVibeToday == "00" ? null : _cachedVibeToday);
            }
            if (_cachedVibeTodaySub != null) TodayVibeSubtext.Text = _cachedVibeTodaySub;
            if (_cachedTotalScrobbles != null) ScrobblesTotalText.Text = _cachedTotalScrobbles;
            if (_cachedTotalScrobblesSub != null) ScrobblesTotalSubtext.Text = _cachedTotalScrobblesSub;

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

        private void CacheCurrentState()
        {
            _cachedTitle = DashboardTitleText.Text;
            _cachedSubtitle = DashboardSubtitleText.Text;
            _cachedScrobblesToday = ScrobblesTodayText.Text;
            _cachedScrobblesTodaySub = ScrobblesTodaySubtext.Text;
            _cachedMinutesToday = MinutesTodayText.Text;
            _cachedMinutesTodaySub = MinutesTodaySubtext.Text;
            _cachedVibeCardTitle = VibeCardTitleText.Text;
            _cachedVibeIsArtistMode = VibeCardIcon.Symbol == FluentIcons.Common.Symbol.Person;
            _cachedVibeToday = TodayVibeText.Text;
            _cachedVibeTodaySub = TodayVibeSubtext.Text;
            _cachedTotalScrobbles = ScrobblesTotalText.Text;
            _cachedTotalScrobblesSub = ScrobblesTotalSubtext.Text;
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
            if (IsDashboardStale())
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

            SetOfflineStatus(OfflineCacheWorker.Instance.OfflineMode, await OfflineCacheService.Instance.GetPendingCountAsync());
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
            _refreshCts?.Cancel();
            _refreshCts?.Dispose();
            _refreshCts = null;
            _isRefreshing = false;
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
            if (_isRefreshing) return;
            _isRefreshing = true;
            RefreshButton.IsEnabled = false;
            RefreshIcon.Visibility = Visibility.Collapsed;
            RefreshRing.Visibility = Visibility.Visible;
            RefreshRing.IsActive = true;

            _refreshCts?.Cancel();
            _refreshCts?.Dispose();
            _refreshCts = new CancellationTokenSource();
            var ct = _refreshCts.Token;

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
            finally
            {
                RefreshRing.IsActive = false;
                RefreshRing.Visibility = Visibility.Collapsed;
                RefreshIcon.Visibility = Visibility.Visible;
            }

            try
            {
                await Task.Delay(5000, ct);
            }
            catch (OperationCanceledException)
            {
            }
            finally
            {
                RefreshButton.IsEnabled = true;
                _isRefreshing = false;
            }
        }

        private async void OnOfflineModeChanged(object? sender, bool isOffline)
        {
            int count = await OfflineCacheService.Instance.GetPendingCountAsync();
            this.DispatcherQueue?.TryEnqueue(() =>
            {
                SetOfflineStatus(isOffline, count);
            });
        }

        private void OnCacheCountChanged(object? sender, int count)
        {
            this.DispatcherQueue?.TryEnqueue(() =>
            {
                SetOfflineStatus(OfflineCacheWorker.Instance.OfflineMode, count);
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

            try
            {
                while (true)
                {
                    _pendingReload = false;
                    bool currentForceRefresh = forceRefresh || _pendingForceRefresh;
                    _pendingForceRefresh = false;
                    forceRefresh = false;

                    string displayName = LocalizationService.GetString("Common_User");
                    int scrobblesTodayCount = 0;
                    bool fetchSucceeded = false;

                    try
                    {
                        bool isLbLoggedIn = _listenBrainzProvider.IsLoggedIn();
                        bool isLastFmLoggedIn = _lastFmService.IsLoggedIn();
                        bool isLibreFmLoggedIn = _libreFmService.IsLoggedIn();
                        var (lbUsername, _) = _listenBrainzProvider.GetUserSession();
                        var (lfmUsername, _) = _lastFmService.GetUserSession();
                        var (libreUsername, _) = _libreFmService.GetUserSession();

                        string? customDisplayName = SettingsService.GetDisplayName();
                        if (!string.IsNullOrEmpty(customDisplayName))
                        {
                            displayName = customDisplayName;
                        }
                        else if (!string.IsNullOrEmpty(lbUsername))
                        {
                            displayName = lbUsername;
                        }
                        else if (!string.IsNullOrEmpty(lfmUsername))
                        {
                            displayName = lfmUsername;
                        }
                        else if (!string.IsNullOrEmpty(libreUsername))
                        {
                            displayName = libreUsername;
                        }

                        DateTime todayMidnight = DateTime.Today;
                        long todayUts = new DateTimeOffset(todayMidnight).ToUnixTimeSeconds();

                        List<ScrobbleTrack> recentHistory = new();
                        List<ScrobbleTrack> tracksToday = new();
                        int totalScrobbles = 0;
                        bool usingListenBrainz = false;
                        bool usingLibreFm = false;

                        if (isLbLoggedIn && !string.IsNullOrEmpty(lbUsername))
                        {
                            var countTask = _listenBrainzProvider.GetListenCountAsync(lbUsername, forceRefresh: currentForceRefresh);
                            var todayTask = _listenBrainzProvider.GetRecentListensAsync(lbUsername, count: 200, minTimestamp: todayUts, forceRefresh: currentForceRefresh);
                            var recentTask = _listenBrainzProvider.GetRecentListensAsync(lbUsername, count: 5, forceRefresh: currentForceRefresh);

                            await Task.WhenAll(countTask, todayTask, recentTask);

                            var lbCount = await countTask;
                            var lbToday = await todayTask;
                            var lbRecent = await recentTask;

                            if (lbCount.HasValue || lbRecent.Count > 0 || lbToday.Count > 0)
                            {
                                usingListenBrainz = true;
                                totalScrobbles = lbCount ?? lbRecent.Count;
                                tracksToday = lbToday;
                                recentHistory = lbRecent;
                            }
                        }

                        if (!usingListenBrainz && isLibreFmLoggedIn && !string.IsNullOrEmpty(libreUsername))
                        {
                            var countTask = _libreFmService.GetScrobbleCountAsync(libreUsername, forceRefresh: currentForceRefresh);
                            var todayTask = _libreFmService.GetRecentTracksAsync(libreUsername, count: 200, fromTimestamp: todayUts, forceRefresh: currentForceRefresh);
                            var recentTask = _libreFmService.GetRecentTracksAsync(libreUsername, count: 5, forceRefresh: currentForceRefresh);

                            await Task.WhenAll(countTask, todayTask, recentTask);

                            var libreCount = await countTask;
                            var libreToday = await todayTask;
                            var libreRecent = await recentTask;

                            if (libreCount.HasValue || libreRecent.Count > 0 || libreToday.Count > 0)
                            {
                                usingLibreFm = true;
                                totalScrobbles = libreCount ?? libreRecent.Count;
                                tracksToday = libreToday;
                                recentHistory = libreRecent;
                            }
                        }

                        bool remoteExpected = (isLbLoggedIn && !string.IsNullOrEmpty(lbUsername))
                            || (isLibreFmLoggedIn && !string.IsNullOrEmpty(libreUsername));
                        bool remoteSucceeded = usingListenBrainz || usingLibreFm;
                        fetchSucceeded = !remoteExpected || remoteSucceeded;

                        if (remoteExpected && !remoteSucceeded)
                        {
                            ScheduleStartupRetry();
                            if (_dashboardLoaded)
                            {
                                int pending = await OfflineCacheService.Instance.GetPendingCountAsync();
                                SetOfflineStatus(OfflineCacheWorker.Instance.OfflineMode, pending);
                                if (!_pendingReload) return;
                                continue;
                            }
                        }
                        else
                        {
                            _startupRetryAttempts = 0;
                            _startupRetryTimer?.Stop();
                            _startupRetryTimer = null;
                        }

                        if (!remoteSucceeded)
                        {
                            var localTotalTask = LocalHistoryService.Instance.GetTotalCountAsync();
                            var localTodayTask = LocalHistoryService.Instance.GetRecentScrobblesAsync(200, todayUts);
                            var localRecentTask = LocalHistoryService.Instance.GetRecentScrobblesAsync(5);

                            await Task.WhenAll(localTotalTask, localTodayTask, localRecentTask);

                            totalScrobbles = await localTotalTask;
                            tracksToday = await localTodayTask;
                            recentHistory = await localRecentTask;
                        }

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

                        ScrobblesTotalText.Text = totalScrobbles > 0 ? $"{totalScrobbles:N0}" : "00";
                        ScrobblesTotalSubtext.Text = LocalizationService.GetString(usingListenBrainz ? "Home_LifetimeListens" : "Home_LocalScrobbles");

                        scrobblesTodayCount = tracksToday.Count;
                        ScrobblesTodayText.Text = scrobblesTodayCount > 0 ? $"{scrobblesTodayCount:N0}" : "00";
                        ScrobblesTodaySubtext.Text = scrobblesTodayCount == 1
                            ? LocalizationService.GetString("Home_TrackScrobbledSingular")
                            : LocalizationService.Format("Home_TracksScrobbledPlural", $"{scrobblesTodayCount:N0}");

                        int minutesToday = (int)Math.Round(scrobblesTodayCount * 3.5);
                        if (minutesToday >= 60)
                        {
                            int hrs = minutesToday / 60;
                            int mins = minutesToday % 60;
                            MinutesTodayText.Text = mins > 0
                                ? LocalizationService.Format("Home_HoursMinutes", hrs, mins)
                                : LocalizationService.Format("Home_HoursOnly", hrs);
                        }
                        else if (minutesToday > 0)
                        {
                            MinutesTodayText.Text = LocalizationService.Format("Home_MinutesOnly", minutesToday);
                        }
                        else
                        {
                            MinutesTodayText.Text = "00";
                        }
                        MinutesTodaySubtext.Text = LocalizationService.GetString("Home_EstimatedListeningTime");

                        if (scrobblesTodayCount == 0)
                        {
                            VibeCardTitleText.Text = LocalizationService.GetString(usingListenBrainz ? "Home_VibeTitleText" : "Home_TopArtistTitle");
                            VibeCardIcon.Symbol = usingListenBrainz ? FluentIcons.Common.Symbol.Sparkle : FluentIcons.Common.Symbol.Person;
                            TodayVibeText.Text = "00";
                            ToolTipService.SetToolTip(TodayVibeText, null);
                            TodayVibeSubtext.Text = LocalizationService.GetString("Home_NoScrobblesToday");
                        }
                        else
                        {
                            string? topGenre = null;
                            if (usingListenBrainz)
                            {
                                var mbids = tracksToday
                                    .Where(t => !string.IsNullOrWhiteSpace(t.RecordingMbid))
                                    .Select(t => t.RecordingMbid!)
                                    .ToList();
                                if (mbids.Count > 0)
                                {
                                    topGenre = await _listenBrainzProvider.GetTopGenreForRecordingsAsync(mbids);
                                }
                            }

                            if (!string.IsNullOrEmpty(topGenre))
                            {
                                VibeCardTitleText.Text = LocalizationService.GetString("Home_VibeTitleText");
                                VibeCardIcon.Symbol = FluentIcons.Common.Symbol.Sparkle;
                                TodayVibeText.Text = topGenre;
                                ToolTipService.SetToolTip(TodayVibeText, topGenre);
                                TodayVibeSubtext.Text = LocalizationService.GetString("Home_TopGenreToday");
                            }
                            else
                            {
                                VibeCardTitleText.Text = LocalizationService.GetString("Home_TopArtistTitle");
                                VibeCardIcon.Symbol = FluentIcons.Common.Symbol.Person;
                                var topArtist = tracksToday
                                    .Where(t => !string.IsNullOrWhiteSpace(t.Artist))
                                    .GroupBy(t => t.Artist, StringComparer.OrdinalIgnoreCase)
                                    .OrderByDescending(g => g.Count())
                                    .FirstOrDefault();

                                if (topArtist != null)
                                {
                                    string artistName = topArtist.First().Artist;
                                    TodayVibeText.Text = artistName;
                                    ToolTipService.SetToolTip(TodayVibeText, artistName);
                                    TodayVibeSubtext.Text = LocalizationService.GetString("Home_MostPlayedToday");
                                }
                                else
                                {
                                    TodayVibeText.Text = "00";
                                    ToolTipService.SetToolTip(TodayVibeText, null);
                                    TodayVibeSubtext.Text = LocalizationService.GetString("Home_BasedOnTodayTracks");
                                }
                            }
                        }

                        int pendingCount = await OfflineCacheService.Instance.GetPendingCountAsync();
                        SetOfflineStatus(OfflineCacheWorker.Instance.OfflineMode, pendingCount);
                    }
                    catch (Exception ex)
                    {
                        LogService.LogError("[Dashboard Error] Failed to load dashboard data", ex);
                        int pendingCount = await OfflineCacheService.Instance.GetPendingCountAsync();
                        SetOfflineStatus(isOffline: true, pendingCount);
                        if (!_pendingReload) return;
                        continue;
                    }

                    DashboardTitleText.Text = BuildDashboardGreeting(displayName);
                    DashboardSubtitleText.Text = scrobblesTodayCount switch
                    {
                        0 => LocalizationService.GetString("Home_SubtitleZero"),
                        1 => LocalizationService.GetString("Home_SubtitleOne"),
                        _ => LocalizationService.Format("Home_SubtitleMany", $"{scrobblesTodayCount:N0}")
                    };
                    if (fetchSucceeded)
                    {
                        _dashboardLoaded = true;
                        _lastDashboardFetchUtc = DateTime.UtcNow;
                        _lastDashboardFetchDate = DateTime.Today;
                        CacheCurrentState();
                    }

                    if (!_pendingReload) break;
                }
            }
            finally
            {
                _isLoadingDashboard = false;
            }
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

        private void QuickAction_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button button && button.Tag is string tag)
            {
                Type? pageType = tag switch
                {
                    "HomePage" => typeof(HomePage),
                    "ScrobblesPage" => typeof(ScrobblesPage),
                    "SettingsPage" => typeof(SettingsPage),
                    "AccountPage" => typeof(AccountPage),
                    "AboutPage" => typeof(AboutPage),
                    _ => null
                };

                if (pageType != null && Frame != null)
                {
                    Frame.Navigate(pageType);
                }
            }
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

        public void SetOfflineStatus(bool isOffline, int pendingCount = 0, bool isAuthError = false, string? customMessage = null)
        {
            if (!isOffline && !isAuthError && pendingCount == 0)
            {
                OfflineStatusInfoBar.IsOpen = false;
                OfflineStatusInfoBar.Visibility = Visibility.Collapsed;
                _cachedOfflineBannerOpen = false;
                return;
            }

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
                OfflineStatusInfoBar.Title = LocalizationService.GetString("Home_UnsavedTitle");
                string countText = pendingCount == 1
                    ? LocalizationService.GetString("Common_OneScrobble")
                    : LocalizationService.Format("Common_ManyScrobbles", pendingCount);
                OfflineStatusInfoBar.Message = customMessage ?? LocalizationService.Format("Home_UnsavedMessage", countText);
                ForceSyncButton.Content = LocalizationService.GetString("Common_SyncNow");
                ForceSyncButton.Tag = "Sync";
            }
            else
            {
                OfflineStatusInfoBar.Severity = InfoBarSeverity.Warning;
                OfflineStatusInfoBar.Title = LocalizationService.GetString("Home_OfflineTitle");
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
