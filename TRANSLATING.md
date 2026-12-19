# Translating Fluent Scrobbler

Thank you for helping make **Fluent Scrobbler** available in more languages!

Translations are managed through **Crowdin**. Please do **not** open Pull Requests editing `.resw` files directly on GitHub, because automated syncs from Crowdin will overwrite manual changes.

## How to Contribute

1. Visit the [Fluent Scrobbler project on Crowdin](https://crowdin.com/project/fluent-scrobbler).
2. **Existing language**: select the language and submit or review translations.
3. **New language**: request the language directly on Crowdin. Once approved by the maintainer, it will be opened for translation.

## Release Workflow

- Source strings live in `Strings/en-US/Resources.resw`.
- Approved translations are synced automatically via GitHub Actions into a single pull request (`l10n_crowdin`) every week (or manually before a release).
- Once merged and enabled in the app, new languages ship in the next **Fluent Scrobbler** update.

## Guidelines for Translators

- Keep placeholders such as `{0}`, `{1}`, and `{2}` intact and in the right grammatical position.
- Keep product and service names untranslated (`Fluent Scrobbler`, `Last.fm`, `ListenBrainz`, `Discord`, `WinGet`, `Microsoft Store`, `Crowdin`, `GitHub`).
- Favor concise wording so buttons, tabs, and dropdowns fit cleanly without clipping.

## Maintainer Checklist (Adding a New Language)

After merging a Crowdin PR that introduces a new language code (for example `es-ES`):

1. Add the locale code to `SatelliteResourceLanguages` in `FluentScrobbler.csproj`.
2. Add a matching `ComboBoxItem` to `LanguageComboBox` in `Views/SettingsPage.xaml`.
3. Add the corresponding index mapping in `Views/SettingsPage.xaml.cs`.
