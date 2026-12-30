using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Threading.Tasks;
using Windows.Storage.Pickers;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using FluentScrobbler.Services;

namespace FluentScrobbler.Views
{
    public sealed partial class AccountPage : Page
    {
        private static readonly HttpClient _avatarHttpClient = new() { Timeout = TimeSpan.FromSeconds(10) };
        private static readonly string UserAvatarCachePath = Path.Combine(AppInfoService.AppDataPath, "Data", "user_avatar_grid.png");
        private static readonly string LegacyUserAvatarPngPath = Path.Combine(AppInfoService.AppDataPath, "Data", "user_avatar.png");
        private static readonly string LegacyUserAvatarSvgPath = Path.Combine(AppInfoService.AppDataPath, "Data", "user_avatar.svg");

        private readonly LastFmService _lastFmService = new();
        private readonly ListenBrainzProvider _listenBrainzProvider = new();
        private readonly LibreFmService _libreFmService = new();
        private string? _currentAuthToken;
        private string? _currentLibreFmAuthToken;
        private bool _dataLoaded;
        private bool _isCheckingLibreFmAuth;
        private System.Threading.CancellationTokenSource? _authPollCts;
        private System.Threading.CancellationTokenSource? _libreFmAuthPollCts;

        public AccountPage()
        {
            this.InitializeComponent();
            this.Loaded += AccountPage_Loaded;
            this.Unloaded += AccountPage_Unloaded;
        }

        private async void AccountPage_Loaded(object sender, RoutedEventArgs e)
        {
            if (MainWindow.Current != null)
            {
                MainWindow.Current.Activated += Window_Activated;
            }
            if (!_dataLoaded)
            {
                await LoadAccountStateAsync();
            }

            OfflineCacheWorker.Instance.CacheCountChanged += OnCacheCountChanged;
            UpdateOfflineCacheStatus(await OfflineCacheService.Instance.GetPendingCountAsync());
        }

        private void AccountPage_Unloaded(object sender, RoutedEventArgs e)
        {
            StopAuthPolling();
            StopLibreFmAuthPolling();
            if (MainWindow.Current != null)
            {
                MainWindow.Current.Activated -= Window_Activated;
            }
            OfflineCacheWorker.Instance.CacheCountChanged -= OnCacheCountChanged;
        }

        private void OnCacheCountChanged(object? sender, int count)
        {
            this.DispatcherQueue?.TryEnqueue(() =>
            {
                UpdateOfflineCacheStatus(count);
            });
        }

        private async void Window_Activated(object sender, WindowActivatedEventArgs args)
        {
            if (args.WindowActivationState == WindowActivationState.Deactivated) return;

            if (!string.IsNullOrEmpty(_currentAuthToken) && !_lastFmService.IsLoggedIn())
            {
                await TryCompleteAuthAsync();
            }

            if (!string.IsNullOrEmpty(_currentLibreFmAuthToken) && !_libreFmService.IsLoggedIn())
            {
                await TryCompleteLibreFmAuthAsync();
            }
        }

        private void StopLibreFmAuthPolling()
        {
            _libreFmAuthPollCts?.Cancel();
            _libreFmAuthPollCts?.Dispose();
            _libreFmAuthPollCts = null;
        }

        private void StartLibreFmAuthPolling(string token)
        {
            StopLibreFmAuthPolling();
            _libreFmAuthPollCts = new System.Threading.CancellationTokenSource();
            var ct = _libreFmAuthPollCts.Token;

            _ = Task.Run(async () =>
            {
                while (!ct.IsCancellationRequested)
                {
                    try
                    {
                        await Task.Delay(10000, ct);
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }

                    if (ct.IsCancellationRequested || _isCheckingLibreFmAuth) continue;

                    _isCheckingLibreFmAuth = true;
                    string? sessionKey;
                    try
                    {
                        sessionKey = await _libreFmService.FetchSessionKeyAsync(token);
                    }
                    finally
                    {
                        _isCheckingLibreFmAuth = false;
                    }

                    if (!string.IsNullOrEmpty(sessionKey))
                    {
                        _currentLibreFmAuthToken = null;
                        _dataLoaded = false;
                        var (username, _) = _libreFmService.GetUserSession();
                        NotificationService.ShowAuthSuccessNotification(username ?? LocalizationService.GetString("Common_User"));

                        this.DispatcherQueue?.TryEnqueue(async () =>
                        {
                            await LoadAccountStateAsync();
                        });
                        break;
                    }
                }
            }, ct);
        }

