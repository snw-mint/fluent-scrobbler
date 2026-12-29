<p align="center">
  <img src="Repo/repo-icon.svg" width="100" alt="Fluent Scrobbler Logo" />
</p>

<h1 align="center">Fluent Scrobbler</h1>

<p align="center">
  <a href="https://snw-mint.github.io/fluent-scrobbler/download.html"><img src="https://img.shields.io/github/v/release/snw-mint/fluent-scrobbler?include_prereleases&display_name=release&style=plastic&color=%232887F9" alt="GitHub Release" /></a>
  <a href="https://github.com/snw-mint/fluent-scrobbler/activity"><img src="https://img.shields.io/github/last-commit/snw-mint/fluent-scrobbler?style=plastic&color=%232B76EE" alt="last commit" /></a>
  <img src="https://img.shields.io/github/downloads/snw-mint/fluent-scrobbler/total?style=plastic&color=3966EF" alt="downloads" />
  <a href="https://github.com/snw-mint/fluent-scrobbler?tab=GPL-3.0-1-ov-file"><img src="https://img.shields.io/badge/GPLv3-message?style=plastic&label=license&color=%234656EE" alt="license" /></a>
  <a href="https://crowdin.com/project/fluent-scrobbler"><img src="https://img.shields.io/endpoint?url=https%3A%2F%2Fraw.githubusercontent.com%2Fsnw-mint%2Ffluent-scrobbler%2Fbadges%2Fcrowdin%2Fbadge.json&style=plastic" alt="Crowdin" /></a>
  <img src="https://img.shields.io/badge/maintained-message?style=plastic&label=status&color=%232EA44F" alt="status" />
</p>

![Fluent Scrobbler](Repo/banner.png)

<p align="center">
  <strong>A lightweight, native Last.fm and ListenBrainz scrobbler for Windows 10 and Windows 11</strong>
</p>

<p align="center">
  <a href="https://snw-mint.github.io/fluent-scrobbler/download.html">Download</a> •
  <a href="https://snw-mint.github.io/fluent-scrobbler/privacy.html">Privacy Policy</a> •
  <a href="CONTRIBUTING.md">Contributing</a> •
  <a href="TRANSLATING.md">Translating</a> •
  <a href="LICENSE">License</a>
</p>

---

Fluent Scrobbler is a lightweight, open-source scrobbler for Windows built with WinUI 3. It watches what you're playing across desktop apps and browsers and scrobbles to Last.fm and ListenBrainz at the same time.

## Features

- Dual scrobbling to Last.fm and ListenBrainz with Now Playing updates
- Works with modern apps via Windows SMTC and classic desktop players via Direct Player Detection
- Local SQLite queue so scrobbles are saved offline and sent once you're back online
- Optional Discord Rich Presence showing your track, artist, and album cover
- Native Windows 10/11 look with light and dark theme support
- Quiet tray app using around 5MB to 60MB of RAM, with optional startup on boot

## Supported Players

Most modern players and browsers work automatically through Windows media controls (SMTC). For classic desktop apps that don't expose SMTC, turn on Direct Player Detection in settings.

Tested players:

| Player | Method | Notes |
| :--- | :--- | :--- |
| Apple Music | SMTC | Works out of the box, with built-in cleanup for artist/album formatting |
| Web browsers | SMTC | YouTube Music, Spotify Web, SoundCloud, and others in Chrome, Firefox, Edge, Zen, and Brave |
| Qobuz | Direct Player Detection | Enable the toggle in settings |
| Winamp | Direct Player Detection | Enable the toggle in settings |
| VLC | Direct Player Detection | Enable the toggle in settings for local files |
| iTunes | Direct Player Detection | Enable the toggle in settings |

Other SMTC apps like Spotify desktop, Tidal, Deezer, and Amazon Music should work right away. Other Win32 players that put track titles in the window title (like foobar2000, AIMP, or MusicBee) usually work with Direct Player Detection turned on.

## Getting Started

1. Grab `FluentScrobbler-Setup.exe` from [GitHub Releases](https://github.com/snw-mint/fluent-scrobbler/releases) or the [download page](https://snw-mint.github.io/fluent-scrobbler/download.html).
2. Run the installer.
3. Open the app, go to Account, and connect your Last.fm account, your ListenBrainz token, or both.
4. If you use Qobuz, Winamp, VLC, iTunes, or another classic player, enable Direct Player Detection in settings.
5. Play some music and it'll handle the rest in the background.

## Requirements & Tech

- Windows 10 (1809 / build 17763 or later) or Windows 11, x64
- C# (.NET 10), WinUI 3 / Windows App SDK, SQLite
- Usually around 5MB to 60MB of RAM

## Translations

Translations are handled on [Crowdin](https://crowdin.com/project/fluent-scrobbler). If you'd like to help translate or add a language, check [TRANSLATING.md](TRANSLATING.md).

| Language | Code | Contributors |
| :--- | :--- | :--- |
| English (US) | `en-US` | Source |
| Português (BR) | `pt-BR` | [snw-mint](https://github.com/snw-mint) |
| 简体中文 (Simplified Chinese) | `zh-CN` | [idenpa ](https://github.com/idenpa) |

## License

Licensed under GPL-3.0. See [LICENSE](LICENSE) for details.

I'm not affiliated with or endorsed by Last.fm, CBS Interactive, ListenBrainz, or the MetaBrainz Foundation. All names and logos belong to their respective owners.

---

Made by [Snow Mint](https://github.com/snw-mint/fluent-scrobbler)
