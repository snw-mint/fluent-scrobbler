using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using FluentScrobbler.Models;
using FluentScrobbler.Services;
using FluentScrobbler.Services.Media;

namespace FluentScrobbler.Views
{
    public sealed partial class ScrobblesPage : Page
    {
        private readonly LastFmService _lastFmService = new();
        private readonly ListenBrainzProvider _listenBrainzProvider = new();
        private readonly LibreFmService _libreFmService = new();
        private readonly MediaArtResolver _mediaArtResolver = new();
        private readonly WindowsMediaService _windowsMediaService = new();

        public ObservableCollection<ScrobbleItem> Scrobbles { get; } = new();

        private string _lastNowPlayingTrack = string.Empty;
        private string _lastNowPlayingArtist = string.Empty;
        private string _lastNowPlayingAlbum = string.Empty;
        private CancellationTokenSource? _cts;
        private bool _isRefreshing;

        private static readonly SemaphoreSlim _artLoadSemaphore = new(3, 3);
        private static readonly List<ScrobbleItem> _cachedScrobbles = new();
        private static string? _cachedSubtitle;
        private static DateTime _lastScrobblesFetchUtc = DateTime.MinValue;
        private static bool _cacheInvalidated;
        private static readonly TimeSpan ScrobblesStaleDuration = TimeSpan.FromMinutes(1);
        public static IReadOnlyList<ScrobbleItem> CachedScrobbles => _cachedScrobbles;
        public static bool IsCacheValid => !_cacheInvalidated && _cachedScrobbles.Count > 0;
        public static event EventHandler? RecentScrobblesUpdated;

        public static void InvalidateCache()
        {
            _cacheInvalidated = true;
            _lastScrobblesFetchUtc = DateTime.MinValue;
        }

        private static bool IsScrobblesStale()
        {
            return _cacheInvalidated
                || _cachedScrobbles.Count == 0
                || (DateTime.UtcNow - _lastScrobblesFetchUtc) >= ScrobblesStaleDuration;
        }

        public Task RefreshIfStaleAsync(bool force = false)
        {
            if (_cts == null || _cts.IsCancellationRequested) return Task.CompletedTask;
            if (force || IsScrobblesStale())
            {
                return LoadDataAsync(_cts.Token, showLoading: Scrobbles.Count == 0, forceRefresh: true);
            }
            return Task.CompletedTask;
        }

        public ScrobblesPage()
        {
            this.InitializeComponent();
            NowPlayingEditMenuItem.Icon = new FluentIcons.WinUI.SymbolIcon { Symbol = FluentIcons.Common.Symbol.Edit, FontSize = 16 };
            NowPlayingIgnoreMenuItem.Icon = new FluentIcons.WinUI.SymbolIcon { Symbol = FluentIcons.Common.Symbol.SubtractCircle, FontSize = 16 };
            NowPlayingBlockTrackMenuItem.Icon = new FluentIcons.WinUI.SymbolIcon { Symbol = FluentIcons.Common.Symbol.MusicNote1, FontSize = 16 };
            NowPlayingBlockArtistMenuItem.Icon = new FluentIcons.WinUI.SymbolIcon { Symbol = FluentIcons.Common.Symbol.Person, FontSize = 16 };
            this.Loaded += ScrobblesPage_Loaded;
            this.Unloaded += ScrobblesPage_Unloaded;
        }

        private async void ScrobblesPage_Loaded(object sender, RoutedEventArgs e)
        {
            _cts = new CancellationTokenSource();

            LocalHistoryService.TrackLoveChanged += OnTrackLoveChanged;
            BlockedRulesService.Instance.BlockedRulesChanged += OnBlockedRulesChanged;
            ScrobblerBackgroundService.Instance.TrackScrobbled += OnTrackScrobbledInBackground;
            OfflineCacheWorker.Instance.CacheSynced += OnTrackScrobbledInBackground;
            ScrobblerBackgroundService.Instance.NowPlayingChanged += OnNowPlayingChanged;
            ScrobblerBackgroundService.Instance.CurrentTrackIgnoredChanged += OnCurrentTrackIgnoredChanged;
            ScrobblerBackgroundService.Instance.StatusChanged += OnScrobbleStatusChanged;

            if (!string.IsNullOrEmpty(_cachedSubtitle))
            {
                ScrobblesSubtitleText.Text = _cachedSubtitle;
                ScrobblesSubtitleText.Visibility = Visibility.Visible;
            }

            if (Scrobbles.Count == 0 && _cachedScrobbles.Count > 0)
            {
                foreach (var item in _cachedScrobbles)
                {
                    Scrobbles.Add(item);
                }
                RenderScrobblesList();
            }

            bool shouldForceRefresh = Scrobbles.Count == 0 || IsScrobblesStale();
            await LoadDataAsync(_cts.Token, showLoading: Scrobbles.Count == 0, forceRefresh: shouldForceRefresh);

            var currentTrack = ScrobblerBackgroundService.Instance.CurrentTrack;
            if (currentTrack != null && _cts != null && !_cts.IsCancellationRequested)
            {
                _lastNowPlayingTrack = currentTrack.Track;
                _lastNowPlayingArtist = currentTrack.Artist;
                await ApplyNowPlayingAsync(currentTrack.Artist, currentTrack.Album, currentTrack.Track, null, _cts.Token);
            }
            else
            {
                SetNowPlayingIdle();
            }
        }

