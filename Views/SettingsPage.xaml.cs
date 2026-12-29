using System;
using System.Diagnostics;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using FluentScrobbler.Models;
using FluentScrobbler.Services;

namespace FluentScrobbler.Views
{
    public sealed partial class SettingsPage : Page
    {
        private bool isSourceFilteringExpanded = false;
        private bool isBlockedItemsExpanded = false;
        private bool isEditRulesExpanded = false;
        private bool isDiscordPresenceExpanded = false;
        private DispatcherTimer? _discordSyncTimer;

        public SettingsPage()
        {
            this.InitializeComponent();
            this.Loaded += SettingsPage_Loaded;
            this.Unloaded += SettingsPage_Unloaded;
        }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            if (e.Parameter is string param && param == "ExpandSourceFiltering")
            {
                isSourceFilteringExpanded = true;
            }
        }

        private void SettingsPage_Loaded(object sender, RoutedEventArgs e)
        {
            if (isSourceFilteringExpanded)
            {
                SourceFilteringAccordion.Visibility = Visibility.Visible;
                SourceFilteringChevron.Symbol = FluentIcons.Common.Symbol.ChevronDown;
            }

            ThemeModeComboBox.SelectionChanged -= ThemeMode_SelectionChanged;
            LanguageComboBox.SelectionChanged -= LanguageComboBox_SelectionChanged;

            if (MainWindow.Current != null)
            {
                ThemeModeComboBox.SelectedIndex = MainWindow.Current.CurrentTheme switch
                {
                    ElementTheme.Light => 0,
                    ElementTheme.Dark => 1,
                    ElementTheme.Default => 2,
                    _ => 2
                };
            }

            ThemeModeComboBox.SelectionChanged += ThemeMode_SelectionChanged;

            string savedLanguage = LocalizationService.GetSavedLanguage();
            LanguageComboBox.SelectionChanged -= LanguageComboBox_SelectionChanged;
            LanguageComboBox.SelectedIndex = savedLanguage switch
            {
                "en-US" => 1,
                "pt-BR" => 2,
                "zh-CN" => 3,
                _ => 0
            };
            LanguageComboBox.SelectionChanged += LanguageComboBox_SelectionChanged;

            var mediaService = new WindowsMediaService();
            bool isSendNowPlaying = mediaService.IsSendNowPlayingEnabled();
            SendNowPlayingToggle.Toggled -= SendNowPlayingToggle_Toggled;
            SendNowPlayingToggle.IsOn = isSendNowPlaying;
            SendNowPlayingStatusText.Text = GetToggleStatusText(isSendNowPlaying);
            SendNowPlayingToggle.Toggled += SendNowPlayingToggle_Toggled;

            int scrobbleDelayPercentage = mediaService.GetScrobblePercentageThreshold();
            ScrobbleDelaySlider.ValueChanged -= ScrobbleDelaySlider_ValueChanged;
            ScrobbleDelaySlider.Value = scrobbleDelayPercentage;
            ScrobbleDelayValueText.Text = $"{scrobbleDelayPercentage}%";
            ScrobbleDelaySlider.ValueChanged += ScrobbleDelaySlider_ValueChanged;

            int maxWaitTime = mediaService.GetMaximumTimeThresholdSeconds();
            MaxWaitTimeSlider.ValueChanged -= MaxWaitTimeSlider_ValueChanged;
            MaxWaitTimeSlider.Value = maxWaitTime;
            MaxWaitTimeValueText.Text = FormatSecondsToMmSs(maxWaitTime);
            bool showMaxWaitWarning = maxWaitTime < 60;
            MaxWaitTimeWarningInfoBar.IsOpen = showMaxWaitWarning;
            MaxWaitTimeWarningInfoBar.Visibility = showMaxWaitWarning ? Visibility.Visible : Visibility.Collapsed;
            MaxWaitTimeSlider.ValueChanged += MaxWaitTimeSlider_ValueChanged;

            bool isPrimaryArtistOnly = mediaService.IsPrimaryArtistOnlyEnabled();
            UsePrimaryArtistOnlyToggle.Toggled -= UsePrimaryArtistOnlyToggle_Toggled;
            UsePrimaryArtistOnlyToggle.IsOn = isPrimaryArtistOnly;
            UsePrimaryArtistOnlyStatusText.Text = GetToggleStatusText(isPrimaryArtistOnly);
            UsePrimaryArtistOnlyToggle.Toggled += UsePrimaryArtistOnlyToggle_Toggled;

            bool isCleanTrackTitles = mediaService.IsCleanTrackTitlesEnabled();
            CleanTrackTitlesToggle.Toggled -= CleanTrackTitlesToggle_Toggled;
            CleanTrackTitlesToggle.IsOn = isCleanTrackTitles;
            CleanTrackTitlesStatusText.Text = GetToggleStatusText(isCleanTrackTitles);
            CleanTrackTitlesToggle.Toggled += CleanTrackTitlesToggle_Toggled;

            CleanTrackTitlesInfoBadge.Visibility = FeatureBadgeService.IsFeatureNew("CleanTrackTitles")
                ? Visibility.Visible
                : Visibility.Collapsed;

            bool isStartupEnabled = StartupService.IsStartupEnabled();
            StartOnStartupToggle.Toggled -= StartOnStartupToggle_Toggled;
            StartOnStartupToggle.IsOn = isStartupEnabled;
            StartOnStartupStatusText.Text = GetToggleStatusText(isStartupEnabled);
            StartOnStartupToggle.Toggled += StartOnStartupToggle_Toggled;

            bool isStartMinimized = StartupService.IsStartMinimizedToTrayEnabled();
            StartMinimizedToTrayToggle.Toggled -= StartMinimizedToTrayToggle_Toggled;
            StartMinimizedToTrayToggle.IsOn = isStartMinimized;
            StartMinimizedToTrayStatusText.Text = GetToggleStatusText(isStartMinimized);
            StartMinimizedToTrayToggle.Toggled += StartMinimizedToTrayToggle_Toggled;

            bool isTrayFlyoutEnabled = SettingsService.IsTrayFlyoutEnabled();
            TrayFlyoutToggle.Toggled -= TrayFlyoutToggle_Toggled;
            TrayFlyoutToggle.IsOn = isTrayFlyoutEnabled;
            TrayFlyoutStatusText.Text = GetToggleStatusText(isTrayFlyoutEnabled);
            TrayFlyoutToggle.Toggled += TrayFlyoutToggle_Toggled;

            TrayFlyoutNewBadge.Visibility = FeatureBadgeService.IsFeatureNew("TrayQuickFlyout")
                ? Visibility.Visible
                : Visibility.Collapsed;

            bool isDiscordEnabled = SettingsService.GetSetting("DiscordRichPresence") == "true";
            DiscordPresenceToggle.Toggled -= DiscordPresenceToggle_Toggled;
            DiscordPresenceToggle.IsOn = isDiscordEnabled;
            DiscordPresenceStatusText.Text = GetToggleStatusText(isDiscordEnabled);
            DiscordPresenceToggle.Toggled += DiscordPresenceToggle_Toggled;

            DiscordPresenceInfoBadge.Visibility = FeatureBadgeService.IsFeatureNew("DiscordRichPresence")
                ? Visibility.Visible
                : Visibility.Collapsed;

            LoadDiscordAdvancedSettings();

            bool isLegacyPlayersEnabled = SettingsService.IsLegacyPlayersEnabled();
            LegacyPlayersToggle.Toggled -= LegacyPlayersToggle_Toggled;
            LegacyPlayersToggle.IsOn = isLegacyPlayersEnabled;
            LegacyPlayersStatusText.Text = GetToggleStatusText(isLegacyPlayersEnabled);
            LegacyPlayersToggle.Toggled += LegacyPlayersToggle_Toggled;

            LegacyPlayersInfoBadge.Visibility = FeatureBadgeService.IsFeatureNew("LegacyPlayersSupport")
                ? Visibility.Visible
                : Visibility.Collapsed;

            ScrobblerBackgroundService.Instance.NewSourceDetected += OnNewSourceDetected;
            BlockedRulesService.Instance.BlockedRulesChanged += OnBlockedRulesChanged;
            TrackEditRulesService.Instance.TrackEditRulesChanged += OnTrackEditRulesChanged;

            LoadSourceApplications();
            LoadBlockedItems();
            LoadEditRules();
        }

