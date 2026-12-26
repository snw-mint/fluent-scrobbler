# Translating Fluent Scrobbler

Thanks for helping bring Fluent Scrobbler to more languages.

I manage translations on [Crowdin](https://crowdin.com/project/fluent-scrobbler). Please don't open pull requests editing `.resw` files directly here, since automatic syncs from Crowdin will overwrite manual changes.

## How to help

1. Open the [Fluent Scrobbler project on Crowdin](https://crowdin.com/project/fluent-scrobbler).
2. For an existing language, just pick it and suggest or review translations.
3. For a new language, request it on Crowdin. Once I approve it, it opens up for translation.

## How updates ship

- Source strings live in `Strings/en-US/Resources.resw`.
- Approved translations sync through GitHub Actions into a `l10n_crowdin` pull request every week (or before a release).
- Once I merge it and enable the language in the app, it ships in the next update.

## A few tips

- Keep placeholders like `{0}`, `{1}`, and `{2}` as they are, in the right spot for your language.
- Leave product names untranslated (Fluent Scrobbler, Last.fm, ListenBrainz, Discord, WinGet, Microsoft Store, Crowdin, GitHub).
- Keep labels short so buttons and tabs don't get cut off.

## Adding a new language (for me)

After merging a Crowdin PR with a new locale (e.g. `es-ES`):

1. Add the code to `SatelliteResourceLanguages` in `FluentScrobbler.csproj`.
2. Add a `ComboBoxItem` to `LanguageComboBox` in `Views/SettingsPage.xaml`.
3. Add the index mapping in `Views/SettingsPage.xaml.cs`.
