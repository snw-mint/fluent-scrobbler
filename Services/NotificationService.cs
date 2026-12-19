using System;
using Microsoft.Windows.AppNotifications;
using Microsoft.Windows.AppNotifications.Builder;

namespace FluentScrobbler.Services
{
    public static class NotificationService
    {
        public static void ShowAuthSuccessNotification(string username)
        {
            try
            {
                var notification = new AppNotificationBuilder()
                    .AddText(LocalizationService.GetString("Notification_AuthSuccessTitle"))
                    .AddText(LocalizationService.Format("Notification_AuthSuccessBody", username))
                    .AddArgument("action", "open_home")
                    .BuildNotification();

                AppNotificationManager.Default.Show(notification);
            }
            catch (Exception ex)
            {
                LogService.LogError("[Notification] Failed to show auth success notification", ex);
            }
        }

        public static void ShowNewInstanceNotification(string instanceName)
        {
            try
            {
                var notification = new AppNotificationBuilder()
                    .AddText(LocalizationService.GetString("Notification_NewInstanceTitle"))
                    .AddText(LocalizationService.Format("Notification_NewInstanceBody", instanceName))
                    .AddText(LocalizationService.GetString("Notification_NewInstancePath"))
                    .AddArgument("action", "open_source_settings")
                    .BuildNotification();

                AppNotificationManager.Default.Show(notification);
            }
            catch (Exception ex)
            {
                LogService.LogError("[Notification] Failed to show new instance notification", ex);
            }
        }

        public static void ShowUpdateAvailableNotification(string version, string releaseUrl)
        {
            try
            {
                var notification = new AppNotificationBuilder()
                    .AddText(LocalizationService.GetString("Notification_UpdateTitle"))
                    .AddText(LocalizationService.Format("Notification_UpdateBody", version))
                    .AddArgument("action", "open_update_dialog")
                    .BuildNotification();

                AppNotificationManager.Default.Show(notification);
            }
            catch (Exception ex)
            {
                LogService.LogError("[Notification] Failed to show update available notification", ex);
            }
        }
    }
}
