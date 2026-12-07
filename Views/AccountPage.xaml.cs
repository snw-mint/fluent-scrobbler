using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Threading.Tasks;
using Windows.Storage.Pickers;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using FluentScrobbler.Services;

namespace FluentScrobbler.Views
{
    public sealed partial class AccountPage : Page
    {
        private static readonly HttpClient _avatarHttpClient = new() { Timeout = TimeSpan.FromSeconds(10) };
        private static readonly string UserAvatarCachePath = Path.Combine(AppInfoService.AppDataPath, "Data", "user_avatar.png");

        private readonly LastFmService _lastFmService = new();
        private readonly ListenBrainzProvider _listenBrainzProvider = new();
        private string? _currentAuthToken;
        private bool _dataLoaded;
        private System.Threading.CancellationTokenSource? _authPollCts;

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
            if (args.WindowActivationState != WindowActivationState.Deactivated && !string.IsNullOrEmpty(_currentAuthToken) && !_lastFmService.IsLoggedIn())
            {
                await TryCompleteAuthAsync();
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
                        NotificationService.ShowAuthSuccessNotification(username ?? "User");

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
                NotificationService.ShowAuthSuccessNotification(username ?? "User");
                await LoadAccountStateAsync();
            }
            else
            {
                AccountSubtitleText.Text = "Waiting for Last.fm authorization in browser...";
                ActionButtonText.Text = "Connect";
            }
        }

        private Task LoadAccountStateAsync()
        {
            bool isLbLoggedIn = _listenBrainzProvider.IsLoggedIn();
            bool isLastFmLoggedIn = _lastFmService.IsLoggedIn();
            bool isAnyLoggedIn = isLbLoggedIn || isLastFmLoggedIn;
            MainWindow.Current?.UpdateNavigationState(isAnyLoggedIn);

            var (lbUsername, _) = _listenBrainzProvider.GetUserSession();
            var (lfmUsername, _) = _lastFmService.GetUserSession();

            if (isAnyLoggedIn)
            {
                var connectedNames = new List<string>(2);
                if (isLbLoggedIn) connectedNames.Add("ListenBrainz");
                if (isLastFmLoggedIn) connectedNames.Add("Last.fm");

                AccountTitleText.Text = lbUsername ?? lfmUsername ?? "Connected User";
                AccountSubtitleText.Text = $"Connected to {string.Join(" • ", connectedNames)}";
                AccountDetailsText.Visibility = Visibility.Collapsed;

                UserAvatarPicture.DisplayName = AccountTitleText.Text;
                _ = LoadOrFetchUserAvatarAsync();

                ConnectDropDownButton.Style = (Style)Application.Current.Resources["DefaultButtonStyle"];
                ConnectDropDownButton.IsEnabled = true;
                ActionButtonText.Text = "Accounts";
                ActionButtonIcon.Symbol = FluentIcons.Common.Symbol.Link;
                _dataLoaded = true;
            }
            else
            {
                AccountTitleText.Text = "Connect an Account";
                AccountSubtitleText.Text = "Not connected";
                AccountDetailsText.Visibility = Visibility.Collapsed;

                UserAvatarPicture.ProfilePicture = null;
                UserAvatarPicture.DisplayName = string.Empty;
                DeleteCachedUserAvatar();

                ConnectDropDownButton.Style = (Style)Application.Current.Resources["AccentButtonStyle"];
                ConnectDropDownButton.IsEnabled = true;
                ActionButtonText.Text = "Connect";
                ActionButtonIcon.Symbol = FluentIcons.Common.Symbol.Link;
            }

            ListenBrainzMenuItem.Text = isLbLoggedIn
                ? $"Disconnect ListenBrainz ({lbUsername})"
                : "Connect ListenBrainz";

            LastFmMenuItem.Text = isLastFmLoggedIn
                ? $"Disconnect Last.fm ({lfmUsername})"
                : (string.IsNullOrEmpty(_currentAuthToken) ? "Connect Last.fm" : "Complete Last.fm Login");

            if (ExportConfigButton != null) ExportConfigButton.IsEnabled = isAnyLoggedIn;
            if (ImportConfigButton != null) ImportConfigButton.IsEnabled = isAnyLoggedIn;
            if (ConfigBackupDescription != null)
            {
                ConfigBackupDescription.Text = isAnyLoggedIn
                    ? "Export your settings to a JSON file or import existing preferences."
                    : "Connect an account to export or import your application settings.";
            }

            return Task.CompletedTask;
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
                string url = $"https://api.dicebear.com/11.x/slice/png?seed={seed}&size=160";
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
                UserAvatarPicture.ProfilePicture = bmp;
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
            }
            catch
            {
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
                Header = "User Token",
                PlaceholderText = "Paste your ListenBrainz User Token"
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
                Content = "Get your User Token on ListenBrainz",
                NavigateUri = new Uri("https://listenbrainz.org/settings/"),
                Padding = new Thickness(0)
            };