        private void SetNowPlayingIdle()
        {
            _lastNowPlayingTrack = string.Empty;
            _lastNowPlayingArtist = string.Empty;

            NowPlayingPanel.Visibility = Visibility.Collapsed;
            NowPlayingAlbumArtImage.Source = null;
            NowPlayingAlbumArtImage.Visibility = Visibility.Collapsed;
            NowPlayingFallbackIcon.Visibility = Visibility.Collapsed;
            NowPlayingLikeButton.Visibility = Visibility.Collapsed;
        }

        private void ScrobblesPage_Unloaded(object sender, RoutedEventArgs e)
        {
            LocalHistoryService.TrackLoveChanged -= OnTrackLoveChanged;
            BlockedRulesService.Instance.BlockedRulesChanged -= OnBlockedRulesChanged;
            ScrobblerBackgroundService.Instance.TrackScrobbled -= OnTrackScrobbledInBackground;
            OfflineCacheWorker.Instance.CacheSynced -= OnTrackScrobbledInBackground;
            ScrobblerBackgroundService.Instance.NowPlayingChanged -= OnNowPlayingChanged;
            ScrobblerBackgroundService.Instance.CurrentTrackIgnoredChanged -= OnCurrentTrackIgnoredChanged;
            ScrobblerBackgroundService.Instance.StatusChanged -= OnScrobbleStatusChanged;
            _cts?.Cancel();
            _cts?.Dispose();
            _cts = null;
            _isRefreshing = false;
        }