        private void SettingsPage_Unloaded(object sender, RoutedEventArgs e)
        {
            FeatureBadgeService.MarkFeatureAsSeen("CleanTrackTitles");
            FeatureBadgeService.MarkFeatureAsSeen("DiscordRichPresence");
            FeatureBadgeService.MarkFeatureAsSeen("LegacyPlayersSupport");
            FeatureBadgeService.MarkFeatureAsSeen("TrayQuickFlyout");
            MainWindow.Current?.UpdateSettingsBadge();

            ScrobblerBackgroundService.Instance.NewSourceDetected -= OnNewSourceDetected;
            BlockedRulesService.Instance.BlockedRulesChanged -= OnBlockedRulesChanged;
            TrackEditRulesService.Instance.TrackEditRulesChanged -= OnTrackEditRulesChanged;

            ThemeModeComboBox.SelectionChanged -= ThemeMode_SelectionChanged;
            LanguageComboBox.SelectionChanged -= LanguageComboBox_SelectionChanged;
            SendNowPlayingToggle.Toggled -= SendNowPlayingToggle_Toggled;
            ScrobbleDelaySlider.ValueChanged -= ScrobbleDelaySlider_ValueChanged;
            MaxWaitTimeSlider.ValueChanged -= MaxWaitTimeSlider_ValueChanged;
            UsePrimaryArtistOnlyToggle.Toggled -= UsePrimaryArtistOnlyToggle_Toggled;
            CleanTrackTitlesToggle.Toggled -= CleanTrackTitlesToggle_Toggled;
            StartOnStartupToggle.Toggled -= StartOnStartupToggle_Toggled;
            StartMinimizedToTrayToggle.Toggled -= StartMinimizedToTrayToggle_Toggled;
            TrayFlyoutToggle.Toggled -= TrayFlyoutToggle_Toggled;
            DiscordPresenceToggle.Toggled -= DiscordPresenceToggle_Toggled;
            DetachDiscordAdvancedHandlers();
            StopDiscordSyncTimer();
            LegacyPlayersToggle.Toggled -= LegacyPlayersToggle_Toggled;
        }