        private async Task TryCompleteLibreFmAuthAsync()
        {
            if (string.IsNullOrEmpty(_currentLibreFmAuthToken) || _isCheckingLibreFmAuth) return;

            _isCheckingLibreFmAuth = true;
            string? sessionKey;
            try
            {
                sessionKey = await _libreFmService.FetchSessionKeyAsync(_currentLibreFmAuthToken);
            }
            finally
            {
                _isCheckingLibreFmAuth = false;
            }

            if (!string.IsNullOrEmpty(sessionKey))
            {
                StopLibreFmAuthPolling();
                _currentLibreFmAuthToken = null;
                _dataLoaded = false;
                var (username, _) = _libreFmService.GetUserSession();
                NotificationService.ShowAuthSuccessNotification(username ?? LocalizationService.GetString("Common_User"));
                await LoadAccountStateAsync();
            }
            else
            {
                AccountSubtitleText.Text = LocalizationService.GetString("Account_WaitingLibreFmAuth");
                ActionButtonText.Text = LocalizationService.GetString("Account_ConnectText");
            }
        }

        private void StopAuthPolling()
        {
            _authPollCts?.Cancel();
            _authPollCts?.Dispose();
            _authPollCts = null;
        }

        private void StartAuthPolling(string token)
        {
            StopAuthPolling();
            _authPollCts = new System.Threading.CancellationTokenSource();
            var ct = _authPollCts.Token;

            _ = Task.Run(async () =>
            {
                while (!ct.IsCancellationRequested)
                {
                    try
                    {
                        await Task.Delay(2000, ct);
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }

                    if (ct.IsCancellationRequested) break;

                    string? sessionKey = await _lastFmService.FetchSessionKeyAsync(token);
                    if (!string.IsNullOrEmpty(sessionKey))
                    {
                        _currentAuthToken = null;
                        _dataLoaded = false;
                        var (username, _) = _lastFmService.GetUserSession();
                        NotificationService.ShowAuthSuccessNotification(username ?? LocalizationService.GetString("Common_User"));

                        this.DispatcherQueue?.TryEnqueue(async () =>
                        {
                            await LoadAccountStateAsync();
                        });
                        break;
                    }
                }
            }, ct);
        }

        private async Task TryCompleteAuthAsync()
        {
            if (string.IsNullOrEmpty(_currentAuthToken)) return;

            string? sessionKey = await _lastFmService.FetchSessionKeyAsync(_currentAuthToken);
            if (!string.IsNullOrEmpty(sessionKey))
            {
                StopAuthPolling();
                _currentAuthToken = null;
                _dataLoaded = false;
                var (username, _) = _lastFmService.GetUserSession();
                NotificationService.ShowAuthSuccessNotification(username ?? LocalizationService.GetString("Common_User"));
                await LoadAccountStateAsync();
            }
            else
            {
                AccountSubtitleText.Text = LocalizationService.GetString("Account_WaitingLastFmAuth");
                ActionButtonText.Text = LocalizationService.GetString("Account_ConnectText");
            }
        }

