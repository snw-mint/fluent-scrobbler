using System;
using System.Collections.Generic;
using Microsoft.Windows.ApplicationModel.Resources;
using Microsoft.Windows.Globalization;

namespace FluentScrobbler.Services
{
    public static class LocalizationService
    {
        public const string LanguageSettingKey = "AppLanguage";
        public const string SystemLanguageCode = "system";

        public static readonly IReadOnlyList<(string Code, string DisplayName)> SupportedLanguages = new[]
        {
            (SystemLanguageCode, "System Default"),
            ("en-US", "English (US)"),
            ("pt-BR", "Português (BR)"),
            ("zh-CN", "简体中文")
        };

        private static ResourceLoader? _resourceLoader;
        private static bool _loaderInitialized;

        public static string GetSavedLanguage()
        {
            string? saved = SettingsService.GetSetting(LanguageSettingKey);
            return string.IsNullOrWhiteSpace(saved) ? SystemLanguageCode : saved;
        }

        public static void SetLanguage(string languageCode)
        {
            string normalized = string.IsNullOrWhiteSpace(languageCode) ? SystemLanguageCode : languageCode;
            SettingsService.SetSetting(LanguageSettingKey, normalized);
            ApplyLanguage(normalized);
            _resourceLoader = null;
            _loaderInitialized = false;
        }

        public static void ApplySavedLanguage()
        {
            ApplyLanguage(GetSavedLanguage());
        }

        private static void ApplyLanguage(string languageCode)
        {
            if (string.Equals(languageCode, SystemLanguageCode, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            ApplicationLanguages.PrimaryLanguageOverride = languageCode;
        }

        public static string GetString(string key)
        {
            if (!_loaderInitialized)
            {
                _loaderInitialized = true;
                try
                {
                    _resourceLoader = new ResourceLoader();
                }
                catch (Exception ex)
                {
                    LogService.LogError("[Localization] Failed to initialize ResourceLoader", ex);
                }
            }

            if (_resourceLoader != null)
            {
                string value = _resourceLoader.GetString(key);
                if (!string.IsNullOrEmpty(value))
                {
                    return value;
                }
            }

            return key;
        }

        public static string Format(string key, params object[] args)
        {
            return string.Format(GetString(key), args);
        }
    }
}