        private void OnNewSourceDetected(object? sender, string appName)
        {
            this.DispatcherQueue?.TryEnqueue(() =>
            {
                LoadSourceApplications();
            });
        }

        private void BlockedItemsHeader_PointerPressed(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
        {
            isBlockedItemsExpanded = !isBlockedItemsExpanded;
            BlockedItemsAccordion.Visibility = isBlockedItemsExpanded ? Visibility.Visible : Visibility.Collapsed;
            BlockedItemsChevron.Symbol = isBlockedItemsExpanded ? FluentIcons.Common.Symbol.ChevronDown : FluentIcons.Common.Symbol.ChevronRight;
        }

        private void EditRulesHeader_PointerPressed(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
        {
            isEditRulesExpanded = !isEditRulesExpanded;
            EditRulesAccordion.Visibility = isEditRulesExpanded ? Visibility.Visible : Visibility.Collapsed;
            EditRulesChevron.Symbol = isEditRulesExpanded ? FluentIcons.Common.Symbol.ChevronDown : FluentIcons.Common.Symbol.ChevronRight;
        }

        private void OnTrackEditRulesChanged(object? sender, EventArgs e)
        {
            this.DispatcherQueue?.TryEnqueue(LoadEditRules);
        }

        private void LoadEditRules()
        {
            try
            {
                if (EditRulesStackPanel == null) return;
                EditRulesStackPanel.Children.Clear();

                var rules = TrackEditRulesService.Instance.GetRules();
                if (rules.Count == 0)
                {
                    EditRulesStackPanel.Children.Add(new TextBlock
                    {
                        Text = LocalizationService.GetString("Settings_EditRulesEmpty"),
                        Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
                        Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"]
                    });
                    return;
                }

                foreach (var rule in rules)
                {
                    var rowGrid = new Grid
                    {
                        HorizontalAlignment = HorizontalAlignment.Stretch,
                        VerticalAlignment = VerticalAlignment.Center
                    };
                    rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                    var icon = new FluentIcons.WinUI.SymbolIcon
                    {
                        Symbol = FluentIcons.Common.Symbol.Edit,
                        FontSize = 16,
                        Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
                        VerticalAlignment = VerticalAlignment.Center,
                        Margin = new Thickness(0, 0, 12, 0)
                    };
                    Grid.SetColumn(icon, 0);
                    rowGrid.Children.Add(icon);

                    var textStack = new StackPanel
                    {
                        VerticalAlignment = VerticalAlignment.Center,
                        Spacing = 2
                    };

                    string originalLabel = string.IsNullOrWhiteSpace(rule.OriginalArtist)
                        ? rule.OriginalTrack
                        : $"{rule.OriginalArtist} - {rule.OriginalTrack}";
                    string editedLabel = string.IsNullOrWhiteSpace(rule.Artist)
                        ? rule.Track
                        : $"{rule.Artist} - {rule.Track}";

                    textStack.Children.Add(new TextBlock
                    {
                        Text = originalLabel,
                        Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"],
                        TextTrimming = TextTrimming.CharacterEllipsis
                    });

                    textStack.Children.Add(new TextBlock
                    {
                        Text = string.IsNullOrWhiteSpace(rule.Album)
                            ? $"→ {editedLabel}"
                            : $"→ {editedLabel} ({rule.Album})",
                        Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
                        Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
                        TextTrimming = TextTrimming.CharacterEllipsis
                    });

                    Grid.SetColumn(textStack, 1);
                    rowGrid.Children.Add(textStack);

                    var removeButton = new Button
                    {
                        Style = Application.Current.Resources.TryGetValue("SubtleButtonStyle", out var subtleStyle) ? (Style)subtleStyle : null,
                        Padding = new Thickness(8),
                        VerticalAlignment = VerticalAlignment.Center,
                        HorizontalAlignment = HorizontalAlignment.Right,
                        Content = new FluentIcons.WinUI.SymbolIcon { Symbol = FluentIcons.Common.Symbol.Dismiss, FontSize = 14 },
                        Tag = rule.Id
                    };
                    ToolTipService.SetToolTip(removeButton, LocalizationService.GetString("Common_Remove"));
                    removeButton.Click += (s, ev) =>
                    {
                        if (s is Button b && b.Tag is string ruleId)
                        {
                            TrackEditRulesService.Instance.RemoveRule(ruleId);
                        }
                    };

                    Grid.SetColumn(removeButton, 2);
                    rowGrid.Children.Add(removeButton);

                    EditRulesStackPanel.Children.Add(rowGrid);
                }
            }
            catch
            {
            }
        }

        private void DiscordPresenceHeader_PointerPressed(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
        {
            isDiscordPresenceExpanded = !isDiscordPresenceExpanded;
            DiscordPresenceAccordion.Visibility = isDiscordPresenceExpanded ? Visibility.Visible : Visibility.Collapsed;
            DiscordPresenceChevron.Symbol = isDiscordPresenceExpanded ? FluentIcons.Common.Symbol.ChevronDown : FluentIcons.Common.Symbol.ChevronRight;
        }

        private void OnBlockedRulesChanged(object? sender, EventArgs e)
        {
            this.DispatcherQueue?.TryEnqueue(LoadBlockedItems);
        }

        private void LoadBlockedItems()
        {
            try
            {
                if (BlockedItemsStackPanel == null) return;
                BlockedItemsStackPanel.Children.Clear();

                var rules = BlockedRulesService.Instance.GetRules();
                if (rules == null || rules.Count == 0)
                {
                    var emptyText = new TextBlock
                    {
                        Text = LocalizationService.GetString("Settings_BlockedEmpty"),
                        Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
                        Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"]
                    };
                    BlockedItemsStackPanel.Children.Add(emptyText);
                    return;
                }

                foreach (var rule in rules)
                {
                    var rowGrid = new Grid
                    {
                        HorizontalAlignment = HorizontalAlignment.Stretch,
                        VerticalAlignment = VerticalAlignment.Center
                    };
                    rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                    var icon = new FluentIcons.WinUI.SymbolIcon
                    {
                        Symbol = rule.Target == BlockedRuleTarget.Track ? FluentIcons.Common.Symbol.MusicNote1 : FluentIcons.Common.Symbol.Person,
                        FontSize = 16,
                        Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
                        VerticalAlignment = VerticalAlignment.Center,
                        Margin = new Thickness(0, 0, 12, 0)
                    };
                    Grid.SetColumn(icon, 0);
                    rowGrid.Children.Add(icon);

                    var textStack = new StackPanel
                    {
                        VerticalAlignment = VerticalAlignment.Center,
                        Spacing = 2
                    };

                    var nameText = new TextBlock
                    {
                        Text = rule.Pattern,
                        Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"]
                    };
                    textStack.Children.Add(nameText);

                    var typeText = new TextBlock
                    {
                        Text = rule.Target == BlockedRuleTarget.Track
                            ? LocalizationService.GetString("Settings_RuleTrack")
                            : LocalizationService.GetString("Settings_RuleArtist"),
                        Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
                        Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"]
                    };
                    textStack.Children.Add(typeText);

                    Grid.SetColumn(textStack, 1);
                    rowGrid.Children.Add(textStack);

                    var removeIcon = new FluentIcons.WinUI.SymbolIcon
                    {
                        Symbol = FluentIcons.Common.Symbol.Dismiss,
                        FontSize = 14
                    };

                    var removeButton = new Button
                    {
                        Style = Application.Current.Resources.TryGetValue("SubtleButtonStyle", out var subtleStyle) ? (Style)subtleStyle : null,
                        Padding = new Thickness(8),
                        VerticalAlignment = VerticalAlignment.Center,
                        HorizontalAlignment = HorizontalAlignment.Right,
                        Content = removeIcon,
                        Tag = rule.Id
                    };
                    ToolTipService.SetToolTip(removeButton, LocalizationService.GetString("Settings_UnblockTooltip"));
                    removeButton.Click += (s, ev) =>
                    {
                        if (s is Button b && b.Tag is string ruleId)
                        {
                            BlockedRulesService.Instance.RemoveRule(ruleId);
                        }
                    };

                    Grid.SetColumn(removeButton, 2);
                    rowGrid.Children.Add(removeButton);

                    BlockedItemsStackPanel.Children.Add(rowGrid);
                }
            }
            catch
            {
            }
        }

        private void SourceFilteringHeader_PointerPressed(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
        {
            isSourceFilteringExpanded = !isSourceFilteringExpanded;
            SourceFilteringAccordion.Visibility = isSourceFilteringExpanded ? Visibility.Visible : Visibility.Collapsed;
            SourceFilteringChevron.Symbol = isSourceFilteringExpanded ? FluentIcons.Common.Symbol.ChevronDown : FluentIcons.Common.Symbol.ChevronRight;
        }

        private async void LoadSourceApplications()
        {
            try
            {
                var mediaService = new WindowsMediaService();
                var sources = await mediaService.GetDetectedSourcesAsync();

                if (SourceAppsStackPanel == null) return;
                SourceAppsStackPanel.Children.Clear();

                if (sources == null || sources.Count == 0)
                {
                    var emptyText = new TextBlock
                    {
                        Text = LocalizationService.GetString("Settings_SourcesEmpty"),
                        Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"]
                    };
                    SourceAppsStackPanel.Children.Add(emptyText);
                    return;
                }

                foreach (var app in sources)
                {
                    var textStack = new StackPanel
                    {
                        VerticalAlignment = VerticalAlignment.Center,
                        Spacing = 2,
                        Margin = new Thickness(4, 0, 0, 0)
                    };

                    var nameText = new TextBlock
                    {
                        Text = app.DisplayName,
                        Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"]
                    };
                    textStack.Children.Add(nameText);

                    var packageText = new TextBlock
                    {
                        Text = app.AppId,
                        Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"]
                    };
                    textStack.Children.Add(packageText);

                    var check = new CheckBox
                    {
                        IsChecked = app.IsAllowed,
                        Content = textStack,
                        VerticalAlignment = VerticalAlignment.Center,
                        HorizontalAlignment = HorizontalAlignment.Left,
                        Tag = app.AppId
                    };
                    check.Checked += SourceApp_CheckChanged;
                    check.Unchecked += SourceApp_CheckChanged;

                    var removeIcon = new FluentIcons.WinUI.SymbolIcon
                    {
                        Symbol = FluentIcons.Common.Symbol.Dismiss,
                        FontSize = 14
                    };

                    var removeButton = new Button
                    {
                        Style = Application.Current.Resources.TryGetValue("SubtleButtonStyle", out var subtleStyle) ? (Style)subtleStyle : null,
                        Padding = new Thickness(8),
                        VerticalAlignment = VerticalAlignment.Center,
                        HorizontalAlignment = HorizontalAlignment.Right,
                        Content = removeIcon,
                        Tag = app.AppId
                    };
                    ToolTipService.SetToolTip(removeButton, LocalizationService.GetString("Common_Remove"));
                    removeButton.Click += SourceApp_RemoveClicked;

                    var rowGrid = new Grid
                    {
                        HorizontalAlignment = HorizontalAlignment.Stretch,
                        VerticalAlignment = VerticalAlignment.Center
                    };
                    rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                    Grid.SetColumn(check, 0);
                    rowGrid.Children.Add(check);

                    Grid.SetColumn(removeButton, 1);
                    rowGrid.Children.Add(removeButton);

                    SourceAppsStackPanel.Children.Add(rowGrid);
                }
            }
            catch
            {
            }
        }

        private void SourceApp_RemoveClicked(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.Tag is string appId)
            {
                var mediaService = new WindowsMediaService();
                mediaService.RemoveKnownSource(appId);
                LoadSourceApplications();
            }
        }

        private void SourceApp_CheckChanged(object sender, RoutedEventArgs e)
        {
            if (sender is CheckBox check && check.Tag is string appId)
            {
                bool isChecked = check.IsChecked == true;
                var mediaService = new WindowsMediaService();
                mediaService.SetSourceAllowed(appId, isChecked);
            }
        }

        private static string GetToggleStatusText(bool isOn)
        {
            return LocalizationService.GetString(isOn ? "Common_On" : "Common_Off");
        }

        private void LanguageComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (LanguageComboBox?.SelectedItem is ComboBoxItem item && item.Tag is string langCode)
            {
                string previous = LocalizationService.GetSavedLanguage();
                if (!string.Equals(previous, langCode, StringComparison.OrdinalIgnoreCase))
                {
                    LocalizationService.SetLanguage(langCode);
                    LanguageRestartInfoBar.IsOpen = true;
                    LanguageRestartInfoBar.Visibility = Visibility.Visible;
                }
            }
        }

        private void ThemeMode_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (ThemeModeComboBox == null || MainWindow.Current == null) return;

            ElementTheme theme = ThemeModeComboBox.SelectedIndex switch
            {
                0 => ElementTheme.Light,
                1 => ElementTheme.Dark,
                2 => ElementTheme.Default,
                _ => ElementTheme.Default
            };

            MainWindow.Current.SetAppTheme(theme);
        }

        private void SendNowPlayingToggle_Toggled(object sender, RoutedEventArgs e)
        {
            if (SendNowPlayingStatusText != null && SendNowPlayingToggle != null)
            {
                bool isOn = SendNowPlayingToggle.IsOn;
                SendNowPlayingStatusText.Text = GetToggleStatusText(isOn);
                var mediaService = new WindowsMediaService();
                mediaService.SetSendNowPlayingEnabled(isOn);
            }
        }

        private void ScrobbleDelaySlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
        {
            int val = (int)Math.Round(e.NewValue);
            if (ScrobbleDelayValueText != null)
            {
                ScrobbleDelayValueText.Text = $"{val}%";
            }
            var mediaService = new WindowsMediaService();
            mediaService.SetScrobblePercentageThreshold(val);
        }

        private static string FormatSecondsToMmSs(int totalSeconds)
        {
            int m = totalSeconds / 60;
            int s = totalSeconds % 60;
            return $"{m:D2}:{s:D2}";
        }

        private void MaxWaitTimeSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
        {
            int val = (int)Math.Round(e.NewValue);
            if (MaxWaitTimeValueText != null)
            {
                MaxWaitTimeValueText.Text = FormatSecondsToMmSs(val);
            }
            if (MaxWaitTimeWarningInfoBar != null)
            {
                bool showWarning = val < 60;
                MaxWaitTimeWarningInfoBar.IsOpen = showWarning;
                MaxWaitTimeWarningInfoBar.Visibility = showWarning ? Visibility.Visible : Visibility.Collapsed;
            }
            var mediaService = new WindowsMediaService();
            mediaService.SetMaximumTimeThresholdSeconds(val);
        }

        private void UsePrimaryArtistOnlyToggle_Toggled(object sender, RoutedEventArgs e)
        {
            if (UsePrimaryArtistOnlyStatusText != null && UsePrimaryArtistOnlyToggle != null)
            {
                bool isOn = UsePrimaryArtistOnlyToggle.IsOn;
                UsePrimaryArtistOnlyStatusText.Text = GetToggleStatusText(isOn);
                var mediaService = new WindowsMediaService();
                mediaService.SetPrimaryArtistOnlyEnabled(isOn);
            }
        }

        private void CleanTrackTitlesToggle_Toggled(object sender, RoutedEventArgs e)
        {
            if (CleanTrackTitlesStatusText != null && CleanTrackTitlesToggle != null)
            {
                bool isOn = CleanTrackTitlesToggle.IsOn;
                CleanTrackTitlesStatusText.Text = GetToggleStatusText(isOn);
                var mediaService = new WindowsMediaService();
                mediaService.SetCleanTrackTitlesEnabled(isOn);
            }
        }

        private void StartOnStartupToggle_Toggled(object sender, RoutedEventArgs e)
        {
            if (StartOnStartupStatusText != null && StartOnStartupToggle != null)
            {
                bool isOn = StartOnStartupToggle.IsOn;
                StartOnStartupStatusText.Text = GetToggleStatusText(isOn);
                StartupService.SetStartup(isOn);
            }
        }

        private void StartMinimizedToTrayToggle_Toggled(object sender, RoutedEventArgs e)
        {
            if (StartMinimizedToTrayStatusText != null && StartMinimizedToTrayToggle != null)
            {
                bool isOn = StartMinimizedToTrayToggle.IsOn;
                StartMinimizedToTrayStatusText.Text = GetToggleStatusText(isOn);
                StartupService.SetStartMinimizedToTrayEnabled(isOn);
            }
        }

        private void TrayFlyoutToggle_Toggled(object sender, RoutedEventArgs e)
        {
            if (TrayFlyoutStatusText != null && TrayFlyoutToggle != null)
            {
                bool isOn = TrayFlyoutToggle.IsOn;
                TrayFlyoutStatusText.Text = GetToggleStatusText(isOn);
                SettingsService.SetTrayFlyoutEnabled(isOn);
            }
        }

        private async void DiscordPresenceToggle_Toggled(object sender, RoutedEventArgs e)
        {
            if (DiscordPresenceStatusText != null && DiscordPresenceToggle != null)
            {
                bool on = DiscordPresenceToggle.IsOn;
                DiscordPresenceStatusText.Text = GetToggleStatusText(on);
                SettingsService.SetSetting("DiscordRichPresence", on ? "true" : "false");
                LogService.LogInfo($"[Settings] DiscordPresenceToggle set to {on}");
                await ScrobblerBackgroundService.Instance.SyncDiscordPresenceAsync();
            }
        }

        private void LoadDiscordAdvancedSettings()
        {
            DetachDiscordAdvancedHandlers();

            DiscordDisplayTypeComboBox.SelectedIndex = DiscordRpcService.GetDisplayType() switch
            {
                DiscordRpcService.DisplayTypeDetails => 1,
                DiscordRpcService.DisplayTypeState => 2,
                _ => 0
            };

            DiscordLine1TextBox.Text = DiscordRpcService.GetLineTemplate(DiscordRpcService.Line1Key, DiscordRpcService.DefaultLine1);
            DiscordLine2TextBox.Text = DiscordRpcService.GetLineTemplate(DiscordRpcService.Line2Key, DiscordRpcService.DefaultLine2);
            DiscordLine3TextBox.Text = DiscordRpcService.GetLineTemplate(DiscordRpcService.Line3Key, DiscordRpcService.DefaultLine3);

            PopulateDiscordButtonOptions();

            AttachDiscordAdvancedHandlers();
        }

        private void PopulateDiscordButtonOptions()
        {
            DiscordButtonUrlComboBox.Items.Clear();
            DiscordButtonUrlComboBox.Items.Add(new ComboBoxItem
            {
                Content = LocalizationService.GetString("Settings_DiscordButtonHide/Content"),
                Tag = DiscordRpcService.ButtonModeHide
            });

            if (new LastFmService().IsLoggedIn())
            {
                DiscordButtonUrlComboBox.Items.Add(new ComboBoxItem
                {
                    Content = LocalizationService.GetString("Discord_ButtonLastFm"),
                    Tag = DiscordRpcService.ButtonModeLastFm
                });
            }

            if (new ListenBrainzProvider().IsLoggedIn())
            {
                DiscordButtonUrlComboBox.Items.Add(new ComboBoxItem
                {
                    Content = LocalizationService.GetString("Discord_ButtonListenBrainz"),
                    Tag = DiscordRpcService.ButtonModeListenBrainz
                });
            }

            if (new LibreFmService().IsLoggedIn())
            {
                DiscordButtonUrlComboBox.Items.Add(new ComboBoxItem
                {
                    Content = LocalizationService.GetString("Discord_ButtonLibreFm"),
                    Tag = DiscordRpcService.ButtonModeLibreFm
                });
            }

            string savedMode = DiscordRpcService.GetButtonMode();
            int selectedIndex = 0;
            for (int i = 0; i < DiscordButtonUrlComboBox.Items.Count; i++)
            {
                if (DiscordButtonUrlComboBox.Items[i] is ComboBoxItem item &&
                    string.Equals(item.Tag as string, savedMode, StringComparison.Ordinal))
                {
                    selectedIndex = i;
                    break;
                }
            }

            if (selectedIndex == 0 && savedMode != DiscordRpcService.ButtonModeHide)
            {
                SettingsService.SetSetting(DiscordRpcService.ButtonModeKey, DiscordRpcService.ButtonModeHide);
            }

            DiscordButtonUrlComboBox.SelectedIndex = selectedIndex;
        }

        private void AttachDiscordAdvancedHandlers()
        {
            DiscordDisplayTypeComboBox.SelectionChanged += DiscordDisplayTypeComboBox_SelectionChanged;
            DiscordLine1TextBox.TextChanged += DiscordTemplateTextBox_TextChanged;
            DiscordLine2TextBox.TextChanged += DiscordTemplateTextBox_TextChanged;
            DiscordLine3TextBox.TextChanged += DiscordTemplateTextBox_TextChanged;
            DiscordLine1TextBox.KeyDown += DiscordTemplateTextBox_KeyDown;
            DiscordLine2TextBox.KeyDown += DiscordTemplateTextBox_KeyDown;
            DiscordLine3TextBox.KeyDown += DiscordTemplateTextBox_KeyDown;
            DiscordButtonUrlComboBox.SelectionChanged += DiscordButtonUrlComboBox_SelectionChanged;
            DiscordResetDefaultsButton.Click += DiscordResetDefaultsButton_Click;
        }

        private void DetachDiscordAdvancedHandlers()
        {
            DiscordDisplayTypeComboBox.SelectionChanged -= DiscordDisplayTypeComboBox_SelectionChanged;
            DiscordLine1TextBox.TextChanged -= DiscordTemplateTextBox_TextChanged;
            DiscordLine2TextBox.TextChanged -= DiscordTemplateTextBox_TextChanged;
            DiscordLine3TextBox.TextChanged -= DiscordTemplateTextBox_TextChanged;
            DiscordLine1TextBox.KeyDown -= DiscordTemplateTextBox_KeyDown;
            DiscordLine2TextBox.KeyDown -= DiscordTemplateTextBox_KeyDown;
            DiscordLine3TextBox.KeyDown -= DiscordTemplateTextBox_KeyDown;
            DiscordButtonUrlComboBox.SelectionChanged -= DiscordButtonUrlComboBox_SelectionChanged;
            DiscordResetDefaultsButton.Click -= DiscordResetDefaultsButton_Click;
        }

        private async void DiscordDisplayTypeComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            int displayType = DiscordDisplayTypeComboBox.SelectedIndex switch
            {
                1 => DiscordRpcService.DisplayTypeDetails,
                2 => DiscordRpcService.DisplayTypeState,
                _ => DiscordRpcService.DisplayTypeAppName
            };
            SettingsService.SetSetting(DiscordRpcService.DisplayTypeKey, displayType.ToString());
            await ScrobblerBackgroundService.Instance.SyncDiscordPresenceAsync();
        }