        private Task LoadAccountStateAsync()
        {
            bool isLbLoggedIn = _listenBrainzProvider.IsLoggedIn();
            bool isLastFmLoggedIn = _lastFmService.IsLoggedIn();
            bool isLibreFmLoggedIn = _libreFmService.IsLoggedIn();
            bool isAnyLoggedIn = isLbLoggedIn || isLastFmLoggedIn || isLibreFmLoggedIn;
            MainWindow.Current?.UpdateNavigationState(isAnyLoggedIn);

            var (lbUsername, _) = _listenBrainzProvider.GetUserSession();
            var (lfmUsername, _) = _lastFmService.GetUserSession();
            var (libreUsername, _) = _libreFmService.GetUserSession();

            if (isAnyLoggedIn)
            {
                var connectedNames = new List<string>(3);
                if (isLbLoggedIn) connectedNames.Add("ListenBrainz");
                if (isLastFmLoggedIn) connectedNames.Add("Last.fm");
                if (isLibreFmLoggedIn) connectedNames.Add("Libre.fm");

                string defaultUsername = lbUsername ?? lfmUsername ?? libreUsername ?? LocalizationService.GetString("Account_ConnectedUser");
                AccountTitleText.Text = SettingsService.GetDisplayName() ?? defaultUsername;
                AccountSubtitleText.Text = LocalizationService.Format("Account_ConnectedTo", string.Join(" • ", connectedNames));
                AccountDetailsText.Visibility = Visibility.Collapsed;
                EditDisplayNameButton.Visibility = Visibility.Visible;
                EditDisplayNameButton.Opacity = 0;
                EditDisplayNameButton.IsHitTestVisible = false;

                _ = LoadOrFetchUserAvatarAsync();

                ConnectDropDownButton.Style = (Style)Application.Current.Resources["DefaultButtonStyle"];
                ConnectDropDownButton.IsEnabled = true;
                ActionButtonText.Text = LocalizationService.GetString("Account_AccountsButton");
                ActionButtonIcon.Symbol = FluentIcons.Common.Symbol.Link;
                _dataLoaded = true;
            }
            else
            {
                AccountTitleText.Text = LocalizationService.GetString("Account_ConnectTitleText");
                AccountSubtitleText.Text = LocalizationService.GetString("Account_NotConnectedText");
                AccountDetailsText.Visibility = Visibility.Collapsed;
                EditDisplayNameButton.Visibility = Visibility.Collapsed;
                EditDisplayNameButton.Opacity = 0;
                EditDisplayNameButton.IsHitTestVisible = false;

                UserAvatarImage.Source = null;
                UserAvatarImage.Visibility = Visibility.Collapsed;
                UserAvatarFallbackIcon.Visibility = Visibility.Visible;
                DeleteCachedUserAvatar();

                ConnectDropDownButton.Style = (Style)Application.Current.Resources["AccentButtonStyle"];
                ConnectDropDownButton.IsEnabled = true;
                ActionButtonText.Text = LocalizationService.GetString("Account_ConnectText");
                ActionButtonIcon.Symbol = FluentIcons.Common.Symbol.Link;
            }

            ListenBrainzMenuItem.Text = isLbLoggedIn
                ? LocalizationService.Format("Account_DisconnectListenBrainz", lbUsername ?? string.Empty)
                : LocalizationService.GetString("Account_ConnectListenBrainzText");

            LastFmMenuItem.Text = isLastFmLoggedIn
                ? LocalizationService.Format("Account_DisconnectLastFm", lfmUsername ?? string.Empty)
                : LocalizationService.GetString(string.IsNullOrEmpty(_currentAuthToken) ? "Account_ConnectLastFmText" : "Account_CompleteLastFmLogin");

            LibreFmMenuItem.Text = isLibreFmLoggedIn
                ? LocalizationService.Format("Account_DisconnectLibreFm", libreUsername ?? string.Empty)
                : LocalizationService.GetString(string.IsNullOrEmpty(_currentLibreFmAuthToken) ? "Account_ConnectLibreFmText" : "Account_CompleteLibreFmLogin");

            if (ExportConfigButton != null) ExportConfigButton.IsEnabled = isAnyLoggedIn;
            if (ImportConfigButton != null) ImportConfigButton.IsEnabled = isAnyLoggedIn;
            if (ConfigBackupDescription != null)
            {
                ConfigBackupDescription.Text = LocalizationService.GetString(isAnyLoggedIn
                    ? "Account_BackupDescConnected"
                    : "Account_BackupDescDisconnectedText");
            }

            return Task.CompletedTask;
        }

        private void DisplayNameArea_PointerEntered(object sender, PointerRoutedEventArgs e)
        {
            if (EditDisplayNameButton.Visibility != Visibility.Visible) return;
            EditDisplayNameButton.Opacity = 1;
            EditDisplayNameButton.IsHitTestVisible = true;
        }

