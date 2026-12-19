using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using FluentIcons.Common;
using FluentSymbolIcon = FluentIcons.WinUI.SymbolIcon;

namespace FluentScrobbler.Services
{
    public static class IgnoreUiHelper
    {
        public static readonly SolidColorBrush IgnoreRedBrush = new(Windows.UI.Color.FromArgb(255, 235, 47, 89));

        public static void SetIgnoreVisual(
            Button? button,
            FluentSymbolIcon? icon,
            Border? badgeBorder,
            TextBlock? badgeText,
            bool isIgnored,
            bool hasScrobbled,
            bool isBlocked = false)
        {
            if (button != null && icon != null)
            {
                icon.IconVariant = IconVariant.Regular;

                if (isBlocked)
                {
                    button.IsEnabled = false;
                    icon.ClearValue(FluentSymbolIcon.ForegroundProperty);
                    ToolTipService.SetToolTip(button, LocalizationService.GetString("Ignore_TooltipBlocked"));
                }
                else if (hasScrobbled)
                {
                    button.IsEnabled = false;
                    icon.ClearValue(FluentSymbolIcon.ForegroundProperty);
                    ToolTipService.SetToolTip(button, LocalizationService.GetString("Ignore_TooltipAlreadyScrobbled"));
                }
                else if (isIgnored)
                {
                    button.IsEnabled = true;
                    icon.Foreground = IgnoreRedBrush;
                    ToolTipService.SetToolTip(button, LocalizationService.GetString("Ignore_TooltipUndo"));
                }
                else
                {
                    button.IsEnabled = true;
                    icon.ClearValue(FluentSymbolIcon.ForegroundProperty);
                    ToolTipService.SetToolTip(button, LocalizationService.GetString("Ignore_TooltipIgnore"));
                }
            }

            if (badgeBorder != null && badgeText != null)
            {
                if (isBlocked)
                {
                    badgeText.Text = LocalizationService.GetString("Badge_Blocked");
                    badgeBorder.Background = IgnoreRedBrush;
                }
                else if (isIgnored)
                {
                    badgeText.Text = LocalizationService.GetString("Badge_Ignored");
                    badgeBorder.Background = IgnoreRedBrush;
                }
                else if (hasScrobbled)
                {
                    badgeText.Text = LocalizationService.GetString("Badge_Sent");
                    if (Application.Current.Resources.TryGetValue("AccentFillColorDefaultBrush", out var accentBrush) && accentBrush is Brush b)
                    {
                        badgeBorder.Background = b;
                    }
                }
                else
                {
                    badgeText.Text = LocalizationService.GetString("Badge_Listening");
                    if (Application.Current.Resources.TryGetValue("AccentFillColorDefaultBrush", out var accentBrush) && accentBrush is Brush b)
                    {
                        badgeBorder.Background = b;
                    }
                }
            }
        }
    }
}
