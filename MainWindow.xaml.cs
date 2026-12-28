using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading.Tasks;
using System.Windows.Input;
using H.NotifyIcon;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.Storage.Streams;
using FluentScrobbler.Services;
using FluentScrobbler.Views;

namespace FluentScrobbler
{
    public class TrayRelayCommand : ICommand
    {
        private readonly Action _execute;
        public TrayRelayCommand(Action execute) => _execute = execute;
        public bool CanExecute(object? parameter) => true;
        public void Execute(object? parameter) => _execute();
        public event EventHandler? CanExecuteChanged { add { } remove { } }
    }

    public sealed partial class MainWindow : Window
    {
#if DEBUG
        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);
#endif

        private const uint WM_GETMINMAXINFO = 0x0024;

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT
        {
            public int X;
            public int Y;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MINMAXINFO
        {
            public POINT ptReserved;
            public POINT ptMaxSize;
            public POINT ptMaxPosition;
            public POINT ptMinTrackSize;
            public POINT ptMaxTrackSize;
        }

        private delegate nint SubclassProc(IntPtr hWnd, uint uMsg, nuint wParam, nint lParam, nuint uIdSubclass, nuint dwRefData);

        [DllImport("comctl32.dll", SetLastError = true)]
        private static extern bool SetWindowSubclass(IntPtr hWnd, SubclassProc pfnSubclass, nuint uIdSubclass, nuint dwRefData);

        [DllImport("comctl32.dll", SetLastError = true)]
        private static extern bool RemoveWindowSubclass(IntPtr hWnd, SubclassProc pfnSubclass, nuint uIdSubclass);

        [DllImport("comctl32.dll", SetLastError = true)]
        private static extern nint DefSubclassProc(IntPtr hWnd, uint uMsg, nuint wParam, nint lParam);

        [DllImport("user32.dll")]
        private static extern uint GetDpiForWindow(IntPtr hwnd);

        public static new MainWindow? Current { get; private set; }
        public ElementTheme CurrentTheme { get; private set; } = ElementTheme.Default;
        public Windows.UI.Color CurrentAccentColor { get; private set; }
        public bool IsManualColor { get; private set; } = false;
        private readonly TrayThemeService _trayThemeService = new();
        private ScrobbleStatusInfo _currentScrobbleStatus = new(ScrobbleStatus.Idle);
        private TaskbarIcon? AppTrayIcon;
        private TrayFlyoutWindow? _trayFlyoutWindow;
        private readonly IntPtr _hWnd;
        private readonly SubclassProc _subclassProc;

        public MainWindow()
        {
            Current = this;
            this.InitializeComponent();
            AppVersionText.Text = AppInfoService.FormattedVersion;
            this.ExtendsContentIntoTitleBar = true;
            this.SetTitleBar(AppTitleBar);
            this.Title = "Fluent Scrobbler";

            var windowHandle = WinRT.Interop.WindowNative.GetWindowHandle(this);
            _hWnd = windowHandle;
            _subclassProc = new SubclassProc(WindowSubclassHandler);
            SetWindowSubclass(_hWnd, _subclassProc, 1, 0);

            var windowId = Microsoft.UI.Win32Interop.GetWindowIdFromWindow(windowHandle);
            var appWindow = Microsoft.UI.Windowing.AppWindow.GetFromWindowId(windowId);

            string iconPath = System.IO.Path.Combine(System.AppContext.BaseDirectory, "Assets", "AppIcon.ico");
            if (System.IO.File.Exists(iconPath))
            {
                appWindow.SetIcon(iconPath);
            }

            LoadSavedTheme();
            InitializeTrayTheme();

            ContentFrame.Navigated += ContentFrame_Navigated;
            this.Activated += MainWindow_Activated;
            this.Closed += MainWindow_Closed;

            ScrobblerBackgroundService.Instance.TrackScrobbled += OnGlobalHistoryInvalidated;
            OfflineCacheWorker.Instance.CacheSynced += OnGlobalHistoryInvalidated;

#if DEBUG
            this.RootGrid.KeyDown += async (s, e) =>
            {
                if (e.Key == Windows.System.VirtualKey.F12)
                {
                    await CapturarScreenshot4KAsync();
                }
            };
#endif

            ScrobblerBackgroundService.Instance.Start();
            OfflineCacheWorker.Instance.Start();
        }

#if DEBUG
        public async Task CapturarScreenshot4KAsync(string nomeArquivo = "FluentScrobbler_Screenshot_4K.png")
        {
            IntPtr hWnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
            var posicaoOriginal = this.AppWindow.Position;
            SizeInt32 tamanhoOriginal = this.AppWindow.Size;

            int larguraBase = 1920;
            int alturaBase = 1080;
            int larguraFinal4K = 3840;
            int alturaFinal4K = 2160;
            
            var oldBackground = this.RootGrid.Background;

            try
            {
                SetWindowPos(hWnd, IntPtr.Zero, 0, 0, larguraBase, alturaBase, 0x0004 | 0x0010);
                
                this.RootGrid.Background = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["ApplicationPageBackgroundThemeBrush"];

                this.RootGrid.Width = larguraBase;
                this.RootGrid.Height = alturaBase;

                await Task.Delay(300);
                this.RootGrid.UpdateLayout();

                var renderBitmap = new RenderTargetBitmap();
                await renderBitmap.RenderAsync(this.RootGrid, larguraFinal4K, alturaFinal4K);

                IBuffer pixelBuffer = await renderBitmap.GetPixelsAsync();
                byte[] pixels = pixelBuffer.ToArray();

                StorageFolder pastaImagens = KnownFolders.PicturesLibrary;
                StorageFile arquivo = await pastaImagens.CreateFileAsync(
                    nomeArquivo,
                    CreationCollisionOption.GenerateUniqueName
                );

                using (IRandomAccessStream stream = await arquivo.OpenAsync(FileAccessMode.ReadWrite))
                {
                    BitmapEncoder encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
                    encoder.SetPixelData(
                        BitmapPixelFormat.Bgra8,
                        BitmapAlphaMode.Premultiplied,
                        (uint)renderBitmap.PixelWidth,
                        (uint)renderBitmap.PixelHeight,
                        96,
                        96,
                        pixels);

                    await encoder.FlushAsync();
                }
            }
            finally
            {
                this.RootGrid.Background = oldBackground;
                this.RootGrid.ClearValue(FrameworkElement.WidthProperty);
                this.RootGrid.ClearValue(FrameworkElement.HeightProperty);

                SetWindowPos(hWnd, IntPtr.Zero, posicaoOriginal.X, posicaoOriginal.Y, tamanhoOriginal.Width, tamanhoOriginal.Height, 0x0004 | 0x0010);
                this.RootGrid.UpdateLayout();
            }
        }
#endif

        #region Tray Icon Logic

        private void InitializeTrayTheme()
        {
            AppTrayIcon = new TaskbarIcon
            {
                ToolTipText = LocalizationService.Format("Tray_TooltipFormat", LocalizationService.GetString("Status_Idle")),
                NoLeftClickDelay = true,
                LeftClickCommand = new TrayRelayCommand(OnTrayIconLeftClick),
                DoubleClickCommand = new TrayRelayCommand(OnTrayIconLeftClick)
            };

            var openItem = new MenuFlyoutItem
            {
                Text = LocalizationService.GetString("Tray_Open"),
                Command = new TrayRelayCommand(() => this.DispatcherQueue.TryEnqueue(OpenMainWindow))
            };

            var exitItem = new MenuFlyoutItem
            {
                Text = LocalizationService.GetString("Tray_Exit"),
                Command = new TrayRelayCommand(() => this.DispatcherQueue.TryEnqueue(ShutdownApp))
            };

            AppTrayIcon.ContextFlyout = new MenuFlyout
            {
                Items = { openItem, new MenuFlyoutSeparator(), exitItem }
            };

            AppTrayIcon.ForceCreate(enablesEfficiencyMode: false);
            if (SettingsService.IsTrayFlyoutEnabled())
            {
                _trayFlyoutWindow = new TrayFlyoutWindow();
            }

            UpdateTrayIcon();
            UpdateTrayToolTip();

            _trayThemeService.RegisterThemeChangeCallback(() =>
            {
                this.DispatcherQueue.TryEnqueue(() => UpdateTrayIcon());
            });

            ScrobblerBackgroundService.Instance.CurrentTrackIgnoredChanged += (sender, isIgnored) =>
            {
                this.DispatcherQueue.TryEnqueue(() => { UpdateTrayIcon(); UpdateTrayToolTip(); });
            };

            BlockedRulesService.Instance.BlockedRulesChanged += (sender, e) =>
            {
                this.DispatcherQueue.TryEnqueue(() => { UpdateTrayIcon(); UpdateTrayToolTip(); });
            };

            ScrobblerBackgroundService.Instance.StatusChanged += (sender, statusInfo) =>
            {
                this.DispatcherQueue.TryEnqueue(() => UpdateScrobbleStatus(statusInfo));
            };

            OfflineCacheWorker.Instance.OfflineModeChanged += (sender, isOffline) =>
            {
                this.DispatcherQueue.TryEnqueue(() => { UpdateTrayIcon(); UpdateTrayToolTip(); });
            };

            OfflineCacheWorker.Instance.CacheCountChanged += (sender, count) =>
            {
                this.DispatcherQueue.TryEnqueue(() => { UpdateTrayIcon(); UpdateTrayToolTip(); });
            };
        }

        public void UpdateScrobbleStatus(ScrobbleStatusInfo statusInfo)
        {
            _currentScrobbleStatus = statusInfo;
            UpdateTrayIcon();
            UpdateTrayToolTip();
        }

        private readonly Dictionary<string, BitmapImage> _trayIconCache = new(StringComparer.OrdinalIgnoreCase);

        private BitmapImage GetCachedTrayIcon(string relativePath)
        {
            if (!_trayIconCache.TryGetValue(relativePath, out var bmp))
            {
                bmp = new BitmapImage(new Uri(relativePath));
                _trayIconCache[relativePath] = bmp;
            }
            return bmp;
        }

        private void UpdateTrayIcon()
        {
            if (AppTrayIcon == null) return;

            var theme = _trayThemeService.GetCurrentTheme();
            string colorSuffix = theme == TrayTheme.Dark ? "white" : "black";
            bool isInactiveOrIgnored =
                _currentScrobbleStatus.Status == ScrobbleStatus.Idle ||
                _currentScrobbleStatus.Status == ScrobbleStatus.Blocked ||
                ScrobblerBackgroundService.Instance.IsCurrentTrackIgnored ||
                ScrobblerBackgroundService.Instance.IsCurrentTrackBlocked;

            bool isActive = !isInactiveOrIgnored;
            bool isError = _currentScrobbleStatus.Status == ScrobbleStatus.Error || OfflineCacheWorker.Instance.OfflineMode;

            string statePrefix = isError ? "error" : (isActive ? "active" : "idle");
            string relativePath = $"ms-appx:///Assets/Tray/tray-{statePrefix}-{colorSuffix}.ico";

            try
            {
                AppTrayIcon.IconSource = GetCachedTrayIcon(relativePath);
            }
            catch (Exception ex)
            {
                LogService.LogError($"[Tray Icon] Failed to load tray icon: {relativePath}", ex);

                string fallbackPrefix = isActive ? "active" : "idle";
                string fallbackPath = $"ms-appx:///Assets/Tray/tray-{fallbackPrefix}-{colorSuffix}.ico";
                try
                {
                    AppTrayIcon.IconSource = GetCachedTrayIcon(fallbackPath);
                }
                catch
                {
                }
            }
        }

        private async void UpdateTrayToolTip()
        {
            if (AppTrayIcon == null) return;

            string statusText = _currentScrobbleStatus.Status switch
            {
                ScrobbleStatus.Listening => LocalizationService.GetString("Status_Listening"),
                ScrobbleStatus.Sent => LocalizationService.GetString("Status_Sent"),
                ScrobbleStatus.Error => LocalizationService.GetString("Status_Error"),
                ScrobbleStatus.Blocked => LocalizationService.GetString("Status_Blocked"),
                _ => LocalizationService.GetString("Status_Idle")
            };

            if (_currentScrobbleStatus.Status == ScrobbleStatus.Blocked || ScrobblerBackgroundService.Instance.IsCurrentTrackBlocked)
            {
                statusText = LocalizationService.GetString("Status_Blocked");
            }
            else if (ScrobblerBackgroundService.Instance.IsCurrentTrackIgnored)
            {
                statusText = LocalizationService.GetString("Status_Ignored");
            }

            if (OfflineCacheWorker.Instance.OfflineMode)
            {
                int pendingCount = await OfflineCacheService.Instance.GetPendingCountAsync();
                statusText = LocalizationService.Format("Tray_PendingOffline", pendingCount);
            }

            if (_currentScrobbleStatus.Status == ScrobbleStatus.Idle ||
                (string.IsNullOrEmpty(_currentScrobbleStatus.Track) && string.IsNullOrEmpty(_currentScrobbleStatus.Artist)))
            {
                AppTrayIcon.ToolTipText = $"Fluent Scrobbler\n{statusText}";
            }
            else
            {
                string track = _currentScrobbleStatus.Track ?? string.Empty;
                string artist = _currentScrobbleStatus.Artist ?? string.Empty;

                string header = !string.IsNullOrEmpty(artist) && !string.IsNullOrEmpty(track)
                    ? $"{artist} · {track}"
                    : (!string.IsNullOrEmpty(track) ? track : artist);

                AppTrayIcon.ToolTipText = $"{header}\n{statusText}";
            }
        }

        public void SetTrayFlyoutState(bool enabled)
        {
            if (enabled)
            {
                _trayFlyoutWindow ??= new TrayFlyoutWindow();
            }
            else
            {
                try
                {
                    _trayFlyoutWindow?.ForceClose();
                    _trayFlyoutWindow = null;
                }
                catch { }
            }
        }

        private void OnTrayIconLeftClick()
        {
            if (SettingsService.IsTrayFlyoutEnabled())
            {
                _trayFlyoutWindow ??= new TrayFlyoutWindow();
                _trayFlyoutWindow.ToggleFlyout();
                return;
            }

            OpenMainWindow();
        }

        private void OpenMainWindow()
        {
            if (this.AppWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter presenter &&
                presenter.State == Microsoft.UI.Windowing.OverlappedPresenterState.Minimized)
            {
                presenter.Restore();
            }
            this.AppWindow.Show();
            this.Activate();
            RefreshActivePageIfStale();
        }

        private void OnGlobalHistoryInvalidated(object? sender, EventArgs e)
        {
            HomePage.InvalidateCache();
            ScrobblesPage.InvalidateCache();
        }

        private void MainWindow_Activated(object sender, WindowActivatedEventArgs args)
        {
            if (args.WindowActivationState != WindowActivationState.Deactivated)
            {
                RefreshActivePageIfStale();
            }
        }

        private void RefreshActivePageIfStale()
        {
            if (ContentFrame?.Content is HomePage homePage)
            {
                _ = homePage.RefreshIfStaleAsync();
            }
            else if (ContentFrame?.Content is ScrobblesPage scrobblesPage)
            {
                _ = scrobblesPage.RefreshIfStaleAsync();
            }
        }

        private nint WindowSubclassHandler(IntPtr hWnd, uint uMsg, nuint wParam, nint lParam, nuint uIdSubclass, nuint dwRefData)
        {
            if (uMsg == WM_GETMINMAXINFO)
            {
                var minMaxInfo = Marshal.PtrToStructure<MINMAXINFO>(lParam);
                double dpiScale = GetDpiForWindow(hWnd) / 96.0;
                minMaxInfo.ptMinTrackSize.X = (int)Math.Round(700 * dpiScale);
                minMaxInfo.ptMinTrackSize.Y = (int)Math.Round(500 * dpiScale);
                Marshal.StructureToPtr(minMaxInfo, lParam, false);
                return 0;
            }
            return DefSubclassProc(hWnd, uMsg, wParam, lParam);
        }

        private bool _isExiting = false;

        public void ShutdownApp()
        {
            if (_isExiting) return;
            _isExiting = true;

            try
            {
                if (_hWnd != IntPtr.Zero && _subclassProc != null)
                {
                    RemoveWindowSubclass(_hWnd, _subclassProc, 1);
                }
            }
            catch { }

            try
            {
                _trayFlyoutWindow?.ForceClose();
                _trayFlyoutWindow = null;
            }
            catch { }

            try
            {
                AppTrayIcon?.Dispose();
                AppTrayIcon = null;
            }
            catch { }

            try
            {
                Microsoft.Windows.AppNotifications.AppNotificationManager.Default.Unregister();
            }
            catch { }

            try
            {
                DiscordRpcService.Instance.Disconnect();
            }
            catch { }

            try
            {
                this.Close();
            }
            catch { }

            Application.Current.Exit();
        }

        #endregion

        private void ContentFrame_Navigated(object sender, Microsoft.UI.Xaml.Navigation.NavigationEventArgs e)
        {
            if (e.SourcePageType != null)
            {
                string? tag = e.SourcePageType.Name switch
                {
                    nameof(HomePage) => "HomePage",
                    nameof(ScrobblesPage) => "ScrobblesPage",
                    nameof(SettingsPage) => "SettingsPage",
                    nameof(AccountPage) => "AccountPage",
                    nameof(ContributePage) => "ContributePage",
                    nameof(AboutPage) => "AboutPage",
                    nameof(LicensesPage) => "AboutPage",
                    _ => null
                };

                if (tag != null)
                {
                    SetSelectedItemByTag(tag);
                }
            }
        }

        private void MainWindow_Closed(object sender, WindowEventArgs args)
        {
            if (_isExiting) return;

            if (!this.AppWindow.IsVisible)
            {
                ShutdownApp();
                return;
            }

            args.Handled = true;
            this.AppWindow.Hide();
        }

        private const string AppThemeKey = "AppThemeMode";

        private void LoadSavedTheme()
        {
            string? saved = SettingsService.GetSetting(AppThemeKey);
            ElementTheme theme = saved switch
            {
                "Light" => ElementTheme.Light,
                "Dark" => ElementTheme.Dark,
                _ => ElementTheme.Default
            };
            SetAppTheme(theme, save: false);
        }

        public void SetAppTheme(ElementTheme theme, bool save = true)
        {
            CurrentTheme = theme;
            if (this.Content is FrameworkElement root)
            {
                root.RequestedTheme = theme;
                root.ActualThemeChanged -= Root_ActualThemeChanged;
                root.ActualThemeChanged += Root_ActualThemeChanged;
            }

            _trayFlyoutWindow?.SyncTheme(theme);
            UpdateTitleBarTheme(theme);

            if (save)
            {
                SettingsService.SetSetting(AppThemeKey, theme.ToString());
            }
        }

        private void Root_ActualThemeChanged(FrameworkElement sender, object args)
        {
            UpdateTitleBarTheme(CurrentTheme);
        }

        private void UpdateTitleBarTheme(ElementTheme theme)
        {
            try
            {
                var titleBar = this.AppWindow?.TitleBar;
                if (titleBar == null) return;

                ElementTheme actualTheme = theme;
                if (actualTheme == ElementTheme.Default)
                {
                    if (this.Content is FrameworkElement root)
                    {
                        actualTheme = root.ActualTheme;
                    }
                    else
                    {
                        actualTheme = Application.Current.RequestedTheme == ApplicationTheme.Dark
                            ? ElementTheme.Dark
                            : ElementTheme.Light;
                    }
                }

                if (actualTheme == ElementTheme.Light)
                {
                    titleBar.ButtonForegroundColor = Microsoft.UI.Colors.Black;
                    titleBar.ButtonHoverForegroundColor = Microsoft.UI.Colors.Black;
                    titleBar.ButtonPressedForegroundColor = Microsoft.UI.Colors.Black;
                    titleBar.ButtonInactiveForegroundColor = Windows.UI.Color.FromArgb(255, 120, 120, 120);
                    titleBar.ButtonHoverBackgroundColor = Windows.UI.Color.FromArgb(20, 0, 0, 0);
                    titleBar.ButtonPressedBackgroundColor = Windows.UI.Color.FromArgb(30, 0, 0, 0);
                }
                else
                {
                    titleBar.ButtonForegroundColor = Microsoft.UI.Colors.White;
                    titleBar.ButtonHoverForegroundColor = Microsoft.UI.Colors.White;
                    titleBar.ButtonPressedForegroundColor = Microsoft.UI.Colors.White;
                    titleBar.ButtonInactiveForegroundColor = Windows.UI.Color.FromArgb(255, 150, 150, 150);
                    titleBar.ButtonHoverBackgroundColor = Windows.UI.Color.FromArgb(20, 255, 255, 255);
                    titleBar.ButtonPressedBackgroundColor = Windows.UI.Color.FromArgb(30, 255, 255, 255);
                }
            }
            catch
            {
            }
        }

        public void SetColorMode(bool isManual)
        {
            IsManualColor = isManual;
        }

        public void SetAccentColor(Windows.UI.Color color)
        {
            CurrentAccentColor = color;
            Windows.UI.Color light1 = LightenColor(color, 0.15f);
            Windows.UI.Color light2 = LightenColor(color, 0.30f);
            Windows.UI.Color light3 = LightenColor(color, 0.45f);
            Windows.UI.Color dark1 = DarkenColor(color, 0.15f);
            Windows.UI.Color dark2 = DarkenColor(color, 0.30f);
            Windows.UI.Color dark3 = DarkenColor(color, 0.45f);

            double luminance = (0.299 * color.R + 0.587 * color.G + 0.114 * color.B) / 255.0;
            Windows.UI.Color textOnAccentColor = luminance > 0.55 ? Microsoft.UI.Colors.Black : Microsoft.UI.Colors.White;

            UpdateResourceColor("SystemAccentColor", color);
            UpdateResourceColor("SystemAccentColorLight1", light1);
            UpdateResourceColor("SystemAccentColorLight2", light2);
            UpdateResourceColor("SystemAccentColorLight3", light3);
            UpdateResourceColor("SystemAccentColorDark1", dark1);
            UpdateResourceColor("SystemAccentColorDark2", dark2);
            UpdateResourceColor("SystemAccentColorDark3", dark3);
            UpdateResourceColor("TextOnAccentFillColorPrimary", textOnAccentColor);

            UpdateResourceBrush("AccentFillColorDefaultBrush", color);
            UpdateResourceBrush("AccentFillColorSecondaryBrush", light1);
            UpdateResourceBrush("AccentFillColorTertiaryBrush", light2);
            UpdateResourceBrush("AccentTextFillColorPrimaryBrush", color);
            UpdateResourceBrush("TextOnAccentFillColorPrimaryBrush", textOnAccentColor);
            UpdateResourceBrush("ToggleSwitchFillOn", color);
            UpdateResourceBrush("ToggleSwitchFillOnPointerOver", light1);
            UpdateResourceBrush("ToggleSwitchFillOnPressed", dark1);

            if (this.Content is FrameworkElement root)
            {
                root.Resources["SystemAccentColor"] = color;
                root.Resources["AccentFillColorDefaultBrush"] = Application.Current.Resources["AccentFillColorDefaultBrush"];
                root.Resources["AccentFillColorSecondaryBrush"] = Application.Current.Resources["AccentFillColorSecondaryBrush"];
                root.Resources["AccentFillColorTertiaryBrush"] = Application.Current.Resources["AccentFillColorTertiaryBrush"];
                root.Resources["TextOnAccentFillColorPrimaryBrush"] = Application.Current.Resources["TextOnAccentFillColorPrimaryBrush"];

                var current = root.RequestedTheme;
                root.RequestedTheme = ElementTheme.Default;
                root.RequestedTheme = current;
            }
        }

        private static void UpdateResourceColor(string key, Windows.UI.Color color)
        {
            Application.Current.Resources[key] = color;
        }

        private static void UpdateResourceBrush(string key, Windows.UI.Color color)
        {
            if (Application.Current.Resources[key] is SolidColorBrush brush)
            {
                brush.Color = color;
            }
            else
            {
                Application.Current.Resources[key] = new SolidColorBrush(color);
            }
        }

        private static Windows.UI.Color LightenColor(Windows.UI.Color color, float factor)
        {
            byte r = (byte)Math.Min(255, color.R + (255 - color.R) * factor);
            byte g = (byte)Math.Min(255, color.G + (255 - color.G) * factor);
            byte b = (byte)Math.Min(255, color.B + (255 - color.B) * factor);
            return Windows.UI.Color.FromArgb(color.A, r, g, b);
        }

        private static Windows.UI.Color DarkenColor(Windows.UI.Color color, float factor)
        {
            byte r = (byte)Math.Max(0, color.R * (1 - factor));
            byte g = (byte)Math.Max(0, color.G * (1 - factor));
            byte b = (byte)Math.Max(0, color.B * (1 - factor));
            return Windows.UI.Color.FromArgb(color.A, r, g, b);
        }

        public void UpdateNavigationState(bool isLoggedIn)
        {
            foreach (var item in NavView.MenuItems)
            {
                if (item is NavigationViewItem navItem)
                {
                    string tag = navItem.Tag?.ToString() ?? "";
                    if (tag != "AccountPage")
                    {
                        navItem.IsEnabled = isLoggedIn;
                    }
                }
            }

            foreach (var item in NavView.FooterMenuItems)
            {
                if (item is NavigationViewItem navItem)
                {
                    string tag = navItem.Tag?.ToString() ?? "";
                    if (tag != "AboutPage" && tag != "ContributePage")
                    {
                        navItem.IsEnabled = isLoggedIn;
                    }
                }
            }
        }

        private void NavView_Loaded(object sender, RoutedEventArgs e)
        {
            var lastFmService = new LastFmService();
            var listenBrainzProvider = new ListenBrainzProvider();
            var libreFmService = new LibreFmService();
            bool isLoggedIn = listenBrainzProvider.IsLoggedIn() || lastFmService.IsLoggedIn() || libreFmService.IsLoggedIn();
            UpdateNavigationState(isLoggedIn);

            ScrobblerBackgroundService.Instance.Start();
            OfflineCacheWorker.Instance.Start();

            void HandleSessionInvalidated()
            {
                this.DispatcherQueue.TryEnqueue(() =>
                {
                    bool anyLoggedIn = listenBrainzProvider.IsLoggedIn() || lastFmService.IsLoggedIn() || libreFmService.IsLoggedIn();
                    UpdateNavigationState(anyLoggedIn);
                    if (!anyLoggedIn)
                    {
                        ContentFrame.Navigate(typeof(AccountPage));
                        SetSelectedItemByTag("AccountPage");
                    }
                });
            }

            LastFmService.SessionInvalidated += (s, args) => HandleSessionInvalidated();
            ListenBrainzProvider.SessionInvalidated += (s, args) => HandleSessionInvalidated();
            LibreFmService.SessionInvalidated += (s, args) => HandleSessionInvalidated();

            UpdateService.Instance.UpdateStatusChanged += (s, e) =>
            {
                this.DispatcherQueue.TryEnqueue(UpdateStatusUi);
            };
            UpdateStatusUi();
            _ = UpdateService.Instance.CheckForUpdatesAsync();

            if (!isLoggedIn)
            {
                ContentFrame.Navigate(typeof(AccountPage));
                SetSelectedItemByTag("AccountPage");
            }
            else
            {
                ContentFrame.Navigate(typeof(HomePage));
                SetSelectedItemByTag("HomePage");
            }

            if (FeatureBadgeService.HasUnseenSettingsFeatures())
            {
                SettingsNavInfoBadge.Visibility = Visibility.Visible;
            }
        }

        public void UpdateSettingsBadge()
        {
            if (SettingsNavInfoBadge != null)
            {
                SettingsNavInfoBadge.Visibility = FeatureBadgeService.HasUnseenSettingsFeatures()
                    ? Visibility.Visible
                    : Visibility.Collapsed;
            }
        }

        public void HideSettingsBadge()
        {
            if (SettingsNavInfoBadge != null)
            {
                SettingsNavInfoBadge.Visibility = Visibility.Collapsed;
            }
        }

        public void NavigateToHome()
        {
            ContentFrame.Navigate(typeof(HomePage));
            SetSelectedItemByTag("HomePage");
        }

        public void NavigateToSourceSettings()
        {
            ContentFrame.Navigate(typeof(SettingsPage), "ExpandSourceFiltering");
            SetSelectedItemByTag("SettingsPage");
        }

        public void NavigateToSettings()
        {
            if (this.AppWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter presenter &&
                presenter.State == Microsoft.UI.Windowing.OverlappedPresenterState.Minimized)
            {
                presenter.Restore();
            }

            this.AppWindow.Show();
            this.Activate();

            if (ContentFrame.CurrentSourcePageType != typeof(SettingsPage))
            {
                ContentFrame.Navigate(typeof(SettingsPage));
            }
            SetSelectedItemByTag("SettingsPage");
        }

        private void SetSelectedItemByTag(string tag)
        {
            foreach (var item in NavView.MenuItems)
            {
                if (item is NavigationViewItem navItem && navItem.Tag?.ToString() == tag)
                {
                    NavView.SelectedItem = navItem;
                    return;
                }
            }

            foreach (var item in NavView.FooterMenuItems)
            {
                if (item is NavigationViewItem navItem && navItem.Tag?.ToString() == tag)
                {
                    NavView.SelectedItem = navItem;
                    return;
                }
            }
        }

        private async void StatusButton_Click(object sender, RoutedEventArgs e)
        {
            if (UpdateService.Instance.IsUpdateAvailable)
            {
                await ShowUpdateDialogAsync();
                return;
            }

            if (ContentFrame.CurrentSourcePageType != typeof(AboutPage))
            {
                ContentFrame.Navigate(typeof(AboutPage));
            }
            SetSelectedItemByTag("AboutPage");
        }

        private bool _isUpdateDialogOpen;

        public async Task ShowUpdateDialogAsync()
        {
            if (_isUpdateDialogOpen || this.Content is not FrameworkElement root || root.XamlRoot == null) return;
            if (!UpdateService.Instance.IsUpdateAvailable) return;

            _isUpdateDialogOpen = true;
            try
            {
                var channel = AppInfoService.IsPackaged
                    ? InstallChannel.MicrosoftStore
                    : UpdateService.Instance.DetectedChannel;
                string latest = UpdateService.Instance.LatestVersion;

                var panel = new StackPanel { Spacing = 12, MaxWidth = 440 };

                string channelLabel = channel switch
                {
                    InstallChannel.MicrosoftStore => "Microsoft Store",
                    InstallChannel.WinGet => "WinGet",
                    _ => LocalizationService.GetString("Update_ChannelStandalone")
                };

                panel.Children.Add(new TextBlock
                {
                    Text = LocalizationService.Format("Update_AvailableMessage", latest, channelLabel),
                    Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"],
                    TextWrapping = TextWrapping.Wrap
                });

                string description = channel switch
                {
                    InstallChannel.MicrosoftStore => LocalizationService.GetString("Update_DescriptionStore"),
                    InstallChannel.WinGet => LocalizationService.GetString("Update_DescriptionWinGet"),
                    _ => LocalizationService.GetString("Update_DescriptionStandalone")
                };

                panel.Children.Add(new TextBlock
                {
                    Text = description,
                    Style = (Style)Application.Current.Resources["BodyTextBlockStyle"],
                    Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
                    TextWrapping = TextWrapping.Wrap
                });

                var statusText = new TextBlock
                {
                    Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
                    Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
                    TextWrapping = TextWrapping.Wrap,
                    Visibility = Visibility.Collapsed
                };

                var progressBar = new ProgressBar
                {
                    Minimum = 0,
                    Maximum = 100,
                    Value = 0,
                    Visibility = Visibility.Collapsed
                };

                panel.Children.Add(progressBar);
                panel.Children.Add(statusText);

                string primaryText = channel switch
                {
                    InstallChannel.MicrosoftStore => LocalizationService.GetString("Update_OpenStore"),
                    InstallChannel.WinGet => LocalizationService.GetString("Update_ViaWinGet"),
                    _ => !string.IsNullOrEmpty(UpdateService.Instance.InstallerDownloadUrl)
                        ? LocalizationService.GetString("Update_DownloadInstall")
                        : LocalizationService.GetString("Update_OpenReleases")
                };

                using var cts = new System.Threading.CancellationTokenSource();

                var dialog = new ContentDialog
                {
                    Title = LocalizationService.GetString("Update_Title"),
                    Content = panel,
                    PrimaryButtonText = primaryText,
                    CloseButtonText = LocalizationService.GetString("Update_Later"),
                    DefaultButton = ContentDialogButton.Primary,
                    XamlRoot = root.XamlRoot
                };

                dialog.CloseButtonClick += (s, args) =>
                {
                    cts.Cancel();
                };

                dialog.PrimaryButtonClick += async (s, args) =>
                {
                    var deferral = args.GetDeferral();
                    try
                    {
                        if (channel == InstallChannel.MicrosoftStore)
                        {
                            await Windows.System.Launcher.LaunchUriAsync(new Uri(UpdateService.StoreProductUrl));
                            return;
                        }

                        if (channel == InstallChannel.WinGet)
                        {
                            if (UpdateService.Instance.LaunchWinGetUpgrade())
                            {
                                ForceExitForUpdate();
                                return;
                            }

                            args.Cancel = true;
                            statusText.Text = LocalizationService.GetString("Update_WinGetFailed");
                            statusText.Visibility = Visibility.Visible;
                            await Windows.System.Launcher.LaunchUriAsync(new Uri(UpdateService.DefaultReleasesUrl));
                            return;
                        }

                        if (string.IsNullOrEmpty(UpdateService.Instance.InstallerDownloadUrl))
                        {
                            await Windows.System.Launcher.LaunchUriAsync(new Uri(UpdateService.DefaultReleasesUrl));
                            return;
                        }

                        dialog.IsPrimaryButtonEnabled = false;
                        progressBar.Visibility = Visibility.Visible;
                        progressBar.IsIndeterminate = false;
                        statusText.Text = LocalizationService.GetString("Update_Downloading");
                        statusText.Visibility = Visibility.Visible;

                        var progress = new Progress<double>(pct =>
                        {
                            this.DispatcherQueue.TryEnqueue(() =>
                            {
                                progressBar.Value = pct;
                                statusText.Text = LocalizationService.Format("Update_DownloadingPercent", pct.ToString("F0"));
                            });
                        });

                        string? installerPath = await UpdateService.Instance.DownloadStandaloneInstallerAsync(progress, cts.Token);
                        if (!string.IsNullOrEmpty(installerPath) && File.Exists(installerPath))
                        {
                            statusText.Text = LocalizationService.GetString("Update_LaunchingInstaller");
                            if (UpdateService.Instance.LaunchStandaloneInstaller(installerPath))
                            {
                                ForceExitForUpdate();
                                return;
                            }
                        }

                        args.Cancel = true;
                        dialog.IsPrimaryButtonEnabled = true;
                        progressBar.Visibility = Visibility.Collapsed;
                        statusText.Text = LocalizationService.GetString("Update_DownloadFailed");
                    }
                    catch (OperationCanceledException)
                    {
                    }
                    catch (Exception ex)
                    {
                        LogService.LogError("[UpdateDialog] Update flow failed", ex);
                        args.Cancel = true;
                        dialog.IsPrimaryButtonEnabled = true;
                        progressBar.Visibility = Visibility.Collapsed;
                        statusText.Text = LocalizationService.Format("Update_Failed", ex.Message);
                        statusText.Visibility = Visibility.Visible;
                    }
                    finally
                    {
                        deferral.Complete();
                    }
                };

                await dialog.ShowAsync();
            }
            finally
            {
                _isUpdateDialogOpen = false;
            }
        }

        private void ForceExitForUpdate()
        {
            try
            {
                AppTrayIcon?.Dispose();
            }
            catch { }

            Environment.Exit(0);
        }

        private void UpdateStatusUi()
        {
            if (UpdateService.Instance.IsUpdateAvailable)
            {
                StatusIcon.Symbol = FluentIcons.Common.Symbol.ArrowSync;
                StatusIcon.Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["AccentTextFillColorPrimaryBrush"];
                ToolTipService.SetToolTip(StatusButton, LocalizationService.Format("Update_StatusTooltip", UpdateService.Instance.LatestVersion));
                StatusButton.Visibility = Visibility.Visible;
            }
            else
            {
                StatusButton.Visibility = Visibility.Collapsed;
            }
        }

        private void NavView_ItemInvoked(NavigationView sender, NavigationViewItemInvokedEventArgs args)
        {
            if (args.InvokedItemContainer is NavigationViewItem item && item.IsEnabled)
            {
                Type? pageType = item.Tag?.ToString() switch
                {
                    "HomePage" => typeof(HomePage),
                    "ScrobblesPage" => typeof(ScrobblesPage),
                    "SettingsPage" => typeof(SettingsPage),
                    "AccountPage" => typeof(AccountPage),
                    "ContributePage" => typeof(ContributePage),
                    "AboutPage" => typeof(AboutPage),
                    _ => null
                };

                if (pageType != null && ContentFrame.CurrentSourcePageType != pageType)
                {
                    ContentFrame.Navigate(pageType);
                }
            }
        }
    }
}