        private void DisplayNameArea_PointerExited(object sender, PointerRoutedEventArgs e)
        {
            EditDisplayNameButton.Opacity = 0;
            EditDisplayNameButton.IsHitTestVisible = false;
        }

        private async Task LoadOrFetchUserAvatarAsync()
        {
            try
            {
                if (File.Exists(UserAvatarCachePath))
                {
                    SetAvatarFromDisk();
                    return;
                }

                string seed = Guid.NewGuid().ToString("N");
                string url = $"https://api.dicebear.com/11.x/shape-grid/png?seed={seed}&size=160";
                using var response = await _avatarHttpClient.GetAsync(url);
                if (!response.IsSuccessStatusCode) return;

                byte[] bytes = await response.Content.ReadAsByteArrayAsync();
                if (bytes.Length == 0) return;

                string? dir = Path.GetDirectoryName(UserAvatarCachePath);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                await File.WriteAllBytesAsync(UserAvatarCachePath, bytes);
                this.DispatcherQueue?.TryEnqueue(SetAvatarFromDisk);
            }
            catch (Exception ex)
            {
                LogService.LogError("[AccountPage] Failed to load DiceBear avatar", ex);
            }
        }

        private void SetAvatarFromDisk()
        {
            try
            {
                if (!File.Exists(UserAvatarCachePath)) return;
                var bmp = new BitmapImage
                {
                    DecodePixelWidth = 160,
                    CreateOptions = BitmapCreateOptions.IgnoreImageCache,
                    UriSource = new Uri(UserAvatarCachePath)
                };
                UserAvatarImage.Source = bmp;
                UserAvatarImage.Visibility = Visibility.Visible;
                UserAvatarFallbackIcon.Visibility = Visibility.Collapsed;
            }
            catch (Exception ex)
            {
                LogService.LogError("[AccountPage] Failed to render cached avatar", ex);
            }
        }

        private static void DeleteCachedUserAvatar()
        {
            try
            {
                if (File.Exists(UserAvatarCachePath))
                {
                    File.Delete(UserAvatarCachePath);
                }
                if (File.Exists(LegacyUserAvatarPngPath))
                {
                    File.Delete(LegacyUserAvatarPngPath);
                }
                if (File.Exists(LegacyUserAvatarSvgPath))
                {
                    File.Delete(LegacyUserAvatarSvgPath);
                }
            }
            catch
            {
            }
        }

        private async void EditDisplayNameButton_Click(object sender, RoutedEventArgs e)
        {
            var (lbUsername, _) = _listenBrainzProvider.GetUserSession();
            var (lfmUsername, _) = _lastFmService.GetUserSession();
            var (libreUsername, _) = _libreFmService.GetUserSession();
            string defaultUsername = lbUsername ?? lfmUsername ?? libreUsername ?? LocalizationService.GetString("Account_ConnectedUser");

            var nameBox = new TextBox
            {
                Text = SettingsService.GetDisplayName() ?? string.Empty,
                PlaceholderText = defaultUsername,
                MaxLength = 40
            };

            var contentPanel = new StackPanel { Spacing = 8 };
            contentPanel.Children.Add(new TextBlock
            {
                Text = LocalizationService.GetString("Account_EditDisplayNameDesc"),
                Style = (Style)Application.Current.Resources["BodyTextBlockStyle"],
                Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
                TextWrapping = TextWrapping.Wrap
            });
            contentPanel.Children.Add(nameBox);

            var dialog = new ContentDialog
            {
                Title = LocalizationService.GetString("Account_EditDisplayNameTitle"),
                Content = contentPanel,
                PrimaryButtonText = LocalizationService.GetString("Common_Save"),
                CloseButtonText = LocalizationService.GetString("Common_Cancel"),
                DefaultButton = ContentDialogButton.Primary,
                XamlRoot = this.XamlRoot
            };

            var result = await dialog.ShowAsync();
            if (result == ContentDialogResult.Primary)
            {
                SettingsService.SetDisplayName(nameBox.Text);
                string resolvedName = SettingsService.GetDisplayName() ?? defaultUsername;
                AccountTitleText.Text = resolvedName;
            }
        }