        private async void DiscordButtonUrlComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            string mode = (DiscordButtonUrlComboBox.SelectedItem as ComboBoxItem)?.Tag as string ?? DiscordRpcService.ButtonModeHide;
            SettingsService.SetSetting(DiscordRpcService.ButtonModeKey, mode);
            await ScrobblerBackgroundService.Instance.SyncDiscordPresenceAsync();
        }

        private async void DiscordTemplateTextBox_KeyDown(object sender, Microsoft.UI.Xaml.Input.KeyRoutedEventArgs e)
        {
            if (e.Key != Windows.System.VirtualKey.Enter) return;

            e.Handled = true;
            StopDiscordSyncTimer();
            SettingsService.SetSetting(DiscordRpcService.Line1Key, DiscordLine1TextBox.Text);
            SettingsService.SetSetting(DiscordRpcService.Line2Key, DiscordLine2TextBox.Text);
            SettingsService.SetSetting(DiscordRpcService.Line3Key, DiscordLine3TextBox.Text);
            await ScrobblerBackgroundService.Instance.SyncDiscordPresenceAsync();
        }

        private void DiscordTemplateTextBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (ReferenceEquals(sender, DiscordLine1TextBox))
            {
                SettingsService.SetSetting(DiscordRpcService.Line1Key, DiscordLine1TextBox.Text);
            }
            else if (ReferenceEquals(sender, DiscordLine2TextBox))
            {
                SettingsService.SetSetting(DiscordRpcService.Line2Key, DiscordLine2TextBox.Text);
            }
            else if (ReferenceEquals(sender, DiscordLine3TextBox))
            {
                SettingsService.SetSetting(DiscordRpcService.Line3Key, DiscordLine3TextBox.Text);
            }

            ScheduleDiscordSync();
        }

        private async void DiscordResetDefaultsButton_Click(object sender, RoutedEventArgs e)
        {
            StopDiscordSyncTimer();
            DiscordRpcService.ResetCustomSettings();
            LoadDiscordAdvancedSettings();
            await ScrobblerBackgroundService.Instance.SyncDiscordPresenceAsync();
        }

        private void ScheduleDiscordSync()
        {
            if (_discordSyncTimer == null)
            {
                _discordSyncTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
                _discordSyncTimer.Tick += DiscordSyncTimer_Tick;
            }
            _discordSyncTimer.Stop();
            _discordSyncTimer.Start();
        }

        private async void DiscordSyncTimer_Tick(object? sender, object e)
        {
            StopDiscordSyncTimer();
            await ScrobblerBackgroundService.Instance.SyncDiscordPresenceAsync();
        }

        private void StopDiscordSyncTimer()
        {
            if (_discordSyncTimer != null)
            {
                _discordSyncTimer.Stop();
                _discordSyncTimer.Tick -= DiscordSyncTimer_Tick;
                _discordSyncTimer = null;
            }
        }

        private void LegacyPlayersToggle_Toggled(object sender, RoutedEventArgs e)
        {
            if (LegacyPlayersStatusText != null && LegacyPlayersToggle != null)
            {
                bool on = LegacyPlayersToggle.IsOn;
                LegacyPlayersStatusText.Text = GetToggleStatusText(on);
                SettingsService.SetLegacyPlayersEnabled(on);
                LogService.LogInfo($"[Settings] LegacyPlayersToggle set to {on}");
                if (on)
                {
                    LoadSourceApplications();
                }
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