        private void OnTrackLoveChanged(object? sender, (string Track, string Artist, bool IsLoved) e)
        {
            DispatcherQueue?.TryEnqueue(() =>
            {
                if (string.Equals(_lastNowPlayingTrack, e.Track, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(_lastNowPlayingArtist, e.Artist, StringComparison.OrdinalIgnoreCase))
                {
                    HeartUiHelper.SetHeartVisual(NowPlayingLikeIcon, e.IsLoved);
                }

                bool changed = false;
                foreach (var scrobble in Scrobbles)
                {
                    if (string.Equals(scrobble.TrackName, e.Track, StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(scrobble.ArtistName, e.Artist, StringComparison.OrdinalIgnoreCase))
                    {
                        scrobble.IsFavorite = e.IsLoved;
                        changed = true;
                    }
                }

                foreach (var scrobble in _cachedScrobbles)
                {
                    if (string.Equals(scrobble.TrackName, e.Track, StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(scrobble.ArtistName, e.Artist, StringComparison.OrdinalIgnoreCase))
                    {
                        scrobble.IsFavorite = e.IsLoved;
                        changed = true;
                    }
                }

                if (changed)
                {
                    RenderScrobblesList();
                }
            });
        }

        private void OnBlockedRulesChanged(object? sender, EventArgs e)
        {
            DispatcherQueue?.TryEnqueue(() =>
            {
                UpdateNowPlayingBlockVisual();
                UpdateNowPlayingIgnoreVisual();
                RenderScrobblesList();
            });
        }

        private async void RefreshButton_Click(object sender, RoutedEventArgs e)
        {
            if (_isRefreshing || _cts == null || _cts.IsCancellationRequested) return;
            _isRefreshing = true;
            RefreshButton.IsEnabled = false;
            RefreshIcon.Visibility = Visibility.Collapsed;
            RefreshRing.Visibility = Visibility.Visible;
            RefreshRing.IsActive = true;

            try
            {
                var cur = ScrobblerBackgroundService.Instance.CurrentTrack;
                if (cur != null && !_cts.IsCancellationRequested)
                {
                    _lastNowPlayingTrack = cur.Track;
                    _lastNowPlayingArtist = cur.Artist;
                    await ApplyNowPlayingAsync(cur.Artist, cur.Album, cur.Track, null, _cts.Token);
                }
                else
                {
                    SetNowPlayingIdle();
                }

                if (!_cts.IsCancellationRequested)
                {
                    await LoadDataAsync(_cts.Token, showLoading: false, forceRefresh: true);
                }
            }
            catch (Exception ex)
            {
                LogService.LogError("[ScrobblesPage] Refresh failed", ex);
            }
            finally
            {
                RefreshRing.IsActive = false;
                RefreshRing.Visibility = Visibility.Collapsed;
                RefreshIcon.Visibility = Visibility.Visible;
            }

            try
            {
                if (_cts != null)
                {
                    await Task.Delay(5000, _cts.Token);
                }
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

        private void OnTrackScrobbledInBackground(object? sender, EventArgs e)
        {
            this.DispatcherQueue?.TryEnqueue(async () =>
            {
                UpdateNowPlayingIgnoreVisual();

                if (_cts != null && !_cts.IsCancellationRequested)
                {
                    await LoadDataAsync(_cts.Token, showLoading: false, forceRefresh: true);
                }
            });
        }

        private void OnCurrentTrackIgnoredChanged(object? sender, bool isIgnored)
        {
            this.DispatcherQueue?.TryEnqueue(() =>
            {
                UpdateNowPlayingIgnoreVisual();
            });
        }

        private void OnScrobbleStatusChanged(object? sender, ScrobbleStatusInfo e)
        {
            this.DispatcherQueue?.TryEnqueue(() =>
            {
                UpdateNowPlayingIgnoreVisual();
            });
        }

        private void OnNowPlayingChanged(object? sender, NowPlayingInfo? info)
        {
            this.DispatcherQueue?.TryEnqueue(async () =>
            {
                if (_cts == null || _cts.IsCancellationRequested) return;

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
                await ApplyNowPlayingAsync(info.Artist, info.Album, info.Track, null, _cts.Token);
            });
        }

        private async Task LoadDataAsync(CancellationToken ct, bool showLoading = false, bool forceRefresh = false)
        {
            if (showLoading)
            {
                EmptyScrobblesContainer.Visibility = Visibility.Collapsed;
                ScrobblesItemsContainer.Visibility = Visibility.Collapsed;
                LoadingContainer.Visibility = Visibility.Visible;
                LoadingRing.IsActive = true;
            }

            List<ScrobbleTrack> recentTracks = new();
            bool useListenBrainz = _listenBrainzProvider.IsLoggedIn();
            bool useLibreFm = !useListenBrainz && _libreFmService.IsLoggedIn();

            Task<int?>? globalCountTask = null;
            var localCountTask = LocalHistoryService.Instance.GetTotalCountAsync();

            if (useListenBrainz)
            {
                var (lbUsername, _) = _listenBrainzProvider.GetUserSession();
                if (!string.IsNullOrEmpty(lbUsername))
                {
                    globalCountTask = _listenBrainzProvider.GetListenCountAsync(lbUsername, forceRefresh: forceRefresh);
                    recentTracks = await _listenBrainzProvider.GetRecentListensAsync(lbUsername, count: 25, forceRefresh: forceRefresh);
                }
            }
            else if (useLibreFm)
            {
                var (libreUsername, _) = _libreFmService.GetUserSession();
                if (!string.IsNullOrEmpty(libreUsername))
                {
                    globalCountTask = _libreFmService.GetScrobbleCountAsync(libreUsername, forceRefresh: forceRefresh);
                    recentTracks = await _libreFmService.GetRecentTracksAsync(libreUsername, count: 25, forceRefresh: forceRefresh);
                }
            }

            if (recentTracks.Count == 0)
            {
                recentTracks = await LocalHistoryService.Instance.GetRecentScrobblesAsync(25);
            }

            int? globalCount = globalCountTask != null ? await globalCountTask : null;
            int localCount = await localCountTask;

            if (!ct.IsCancellationRequested)
            {
                string subtitle = FormatTotalScrobblesSubtitle(globalCount, localCount);
                _cachedSubtitle = subtitle;
                ScrobblesSubtitleText.Text = subtitle;
                ScrobblesSubtitleText.Visibility = Visibility.Visible;
            }

            if (showLoading)
            {
                LoadingContainer.Visibility = Visibility.Collapsed;
                LoadingRing.IsActive = false;
            }

            if (ct.IsCancellationRequested) return;

            var historyTracks = recentTracks.Where(t => !t.IsNowPlaying).Take(25).ToList();
            var historyItems = historyTracks.Select(t =>
            {
                var (editedTrack, editedArtist, editedAlbum, _) = TrackEditRulesService.Instance.Apply(t.Name, t.Artist, t.Album, string.Empty);
                var cached = _cachedScrobbles.FirstOrDefault(c => c.TrackName == editedTrack && c.ArtistName == editedArtist && !string.IsNullOrEmpty(c.CoverUrl));
                return new ScrobbleItem
                {
                    TrackName = editedTrack,
                    ArtistName = editedArtist,
                    AlbumName = editedAlbum,
                    CoverUrl = cached?.CoverUrl ?? string.Empty,
                    Timestamp = t.PlayedAt?.LocalDateTime ?? DateTime.Now,
                    IsNowPlaying = false,
                    IsFavorite = t.IsLoved,
                    RecordingMsid = t.RecordingMsid,
                    RecordingMbid = t.RecordingMbid
                };
            }).ToList();

            if (ct.IsCancellationRequested) return;

            Scrobbles.Clear();
            foreach (var item in historyItems)
            {
                Scrobbles.Add(item);
            }

            _cachedScrobbles.Clear();
            _cachedScrobbles.AddRange(Scrobbles);
            _cacheInvalidated = false;
            _lastScrobblesFetchUtc = DateTime.UtcNow;
            RecentScrobblesUpdated?.Invoke(null, EventArgs.Empty);

            RenderScrobblesList();
            if (historyItems.Count > 0)
            {
                var trackInfos = historyItems.Select((item, idx) =>
                    (item.ArtistName, (string?)item.AlbumName, item.TrackName, (string?)historyTracks[idx].AlbumArtUrl)).ToList();
                _ = LoadArtProgressivelyAsync(historyItems, trackInfos, ct);
            }
        }

        private static string FormatTotalScrobblesSubtitle(int? globalCount, int localCount)
        {
            if (globalCount.HasValue && globalCount.Value > 0)
            {
                return globalCount.Value == 1
                    ? LocalizationService.GetString("Scrobbles_SubtitleGlobalSingular")
                    : LocalizationService.Format("Scrobbles_SubtitleGlobal", $"{globalCount.Value:N0}");
            }

            if (localCount > 0)
            {
                return localCount == 1
                    ? LocalizationService.GetString("Scrobbles_SubtitleLocalSingular")
                    : LocalizationService.Format("Scrobbles_SubtitleLocal", $"{localCount:N0}");
            }

            return LocalizationService.GetString("Scrobbles_SubtitleEmpty");
        }

        private void RenderScrobblesList()
        {
            if (ScrobblesItemsContainer == null || EmptyScrobblesContainer == null) return;
            ScrobblesItemsContainer.Children.Clear();

            if (Scrobbles.Count == 0)
            {
                EmptyScrobblesContainer.Visibility = Visibility.Visible;
                ScrobblesItemsContainer.Visibility = Visibility.Collapsed;
                return;
            }

            EmptyScrobblesContainer.Visibility = Visibility.Collapsed;
            ScrobblesItemsContainer.Visibility = Visibility.Visible;
            foreach (var item in Scrobbles)
            {
                var cardBorder = CreateScrobbleCardUI(item);
                ScrobblesItemsContainer.Children.Add(cardBorder);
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
                Stretch = Stretch.UniformToFill,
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

            var heartIcon = new FluentIcons.WinUI.SymbolIcon
            {
                Symbol = FluentIcons.Common.Symbol.Heart,
                IconVariant = FluentIcons.Common.IconVariant.Regular,
                FontSize = 18
            };
            HeartUiHelper.SetHeartVisual(heartIcon, item.IsFavorite);

            var likeButton = new Button
            {
                Style = Application.Current.Resources.TryGetValue("SubtleButtonStyle", out var subtleStyle) ? (Style)subtleStyle : null,
                Padding = new Thickness(6),
                VerticalAlignment = VerticalAlignment.Center,
                Content = heartIcon,
                Visibility = (_listenBrainzProvider.IsLoggedIn() || _libreFmService.IsLoggedIn()) ? Visibility.Visible : Visibility.Collapsed
            };
            ToolTipService.SetToolTip(likeButton, LocalizationService.GetString("Scrobbles_LoveTrack"));

            bool isLiking = false;
            likeButton.Click += async (s, ev) =>
            {
                if (isLiking) return;
                isLiking = true;
                likeButton.IsEnabled = false;

                try
                {
                    bool willBeLoved = heartIcon.IconVariant != FluentIcons.Common.IconVariant.Filled;
                    HeartUiHelper.SetHeartVisual(heartIcon, willBeLoved);
                    HeartUiHelper.AnimateHeartPop(heartIcon);
                    item.IsFavorite = willBeLoved;
                    await LocalHistoryService.Instance.SetTrackLovedAsync(item.TrackName, item.ArtistName, willBeLoved);
                    if (_listenBrainzProvider.IsLoggedIn())
                    {
                        await _listenBrainzProvider.SubmitFeedbackAsync(item.TrackName, item.ArtistName, willBeLoved, item.RecordingMsid, item.RecordingMbid);
                    }
                    if (_libreFmService.IsLoggedIn())
                    {
                        await _libreFmService.SubmitLoveAsync(item.TrackName, item.ArtistName, willBeLoved);
                    }
                    await Task.Delay(200);
                }
                finally
                {
                    likeButton.IsEnabled = true;
                    isLiking = false;
                }
            };
            var moreIcon = new FluentIcons.WinUI.SymbolIcon
            {
                Symbol = FluentIcons.Common.Symbol.MoreHorizontal,
                IconVariant = FluentIcons.Common.IconVariant.Regular,
                FontSize = 18
            };

            var moreButton = new Button
            {
                Style = Application.Current.Resources.TryGetValue("SubtleButtonStyle", out var blockStyle) ? (Style)blockStyle : null,
                Padding = new Thickness(6),
                VerticalAlignment = VerticalAlignment.Center,
                Content = moreIcon
            };

            var moreFlyout = new MenuFlyout();

            var editMenuItem = new MenuFlyoutItem
            {
                Text = LocalizationService.GetString("Scrobbles_EditText"),
                Icon = new FluentIcons.WinUI.SymbolIcon { Symbol = FluentIcons.Common.Symbol.Edit, FontSize = 16 }
            };
            editMenuItem.Click += async (s, ev) =>
            {
                var existingRule = TrackEditRulesService.Instance.FindRule(item.ArtistName, item.TrackName);
                string prefillTrack = existingRule != null && !string.IsNullOrWhiteSpace(existingRule.Track)
                    ? existingRule.Track
                    : item.TrackName;
                string prefillArtist = existingRule != null && !string.IsNullOrWhiteSpace(existingRule.Artist)
                    ? existingRule.Artist
                    : item.ArtistName;
                string prefillAlbum = existingRule != null ? existingRule.Album : item.AlbumName;
                string prefillAlbumArtist = existingRule != null && !string.IsNullOrWhiteSpace(existingRule.AlbumArtist)
                    ? existingRule.AlbumArtist
                    : prefillArtist;

                await ShowEditScrobbleDialogAsync(
                    originalTrack: item.TrackName,
                    originalArtist: item.ArtistName,
                    track: prefillTrack,
                    artist: prefillArtist,
                    album: prefillAlbum,
                    albumArtist: prefillAlbumArtist,
                    isNowPlaying: false);
            };

            var trackMenuItem = new MenuFlyoutItem
            {
                Icon = new FluentIcons.WinUI.SymbolIcon { Symbol = FluentIcons.Common.Symbol.MusicNote1, FontSize = 16 }
            };

            var artistMenuItem = new MenuFlyoutItem
            {
                Icon = new FluentIcons.WinUI.SymbolIcon { Symbol = FluentIcons.Common.Symbol.Person, FontSize = 16 }
            };

            void UpdateBlockItemVisual()
            {
                bool isTrkBlocked = BlockedRulesService.Instance.IsTrackBlocked(item.TrackName);
                bool isArtBlocked = BlockedRulesService.Instance.IsArtistBlocked(item.ArtistName);

                trackMenuItem.Text = LocalizationService.GetString(isTrkBlocked ? "Scrobbles_UnblockTrack" : "Scrobbles_BlockTrackText");
                artistMenuItem.Text = LocalizationService.GetString(isArtBlocked ? "Scrobbles_UnblockArtist" : "Scrobbles_BlockArtistText");

                if (isTrkBlocked || isArtBlocked)
                {
                    moreIcon.Foreground = IgnoreUiHelper.IgnoreRedBrush;
                    ToolTipService.SetToolTip(moreButton, LocalizationService.GetString("Status_Blocked"));
                }
                else
                {
                    moreIcon.ClearValue(FluentIcons.WinUI.SymbolIcon.ForegroundProperty);
                    ToolTipService.SetToolTip(moreButton, LocalizationService.GetString("Scrobbles_MoreTooltip"));
                }
            }

            UpdateBlockItemVisual();

            trackMenuItem.Click += (s, ev) =>
            {
                if (BlockedRulesService.Instance.IsTrackBlocked(item.TrackName))
                {
                    BlockedRulesService.Instance.UnblockTrack(item.TrackName);
                }
                else
                {
                    BlockedRulesService.Instance.BlockTrack(item.TrackName);
                }
                UpdateBlockItemVisual();
                UpdateNowPlayingBlockVisual();
            };

            artistMenuItem.Click += (s, ev) =>
            {
                if (BlockedRulesService.Instance.IsArtistBlocked(item.ArtistName))
                {
                    BlockedRulesService.Instance.UnblockArtist(item.ArtistName);
                }
                else
                {
                    BlockedRulesService.Instance.BlockArtist(item.ArtistName);
                }
                UpdateBlockItemVisual();
                UpdateNowPlayingBlockVisual();
            };

            moreFlyout.Items.Add(editMenuItem);
            moreFlyout.Items.Add(new MenuFlyoutSeparator());
            moreFlyout.Items.Add(trackMenuItem);
            moreFlyout.Items.Add(artistMenuItem);
            moreButton.Flyout = moreFlyout;

            rightStack.Children.Add(likeButton);
            rightStack.Children.Add(moreButton);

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

            outerBorder.Child = grid;
            return outerBorder;
        }

        private async Task LoadArtProgressivelyAsync(
            List<ScrobbleItem> items,
            List<(string Artist, string? Album, string Name, string? AlbumArtUrl)> trackInfos,
            CancellationToken ct)
        {
            var tasks = new List<Task>();
            var dq = this.DispatcherQueue;

            for (int i = 0; i < items.Count; i++)
            {
                var item = items[i];
                var (artist, album, name, artUrl) = trackInfos[i];

                tasks.Add(Task.Run(async () =>
                {
                    await _artLoadSemaphore.WaitAsync(ct).ConfigureAwait(false);
                    try
                    {
                        if (ct.IsCancellationRequested) return;
                        string? resolved = await _mediaArtResolver.ResolveAlbumArtAsync(artist, album ?? string.Empty, name, artUrl);
                        if (!ct.IsCancellationRequested && !string.IsNullOrEmpty(resolved) && dq != null)
                        {
                            dq.TryEnqueue(() =>
                            {
                                if (!ct.IsCancellationRequested)
                                    item.CoverUrl = resolved;
                            });
                        }
                    }
                    catch (OperationCanceledException) { }
                    finally
                    {
                        _artLoadSemaphore.Release();
                    }
                }, ct));
            }

            try
            {
                await Task.WhenAll(tasks);
            }
            catch (OperationCanceledException) { }

            if (!ct.IsCancellationRequested)
            {
                this.DispatcherQueue?.TryEnqueue(() =>
                {
                    _cachedScrobbles.Clear();
                    _cachedScrobbles.AddRange(Scrobbles);
                    RecentScrobblesUpdated?.Invoke(null, EventArgs.Empty);
                });
            }
        }

        private void UpdateHistoryList(List<ScrobbleTrack> historyTracks, CancellationToken ct)
        {
            if (ct.IsCancellationRequested) return;

            var historyItems = historyTracks.Select(t => new ScrobbleItem
            {
                TrackName = t.Name,
                ArtistName = t.Artist,
                AlbumName = t.Album,
                CoverUrl = string.Empty,
                Timestamp = t.PlayedAt?.LocalDateTime ?? DateTime.Now,
                IsNowPlaying = false,
                IsFavorite = t.IsLoved,
                RecordingMsid = t.RecordingMsid,
                RecordingMbid = t.RecordingMbid
            }).ToList();

            Scrobbles.Clear();

            foreach (var item in historyItems)
            {
                Scrobbles.Add(item);
            }

            RenderScrobblesList();
            _ = LoadArtProgressivelyAsync(historyItems, historyTracks.Select(t => (t.Artist, (string?)t.Album, t.Name, (string?)t.AlbumArtUrl)).ToList(), ct);
        }

        private async Task ApplyNowPlayingAsync(string? artist, string? album, string? track, string? lastFmArtUrl, CancellationToken ct)
        {
            if (ct.IsCancellationRequested) return;

            if (string.IsNullOrEmpty(track))
            {
                SetNowPlayingIdle();
                return;
            }

            if (ct.IsCancellationRequested) return;

            NowPlayingPanel.Visibility = Visibility.Visible;
            NowPlayingLikeButton.Visibility = (_listenBrainzProvider.IsLoggedIn() || _libreFmService.IsLoggedIn()) ? Visibility.Visible : Visibility.Collapsed;
            UpdateNowPlayingBlockVisual();
            UpdateNowPlayingIgnoreVisual();

            var activeSources = new List<string>(3);
            if (_listenBrainzProvider.IsLoggedIn()) activeSources.Add("ListenBrainz");
            if (_lastFmService.IsLoggedIn()) activeSources.Add("Last.fm");
            if (_libreFmService.IsLoggedIn()) activeSources.Add("Libre.fm");
            NowPlayingSourceText.Text = activeSources.Count > 0 ? string.Join(" • ", activeSources) : LocalizationService.GetString("Status_Offline");

            bool isLoved = LocalHistoryService.Instance.GetCachedLove(track ?? string.Empty, artist ?? string.Empty);
            HeartUiHelper.SetHeartVisual(NowPlayingLikeIcon, isLoved);

            if (_listenBrainzProvider.IsLoggedIn() && !string.IsNullOrWhiteSpace(track) && !string.IsNullOrWhiteSpace(artist))
            {
                bool? remoteLoved = await _listenBrainzProvider.IsTrackLovedRemoteAsync(track, artist);
                if (!ct.IsCancellationRequested &&
                    remoteLoved.HasValue &&
                    string.Equals(_lastNowPlayingTrack, track, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(_lastNowPlayingArtist, artist, StringComparison.OrdinalIgnoreCase))
                {
                    HeartUiHelper.SetHeartVisual(NowPlayingLikeIcon, remoteLoved.Value);
                }
            }

            NowPlayingTrackText.Text = track;

            string artistAlbumStr = string.IsNullOrWhiteSpace(album)
                ? (artist ?? string.Empty)
                : $"{artist} • {album}";

            NowPlayingArtistAlbumText.Text = artistAlbumStr;

            NowPlayingAlbumArtImage.Visibility = Visibility.Collapsed;
            NowPlayingFallbackIcon.Visibility = Visibility.Visible;
            string? coverUrl = await _mediaArtResolver.ResolveAlbumArtAsync(artist ?? string.Empty, album ?? string.Empty, track, lastFmArtUrl);

            if (ct.IsCancellationRequested) return;

            if (!string.IsNullOrEmpty(coverUrl))
            {
                try
                {
                    var bmp = new BitmapImage { DecodePixelWidth = 160, UriSource = new Uri(coverUrl) };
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
        }

        private void ScrollViewer_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (MainContentPanel == null) return;
            MainContentPanel.HorizontalAlignment = HorizontalAlignment.Center;
            MainContentPanel.Width = Math.Max(0, (e.NewSize.Width - 64) * 0.9);
        }

        private bool _isLikingNowPlaying = false;

        private async void NowPlayingLikeButton_Click(object sender, RoutedEventArgs e)
        {
            if (_isLikingNowPlaying) return;
            
            _isLikingNowPlaying = true;
            NowPlayingLikeButton.IsEnabled = false;

            try
            {
                bool willBeLoved = NowPlayingLikeIcon.IconVariant != FluentIcons.Common.IconVariant.Filled;
                HeartUiHelper.SetHeartVisual(NowPlayingLikeIcon, willBeLoved);
                HeartUiHelper.AnimateHeartPop(NowPlayingLikeIcon);
                if (!string.IsNullOrEmpty(_lastNowPlayingTrack) && !string.IsNullOrEmpty(_lastNowPlayingArtist))
                {
                    await LocalHistoryService.Instance.SetTrackLovedAsync(_lastNowPlayingTrack, _lastNowPlayingArtist, willBeLoved);
                    if (_listenBrainzProvider.IsLoggedIn())
                    {
                        await _listenBrainzProvider.SubmitFeedbackAsync(_lastNowPlayingTrack, _lastNowPlayingArtist, willBeLoved);
                    }
                    if (_libreFmService.IsLoggedIn())
                    {
                        await _libreFmService.SubmitLoveAsync(_lastNowPlayingTrack, _lastNowPlayingArtist, willBeLoved);
                    }
                }
                await Task.Delay(200);
            }
            finally
            {
                NowPlayingLikeButton.IsEnabled = true;
                _isLikingNowPlaying = false;
            }
        }

        private async void NowPlayingEditMenuItem_Click(object sender, RoutedEventArgs e)
        {
            var current = ScrobblerBackgroundService.Instance.CurrentTrack;
            if (current == null) return;
            string albumArtist = !string.IsNullOrWhiteSpace(current.AlbumArtist) ? current.AlbumArtist : current.Artist;
            await ShowEditScrobbleDialogAsync(
                originalTrack: current.Track,
                originalArtist: current.Artist,
                track: current.Track,
                artist: current.Artist,
                album: current.Album,
                albumArtist: albumArtist,
                isNowPlaying: true);
        }

        private void NowPlayingIgnoreMenuItem_Click(object sender, RoutedEventArgs e)
        {
            ScrobblerBackgroundService.Instance.ToggleIgnoreCurrentTrack();
        }

        private void UpdateNowPlayingIgnoreVisual()
        {
            bool isIgnored = ScrobblerBackgroundService.Instance.IsCurrentTrackIgnored;
            bool hasScrobbled = ScrobblerBackgroundService.Instance.HasScrobbledCurrentTrack;
            bool isBlocked = BlockedRulesService.Instance.IsBlocked(_lastNowPlayingTrack, _lastNowPlayingArtist);

            IgnoreUiHelper.SetIgnoreVisual(
                null,
                null,
                NowPlayingStatusBadge,
                NowPlayingStatusText,
                isIgnored,
                hasScrobbled,
                isBlocked);

            if (isBlocked)
            {
                NowPlayingIgnoreMenuItem.IsEnabled = false;
                NowPlayingIgnoreMenuItem.Text = LocalizationService.GetString("Ignore_TooltipBlocked");
            }
            else if (hasScrobbled)
            {
                NowPlayingIgnoreMenuItem.IsEnabled = false;
                NowPlayingIgnoreMenuItem.Text = LocalizationService.GetString("Ignore_TooltipAlreadyScrobbled");
            }
            else if (isIgnored)
            {
                NowPlayingIgnoreMenuItem.IsEnabled = true;
                NowPlayingIgnoreMenuItem.Text = LocalizationService.GetString("Ignore_TooltipUndo");
            }
            else
            {
                NowPlayingIgnoreMenuItem.IsEnabled = true;
                NowPlayingIgnoreMenuItem.Text = LocalizationService.GetString("Ignore_TooltipIgnore");
            }
        }

        private void UpdateNowPlayingBlockVisual()
        {
            bool isTrkBlocked = BlockedRulesService.Instance.IsTrackBlocked(_lastNowPlayingTrack);
            bool isArtBlocked = BlockedRulesService.Instance.IsArtistBlocked(_lastNowPlayingArtist);

            NowPlayingBlockTrackMenuItem.Text = LocalizationService.GetString(isTrkBlocked ? "Scrobbles_UnblockTrack" : "Scrobbles_BlockTrackText");
            NowPlayingBlockArtistMenuItem.Text = LocalizationService.GetString(isArtBlocked ? "Scrobbles_UnblockArtist" : "Scrobbles_BlockArtistText");

            if (isTrkBlocked || isArtBlocked)
            {
                NowPlayingMoreIcon.Foreground = IgnoreUiHelper.IgnoreRedBrush;
                ToolTipService.SetToolTip(NowPlayingMoreButton, LocalizationService.GetString("Status_Blocked"));
            }
            else
            {
                NowPlayingMoreIcon.ClearValue(FluentIcons.WinUI.SymbolIcon.ForegroundProperty);
                ToolTipService.SetToolTip(NowPlayingMoreButton, LocalizationService.GetString("Scrobbles_MoreTooltip"));
            }
        }

        private async Task ShowEditScrobbleDialogAsync(
            string originalTrack,
            string originalArtist,
            string track,
            string artist,
            string album,
            string albumArtist,
            bool isNowPlaying)
        {
            var panel = new StackPanel { Spacing = 12, MinWidth = 360 };

            if (!isNowPlaying)
            {
                panel.Children.Add(new TextBlock
                {
                    Text = LocalizationService.GetString("Scrobbles_EditFutureOnlyHint"),
                    Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
                    Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
                    TextWrapping = TextWrapping.Wrap
                });
            }

            var trackBox = new TextBox
            {
                Header = LocalizationService.GetString("Scrobbles_EditFieldTrack"),
                Text = track
            };
            var artistBox = new TextBox
            {
                Header = LocalizationService.GetString("Scrobbles_EditFieldArtist"),
                Text = artist
            };
            var albumBox = new TextBox
            {
                Header = LocalizationService.GetString("Scrobbles_EditFieldAlbum"),
                Text = album
            };
            var albumArtistBox = new TextBox
            {
                Header = LocalizationService.GetString("Scrobbles_EditFieldAlbumArtist"),
                Text = albumArtist
            };

            panel.Children.Add(trackBox);
            panel.Children.Add(artistBox);
            panel.Children.Add(albumBox);
            panel.Children.Add(albumArtistBox);

            CheckBox? saveFutureCheckBox = null;
            if (isNowPlaying)
            {
                saveFutureCheckBox = new CheckBox
                {
                    Content = LocalizationService.GetString("Scrobbles_EditSaveFutureRule"),
                    IsChecked = true
                };
                panel.Children.Add(saveFutureCheckBox);
            }

            var dialog = new ContentDialog
            {
                Title = LocalizationService.GetString("Scrobbles_EditDialogTitle"),
                Content = panel,
                PrimaryButtonText = LocalizationService.GetString("Common_Save"),
                CloseButtonText = LocalizationService.GetString("Common_Cancel"),
                DefaultButton = ContentDialogButton.Primary,
                XamlRoot = this.XamlRoot
            };

            var result = await dialog.ShowAsync();
            if (result != ContentDialogResult.Primary) return;

            string newTrack = trackBox.Text.Trim();
            string newArtist = artistBox.Text.Trim();
            string newAlbum = albumBox.Text.Trim();
            string newAlbumArtist = albumArtistBox.Text.Trim();

            if (isNowPlaying)
            {
                ScrobblerBackgroundService.Instance.EditCurrentTrack(
                    newTrack,
                    newArtist,
                    newAlbum,
                    newAlbumArtist,
                    saveFutureCheckBox?.IsChecked == true);
            }
            else
            {
                string cleanTrack = string.IsNullOrWhiteSpace(newTrack) ? originalTrack.Trim() : newTrack;
                string cleanArtist = string.IsNullOrWhiteSpace(newArtist) ? originalArtist.Trim() : newArtist;

                TrackEditRulesService.Instance.SaveRule(
                    originalTrack,
                    originalArtist,
                    cleanTrack,
                    cleanArtist,
                    newAlbum,
                    newAlbumArtist);

                await LocalHistoryService.Instance.UpdateTrackMetadataAsync(
                    originalTrack,
                    originalArtist,
                    cleanTrack,
                    cleanArtist,
                    newAlbum);

                ApplyHistoryEditInMemory(originalTrack, originalArtist, cleanTrack, cleanArtist, newAlbum);
            }
        }

        private void ApplyHistoryEditInMemory(string originalTrack, string originalArtist, string newTrack, string newArtist, string newAlbum)
        {
            var updatedItems = new List<ScrobbleItem>();
            bool changed = false;
            foreach (var scrobble in Scrobbles)
            {
                if (string.Equals(scrobble.TrackName, originalTrack, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(scrobble.ArtistName, originalArtist, StringComparison.OrdinalIgnoreCase))
                {
                    scrobble.TrackName = newTrack;
                    scrobble.ArtistName = newArtist;
                    scrobble.AlbumName = newAlbum;
                    scrobble.CoverUrl = string.Empty;
                    updatedItems.Add(scrobble);
                    changed = true;
                }
            }

            foreach (var scrobble in _cachedScrobbles)
            {
                if (string.Equals(scrobble.TrackName, originalTrack, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(scrobble.ArtistName, originalArtist, StringComparison.OrdinalIgnoreCase))
                {
                    scrobble.TrackName = newTrack;
                    scrobble.ArtistName = newArtist;
                    scrobble.AlbumName = newAlbum;
                    scrobble.CoverUrl = string.Empty;
                    changed = true;
                }
            }

            if (changed)
            {
                RenderScrobblesList();
                RecentScrobblesUpdated?.Invoke(null, EventArgs.Empty);

                if (updatedItems.Count > 0 && _cts != null && !_cts.IsCancellationRequested)
                {
                    var trackInfos = updatedItems.Select(item =>
                        (item.ArtistName, (string?)item.AlbumName, item.TrackName, (string?)null)).ToList();
                    _ = LoadArtProgressivelyAsync(updatedItems, trackInfos, _cts.Token);
                }
            }
        }

        private void NowPlayingBlockTrackMenuItem_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrWhiteSpace(_lastNowPlayingTrack)) return;
            if (BlockedRulesService.Instance.IsTrackBlocked(_lastNowPlayingTrack))
            {
                BlockedRulesService.Instance.UnblockTrack(_lastNowPlayingTrack);
            }
            else
            {
                BlockedRulesService.Instance.BlockTrack(_lastNowPlayingTrack);
            }
            UpdateNowPlayingBlockVisual();
        }

        private void NowPlayingBlockArtistMenuItem_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrWhiteSpace(_lastNowPlayingArtist)) return;
            if (BlockedRulesService.Instance.IsArtistBlocked(_lastNowPlayingArtist))
            {
                BlockedRulesService.Instance.UnblockArtist(_lastNowPlayingArtist);
            }
            else
            {
                BlockedRulesService.Instance.BlockArtist(_lastNowPlayingArtist);
            }
            UpdateNowPlayingBlockVisual();
        }
    }
}