        private async void ListenBrainzMenuItem_Click(object sender, RoutedEventArgs e)
        {
            if (_listenBrainzProvider.IsLoggedIn())
            {
                _listenBrainzProvider.ClearUserSession();
                _dataLoaded = false;
                await LoadAccountStateAsync();
                return;
            }

            var tokenInput = new PasswordBox
            {
                Header = LocalizationService.GetString("Account_TokenHeader"),
                PlaceholderText = LocalizationService.GetString("Account_TokenPlaceholder")
            };

            var errorText = new TextBlock
            {
                Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
                Foreground = new SolidColorBrush(Microsoft.UI.Colors.IndianRed),
                TextWrapping = TextWrapping.Wrap,
                Visibility = Visibility.Collapsed
            };

            var tokenLink = new HyperlinkButton
            {
                Content = LocalizationService.GetString("Account_GetTokenLink"),
                NavigateUri = new Uri("https://listenbrainz.org/settings/"),
                Padding = new Thickness(0)
            };

            var contentPanel = new StackPanel { Spacing = 10 };
            contentPanel.Children.Add(new TextBlock
            {
                Text = LocalizationService.GetString("Account_ListenBrainzDialogDesc"),
                Style = (Style)Application.Current.Resources["BodyTextBlockStyle"],
                Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
                TextWrapping = TextWrapping.Wrap
            });
            contentPanel.Children.Add(tokenInput);
            contentPanel.Children.Add(errorText);
            contentPanel.Children.Add(tokenLink);

            var dialog = new ContentDialog
            {
                Title = LocalizationService.GetString("Account_ConnectListenBrainzText"),
                Content = contentPanel,
                PrimaryButtonText = LocalizationService.GetString("Account_ConnectText"),
                CloseButtonText = LocalizationService.GetString("Common_Cancel"),
                DefaultButton = ContentDialogButton.Primary,
                IsPrimaryButtonEnabled = false,
                XamlRoot = this.XamlRoot
            };

            tokenInput.PasswordChanged += (s, args) =>
            {
                errorText.Visibility = Visibility.Collapsed;
                dialog.IsPrimaryButtonEnabled = !string.IsNullOrWhiteSpace(tokenInput.Password);
            };

            dialog.PrimaryButtonClick += async (s, args) =>
            {
                var deferral = args.GetDeferral();
                try
                {
                    dialog.IsPrimaryButtonEnabled = false;
                    tokenInput.IsEnabled = false;
                    var (success, username, errorMessage) = await _listenBrainzProvider.ValidateAndSaveTokenAsync(tokenInput.Password);
                    if (success && !string.IsNullOrEmpty(username))
                    {
                        NotificationService.ShowAuthSuccessNotification(username);
                    }
                    else
                    {
                        args.Cancel = true;
                        errorText.Text = errorMessage ?? LocalizationService.GetString("Account_InvalidToken");
                        errorText.Visibility = Visibility.Visible;
                        dialog.IsPrimaryButtonEnabled = true;
                        tokenInput.IsEnabled = true;
                    }
                }
                finally
                {
                    deferral.Complete();
                }
            };

            var result = await dialog.ShowAsync();
            if (result == ContentDialogResult.Primary)
            {
                _dataLoaded = false;
                await LoadAccountStateAsync();
            }
        }