            var contentPanel = new StackPanel { Spacing = 10 };
            contentPanel.Children.Add(new TextBlock
            {
                Text = "Enter your ListenBrainz User Token to scrobble and load your listening history.",
                Style = (Style)Application.Current.Resources["BodyTextBlockStyle"],
                Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
                TextWrapping = TextWrapping.Wrap
            });
            contentPanel.Children.Add(tokenInput);
            contentPanel.Children.Add(errorText);
            contentPanel.Children.Add(tokenLink);

            var dialog = new ContentDialog
            {
                Title = "Connect ListenBrainz",
                Content = contentPanel,
                PrimaryButtonText = "Connect",
                CloseButtonText = "Cancel",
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
                        errorText.Text = errorMessage ?? "Invalid user token.";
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
                            NotificationService.ShowAuthSuccessNotification(u ?? "User");
                            await LoadAccountStateAsync();
                            return;
                        }
                    }

                    _currentAuthToken = await _lastFmService.RequestAuthTokenAsync();

                    if (!string.IsNullOrEmpty(_currentAuthToken))
                    {
                        AccountSubtitleText.Text = "Authorize Last.fm in browser...";
                        LastFmMenuItem.Text = "Complete Last.fm Login";
                        await _lastFmService.OpenAuthPageInBrowserAsync(_currentAuthToken);
                        StartAuthPolling(_currentAuthToken);
                    }
                    else
                    {
                        AccountSubtitleText.Text = "Failed to request Last.fm token. Please try again.";
                        LastFmMenuItem.Text = "Retry Last.fm Login";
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

        public void UpdateOfflineCacheStatus(int pendingCount = 0)
        {
            if (OfflineCacheStatusDescription == null) return;

            if (pendingCount <= 0)
            {
                OfflineCacheStatusDescription.Text = "No scrobbles pending in offline cache.";
                if (SyncNowButton != null) SyncNowButton.IsEnabled = false;
                if (ClearCacheButton != null) ClearCacheButton.IsEnabled = false;
            }
            else
            {
                string itemText = pendingCount == 1 ? "1 scrobble" : $"{pendingCount} scrobbles";
                OfflineCacheStatusDescription.Text = $"{itemText} saved locally awaiting internet connection.";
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
                Title = "Clear Offline Cache?",
                Content = "Are you sure you want to permanently delete all locally saved scrobbles?",
                PrimaryButtonText = "Clear",
                CloseButtonText = "Cancel",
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
                string countLabel = localCount == 1 ? "1 local scrobble" : $"{localCount:N0} local scrobbles";

                var includeHistoryCheckBox = new CheckBox
                {
                    Content = $"Include local scrobble history & loved tracks ({countLabel})",
                    IsChecked = true
                };

                var optionsPanel = new StackPanel { Spacing = 10 };
                optionsPanel.Children.Add(new TextBlock
                {
                    Text = "Export your settings, media source filters, and blocked rules to a backup JSON file.",
                    Style = (Style)Application.Current.Resources["BodyTextBlockStyle"],
                    Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
                    TextWrapping = TextWrapping.Wrap
                });
                optionsPanel.Children.Add(includeHistoryCheckBox);

                var optionsDialog = new ContentDialog
                {
                    Title = "Export Backup",
                    Content = optionsPanel,
                    PrimaryButtonText = "Continue",
                    CloseButtonText = "Cancel",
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
                savePicker.FileTypeChoices.Add("JSON File", new List<string> { ".json" });
                savePicker.SuggestedFileName = $"FluentScrobbler-Backup-{DateTime.Now:yyyyMMdd}.json";

                var file = await savePicker.PickSaveFileAsync();
                if (file != null)
                {
                    await SettingsService.ExportSettingsAsync(file.Path, includeLocalHistory);

                    var dialog = new ContentDialog
                    {
                        Title = "Backup Exported",
                        Content = $"Your backup was successfully exported to:\n{file.Path}",
                        CloseButtonText = "OK",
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
                    Title = "Export Failed",
                    Content = $"Could not export settings: {ex.Message}",
                    CloseButtonText = "OK",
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
                        Title = "Import Settings?",
                        Content = "Importing settings will overwrite your current application preferences. Do you wish to continue?",
                        PrimaryButtonText = "Import",
                        CloseButtonText = "Cancel",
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
                                Title = "Settings Imported",
                                Content = "Settings were imported successfully! You may need to restart the application for all changes to take full effect.",
                                CloseButtonText = "OK",
                                DefaultButton = ContentDialogButton.Close,
                                XamlRoot = this.XamlRoot
                            };
                            await successDialog.ShowAsync();
                        }
                        else
                        {
                            var failDialog = new ContentDialog
                            {
                                Title = "Import Failed",
                                Content = "The selected file is not a valid Fluent Scrobbler settings backup or is corrupted.",
                                CloseButtonText = "OK",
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
                    Title = "Import Failed",
                    Content = $"Could not import settings: {ex.Message}",
                    CloseButtonText = "OK",
                    DefaultButton = ContentDialogButton.Close,
                    XamlRoot = this.XamlRoot
                };
                await errorDialog.ShowAsync();
            }
        }
    }
}
