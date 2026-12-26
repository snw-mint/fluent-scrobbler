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

Fluent Scrobbler is an open-source desktop scrobbler built for Windows with WinUI 3. It tracks your music playback across desktop media players and web browsers, submitting your listening history to **Last.fm** and **ListenBrainz** simultaneously with minimal memory usage.

## Features

- **Dual-Service Cross-Scrobbling**: Submit tracks to **Last.fm** and **ListenBrainz** at the same time, including real-time "Now Playing" status updates.
- **Hybrid Media Detection**: Combines native **Windows System Media Transport Controls (SMTC)** with **Direct Player Detection** to capture playback from both modern apps and classic Win32 desktop players.
- **Offline Scrobble Queue & History**: Keeps your listening history safe in a local SQLite database and automatically retries pending scrobbles when your internet connection returns.
- **Discord Rich Presence**: Optional Discord integration that displays your current track, artist, and album cover art on your profile.
- **Native Windows 11 Design**: Built with WinUI 3 and Windows App SDK, supporting system light and dark themes.
- **Lightweight Background Execution**: Runs quietly in the system tray using around 5MB to 60MB of RAM, with optional auto-start on Windows boot.

## Supported Media Players

Fluent Scrobbler detects music automatically through Windows SMTC or via **Direct Player Detection**, a dedicated process watcher that parses track metadata from desktop apps that do not expose standard Windows media sessions.

### Tested & Verified Players

| Player | Detection Method | Setup & Behavior |
| :--- | :--- | :--- |
| **Apple Music** | SMTC (Built-in Parser) | Works automatically. Includes custom formatting cleanup for combined artist and album strings without extra toggles. |
| **Web Browsers** | SMTC | Works out of the box with YouTube Music, Spotify Web, SoundCloud, and other web players across Chrome, Firefox, Edge, Zen, and Brave. |
| **Qobuz** | Direct Player Detection | Enable **Direct Player Detection** in settings for track recognition on the desktop app. |
| **Winamp** | Direct Player Detection | Enable **Direct Player Detection** in settings for classic Win32 playback tracking. |
| **VLC Media Player** | Direct Player Detection | Enable **Direct Player Detection** in settings to scrobble local audio files. |
| **iTunes** | Direct Player Detection | Enable **Direct Player Detection** in settings for desktop library scrobbling. |

### Other Players

- **SMTC-Compatible Players**: Apps that integrate with Windows media controls (such as the Spotify desktop app, Tidal, Deezer, or Amazon Music) generally work out of the box without any extra setup.
- **Other Desktop & Win32 Players**: Players that expose track titles at the window level (such as **foobar2000**, **AIMP**, or **MusicBee**) typically work when **Direct Player Detection** is enabled in the app settings.

## Installation & Setup

1. **Download**: Go to the [Releases](https://github.com/snw-mint/fluent-scrobbler/releases) page or the [Download Page](https://snw-mint.github.io/fluent-scrobbler/download.html) and grab the latest installer (`FluentScrobbler-Setup.exe`).
2. **Install**: Run the setup wizard and follow the on-screen steps.
3. **Connect Your Accounts**: Open Fluent Scrobbler, go to the **Account** tab, and link your **Last.fm** account, your **ListenBrainz** user token, or both.
4. **Enable Direct Player Detection (Optional)**: If you use Qobuz, Winamp, VLC, iTunes, or another legacy desktop player, turn on **Direct Player Detection** in the settings.
5. **Start Listening**: Play music in your preferred app or browser and your scrobbles will be tracked in the background.

## System Specifications & Tech Stack

### System Requirements

- **Operating System**: Windows 10 (version 1809 / build 17763 or later) or Windows 11
- **Architecture**: x64

### Technical Stack

- **Language**: C# (.NET 10.0)
- **UI Framework**: WinUI 3 / Windows App SDK 1.5+
- **Media APIs**: `Windows.Media.Control` (SMTC) and Win32 Process/Window Watcher
- **Local Storage**: SQLite (offline queue and local history)
- **Memory Footprint**: ~5MB to 60MB

## Translations

Fluent Scrobbler is translated by the community on [Crowdin](https://crowdin.com/project/fluent-scrobbler). Currently available in **English (US)** and **Portuguese (BR)**.

Want to add or improve a language? Read [TRANSLATING.md](TRANSLATING.md) for the workflow and guidelines. Accepted languages are synced via GitHub Actions and included in the next release.

## License & Legal Notice

This project is licensed under the **GNU General Public License v3.0**. See the [LICENSE](LICENSE) file for full details.

### Legal Disclaimer

Fluent Scrobbler is an independent open-source project developed by Snow Mint. It is not affiliated with, endorsed by, or sponsored by Last.fm, CBS Interactive, ListenBrainz, or the MetaBrainz Foundation. All product names, logos, and brands are property of their respective owners.

---

by [Snow Mint](https://github.com/snw-mint/fluent-scrobbler)