        private async void LastFmMenuItem_Click(object sender, RoutedEventArgs e)
        {
            if (_lastFmService.IsLoggedIn())
            {
                StopAuthPolling();
                _lastFmService.ClearUserSession();
                _currentAuthToken = null;
                _dataLoaded = false;
                await LoadAccountStateAsync();
            }
            else
            {
                try
                {
                    ConnectDropDownButton.IsEnabled = false;
                    ActionButtonIcon.Visibility = Visibility.Collapsed;
                    ActionButtonRing.Visibility = Visibility.Visible;
                    ActionButtonRing.IsActive = true;

                    if (!string.IsNullOrEmpty(_currentAuthToken))
                    {
                        string? k = await _lastFmService.FetchSessionKeyAsync(_currentAuthToken);
                        if (!string.IsNullOrEmpty(k))
                        {
                            StopAuthPolling();
                            _currentAuthToken = null;
                            _dataLoaded = false;
                            var (u, _) = _lastFmService.GetUserSession();
                            NotificationService.ShowAuthSuccessNotification(u ?? LocalizationService.GetString("Common_User"));
                            await LoadAccountStateAsync();
                            return;
                        }
                    }

                    _currentAuthToken = await _lastFmService.RequestAuthTokenAsync();

                    if (!string.IsNullOrEmpty(_currentAuthToken))
                    {
                        AccountSubtitleText.Text = LocalizationService.GetString("Account_AuthorizeLastFmBrowser");
                        LastFmMenuItem.Text = LocalizationService.GetString("Account_CompleteLastFmLogin");
                        await _lastFmService.OpenAuthPageInBrowserAsync(_currentAuthToken);
                        StartAuthPolling(_currentAuthToken);
                    }
                    else
                    {
                        AccountSubtitleText.Text = LocalizationService.GetString("Account_LastFmTokenFailed");
                        LastFmMenuItem.Text = LocalizationService.GetString("Account_RetryLastFmLogin");
                        _currentAuthToken = null;
                    }
                }
                finally
                {
                    ConnectDropDownButton.IsEnabled = true;
                    ActionButtonRing.IsActive = false;
                    ActionButtonRing.Visibility = Visibility.Collapsed;
                    ActionButtonIcon.Visibility = Visibility.Visible;
                }
            }
        }

        private async void LibreFmMenuItem_Click(object sender, RoutedEventArgs e)
        {
            if (_libreFmService.IsLoggedIn())
            {
                StopLibreFmAuthPolling();
                _libreFmService.ClearUserSession();
                _currentLibreFmAuthToken = null;
                _dataLoaded = false;
                await LoadAccountStateAsync();
            }
            else
            {
                try
                {
                    ConnectDropDownButton.IsEnabled = false;
                    ActionButtonIcon.Visibility = Visibility.Collapsed;
                    ActionButtonRing.Visibility = Visibility.Visible;
                    ActionButtonRing.IsActive = true;

                    if (!string.IsNullOrEmpty(_currentLibreFmAuthToken))
                    {
                        string? k = await _libreFmService.FetchSessionKeyAsync(_currentLibreFmAuthToken);
                        if (!string.IsNullOrEmpty(k))
                        {
                            StopLibreFmAuthPolling();
                            _currentLibreFmAuthToken = null;
                            _dataLoaded = false;
                            var (u, _) = _libreFmService.GetUserSession();
                            NotificationService.ShowAuthSuccessNotification(u ?? LocalizationService.GetString("Common_User"));
                            await LoadAccountStateAsync();
                            return;
                        }
                    }

                    _currentLibreFmAuthToken = await _libreFmService.RequestAuthTokenAsync();

                    if (!string.IsNullOrEmpty(_currentLibreFmAuthToken))
                    {
                        AccountSubtitleText.Text = LocalizationService.GetString("Account_AuthorizeLibreFmBrowser");
                        LibreFmMenuItem.Text = LocalizationService.GetString("Account_CompleteLibreFmLogin");
                        await _libreFmService.OpenAuthPageInBrowserAsync(_currentLibreFmAuthToken);
                        StartLibreFmAuthPolling(_currentLibreFmAuthToken);
                    }
                    else
                    {
                        AccountSubtitleText.Text = LocalizationService.GetString("Account_LibreFmTokenFailed");
                        LibreFmMenuItem.Text = LocalizationService.GetString("Account_RetryLibreFmLogin");
                        _currentLibreFmAuthToken = null;
                    }
                }
                finally
                {
                    ConnectDropDownButton.IsEnabled = true;
                    ActionButtonRing.IsActive = false;
                    ActionButtonRing.Visibility = Visibility.Collapsed;
                    ActionButtonIcon.Visibility = Visibility.Visible;
                }
            }
        }

        public void UpdateOfflineCacheStatus(int pendingCount = 0)
        {
            if (OfflineCacheStatusDescription == null) return;

            if (pendingCount <= 0)
            {
                OfflineCacheStatusDescription.Text = LocalizationService.GetString("Account_OfflineCacheEmptyText");
                if (SyncNowButton != null) SyncNowButton.IsEnabled = false;
                if (ClearCacheButton != null) ClearCacheButton.IsEnabled = false;
            }
            else
            {
                string itemText = pendingCount == 1
                    ? LocalizationService.GetString("Common_OneScrobble")
                    : LocalizationService.Format("Common_ManyScrobbles", pendingCount);
                OfflineCacheStatusDescription.Text = LocalizationService.Format("Account_OfflineCachePending", itemText);
                if (SyncNowButton != null) SyncNowButton.IsEnabled = true;
                if (ClearCacheButton != null) ClearCacheButton.IsEnabled = true;
            }
        }

        private async void SyncNowButton_Click(object sender, RoutedEventArgs e)
        {
            if (SyncNowButton == null) return;
            SyncNowButton.IsEnabled = false;
            await OfflineCacheWorker.Instance.ForceSyncAsync();
        }

        private async void ClearCacheButton_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new ContentDialog
            {
                Title = LocalizationService.GetString("Account_ClearCacheDialogTitle"),
                Content = LocalizationService.GetString("Account_ClearCacheDialogContent"),
                PrimaryButtonText = LocalizationService.GetString("Common_Clear"),
                CloseButtonText = LocalizationService.GetString("Common_Cancel"),
                DefaultButton = ContentDialogButton.Close,
                XamlRoot = this.XamlRoot
            };

            var result = await dialog.ShowAsync();
            if (result == ContentDialogResult.Primary)
            {
                await OfflineCacheService.Instance.ClearCacheAsync();
                await OfflineCacheWorker.Instance.UpdateCacheCountAsync();
            }
        }

        private void ScrollViewer_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (MainContentPanel == null) return;
            MainContentPanel.HorizontalAlignment = HorizontalAlignment.Center;
            MainContentPanel.Width = Math.Max(0, (e.NewSize.Width - 64) * 0.9);
        }

        private IntPtr GetWindowHandle()
        {
            if (MainWindow.Current != null)
            {
                return WinRT.Interop.WindowNative.GetWindowHandle(MainWindow.Current);
            }
            return IntPtr.Zero;
        }

        private async void ExportConfigButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                int localCount = await LocalHistoryService.Instance.GetTotalCountAsync();
                string countLabel = localCount == 1
                    ? LocalizationService.GetString("Account_OneLocalScrobble")
                    : LocalizationService.Format("Account_ManyLocalScrobbles", $"{localCount:N0}");

                var includeHistoryCheckBox = new CheckBox
                {
                    Content = LocalizationService.Format("Account_IncludeLocalHistory", countLabel),
                    IsChecked = true
                };

                var optionsPanel = new StackPanel { Spacing = 10 };
                optionsPanel.Children.Add(new TextBlock
                {
                    Text = LocalizationService.GetString("Account_ExportDialogDesc"),
                    Style = (Style)Application.Current.Resources["BodyTextBlockStyle"],
                    Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
                    TextWrapping = TextWrapping.Wrap
                });
                optionsPanel.Children.Add(includeHistoryCheckBox);

                var optionsDialog = new ContentDialog
                {
                    Title = LocalizationService.GetString("Account_ExportDialogTitle"),
                    Content = optionsPanel,
                    PrimaryButtonText = LocalizationService.GetString("Common_Continue"),
                    CloseButtonText = LocalizationService.GetString("Common_Cancel"),
                    DefaultButton = ContentDialogButton.Primary,
                    XamlRoot = this.XamlRoot
                };

                if (await optionsDialog.ShowAsync() != ContentDialogResult.Primary)
                {
                    return;
                }

                bool includeLocalHistory = includeHistoryCheckBox.IsChecked == true;

                var savePicker = new FileSavePicker();
                var hwnd = GetWindowHandle();
                if (hwnd != IntPtr.Zero)
                {
                    WinRT.Interop.InitializeWithWindow.Initialize(savePicker, hwnd);
                }

                savePicker.SuggestedStartLocation = PickerLocationId.DocumentsLibrary;
                savePicker.FileTypeChoices.Add(LocalizationService.GetString("Account_JsonFileType"), new List<string> { ".json" });
                savePicker.SuggestedFileName = $"FluentScrobbler-Backup-{DateTime.Now:yyyyMMdd}.json";

                var file = await savePicker.PickSaveFileAsync();
                if (file != null)
                {
                    await SettingsService.ExportSettingsAsync(file.Path, includeLocalHistory);

                    var dialog = new ContentDialog
                    {
                        Title = LocalizationService.GetString("Account_ExportSuccessTitle"),
                        Content = LocalizationService.Format("Account_ExportSuccessContent", file.Path),
                        CloseButtonText = LocalizationService.GetString("Common_Ok"),
                        DefaultButton = ContentDialogButton.Close,
                        XamlRoot = this.XamlRoot
                    };
                    await dialog.ShowAsync();
                }
            }
            catch (Exception ex)
            {
                LogService.LogError("[Export Settings Error]", ex);
                var errorDialog = new ContentDialog
                {
                    Title = LocalizationService.GetString("Account_ExportFailedTitle"),
                    Content = LocalizationService.Format("Account_ExportFailedContent", ex.Message),
                    CloseButtonText = LocalizationService.GetString("Common_Ok"),
                    DefaultButton = ContentDialogButton.Close,
                    XamlRoot = this.XamlRoot
                };
                await errorDialog.ShowAsync();
            }
        }

        private async void ImportConfigButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var openPicker = new FileOpenPicker();
                var hwnd = GetWindowHandle();
                if (hwnd != IntPtr.Zero)
                {
                    WinRT.Interop.InitializeWithWindow.Initialize(openPicker, hwnd);
                }

                openPicker.SuggestedStartLocation = PickerLocationId.DocumentsLibrary;
                openPicker.FileTypeFilter.Add(".json");

                var file = await openPicker.PickSingleFileAsync();
                if (file != null)
                {
                    var confirmDialog = new ContentDialog
                    {
                        Title = LocalizationService.GetString("Account_ImportConfirmTitle"),
                        Content = LocalizationService.GetString("Account_ImportConfirmContent"),
                        PrimaryButtonText = LocalizationService.GetString("Account_ImportText"),
                        CloseButtonText = LocalizationService.GetString("Common_Cancel"),
                        DefaultButton = ContentDialogButton.Close,
                        XamlRoot = this.XamlRoot
                    };

                    var result = await confirmDialog.ShowAsync();
                    if (result == ContentDialogResult.Primary)
                    {
                        bool imported = await SettingsService.ImportSettingsAsync(file.Path);
                        if (imported)
                        {
                            var successDialog = new ContentDialog
                            {
                                Title = LocalizationService.GetString("Account_ImportSuccessTitle"),
                                Content = LocalizationService.GetString("Account_ImportSuccessContent"),
                                CloseButtonText = LocalizationService.GetString("Common_Ok"),
                                DefaultButton = ContentDialogButton.Close,
                                XamlRoot = this.XamlRoot
                            };
                            await successDialog.ShowAsync();
                        }
                        else
                        {
                            var failDialog = new ContentDialog
                            {
                                Title = LocalizationService.GetString("Account_ImportFailedTitle"),
                                Content = LocalizationService.GetString("Account_ImportInvalidFile"),
                                CloseButtonText = LocalizationService.GetString("Common_Ok"),
                                DefaultButton = ContentDialogButton.Close,
                                XamlRoot = this.XamlRoot
                            };
                            await failDialog.ShowAsync();
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                LogService.LogError("[Import Settings Error]", ex);
                var errorDialog = new ContentDialog
                {
                    Title = LocalizationService.GetString("Account_ImportFailedTitle"),
                    Content = LocalizationService.Format("Account_ImportFailedContent", ex.Message),
                    CloseButtonText = LocalizationService.GetString("Common_Ok"),
                    DefaultButton = ContentDialogButton.Close,
                    XamlRoot = this.XamlRoot
                };
                await errorDialog.ShowAsync();
            }
        }
    }
}
