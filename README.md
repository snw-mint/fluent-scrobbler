<p align="center">
  <img src="Repo\repo-icon.svg" width="100" alt="Fluent Scrobbler Logo" />
</p>

<h1 align="center">Fluent Scrobbler</h1>

<p align="center">
  <a href="https://github.com/snw-mint/fluent-scrobbler/releases"><img src="https://img.shields.io/github/v/release/snw-mint/fluent-scrobbler?include_prereleases&display_name=release&style=plastic&color=%232485EC" alt="GitHub Release" /></a>
  <a href="https://github.com/snw-mint/fluent-scrobbler/activity"><img src="https://img.shields.io/github/last-commit/snw-mint/fluent-scrobbler?style=plastic&color=%234767E4" alt="last commit" /></a>
  <a href="https://github.com/snw-mint/fluent-scrobbler?tab=GPL-3.0-1-ov-file"><img src="https://img.shields.io/badge/GPLv3-message?style=plastic&label=license&color=%237642E6" alt="license" /></a>
  <img src="https://img.shields.io/badge/maintained-message?style=plastic&label=status&color=%232EA44F" alt="status" />
</p>

> [!NOTE]
> **Project Status Update**
>
> Following Last.fm's decision to keep core scrobbling endpoints (`auth.getToken`, `auth.getSession`, `track.updateNowPlaying`, `track.scrobble`) open without a Pro API key, **Fluent Scrobbler is back in active development** (BYOK is no longer required).
>
> - **Last.fm Scrobbling**: Works out of the box with no API key or Pro subscription required for scrobbling and Now Playing updates.
> - **ListenBrainz Support**: Native scrobbling, listening history, and statistics powered by ListenBrainz's open API.
> - **Local History & Offline Queue**: Scrobbles are stored locally in SQLite so you can track history and stats even when using Last.fm alone.

![Fluent Scrobbler](Repo/mockup.webp)

<p align="center">
  <strong>A Lightweight, and Modern Scrobbler for Windows 11</strong>
</p>

<p align="center">
  <a href="https://github.com/snw-mint/fluent-scrobbler/releases">Download</a> •
  <a href="https://listenbrainz.org/">ListenBrainz</a> •
  <a href="LICENSE">License</a>
</p>

---

## Features

- **Automatic System Media Scrobbling**: Captures currently playing tracks across desktop apps and browsers using Windows System Media Transport Controls (SMTC) and legacy player detection.
- **Multi-Service Integration**: Scrobble simultaneously to **Last.fm** and **ListenBrainz**, with real-time "Now Playing" updates.
- **Scrobble History & Offline Queue**: View recent scrobbles and stats from ListenBrainz or local SQLite history, with automatic offline retry.
- **Discord Rich Presence**: Optional Discord integration showing your current track and album art.
- **Native Fluent Design**: Built with WinUI 3 for a modern Windows 11 design aesthetic with dark and light mode support.
- **Background Execution & Startup**: Runs quietly in the system tray with optional auto-start on Windows startup.

## Installation & Setup

1. **Download**: Visit the [Releases](https://github.com/snw-mint/fluent-scrobbler/releases) page and download the setup installer (`FluentScrobbler-Setup.exe`).
2. **Install**: Run the installer and follow the on-screen instructions.
3. **Connect Account(s)**: Open Fluent Scrobbler, navigate to the **Account** section, and connect **Last.fm**, **ListenBrainz**, or both.
4. **Start Scrobbling**: Play music in any Windows media player or web browser, and your listening history will scrobble automatically.

> [!NOTE]
> **VLC Media Player**: VLC does not support Windows Media Transport Controls (SMTC) by default. To enable scrobbling from VLC, install the [vlc-win10smtc plugin](https://github.com/spmn/vlc-win10smtc/releases).

## System Specifications & Tech Stack

### System Requirements

- **Operating System**: Windows 10 (version 1809 / build 17763 or higher) or Windows 11
- **Architecture**: x64

### Technical Specifications

- **Language**: C# (.NET 8.0)
- **UI Framework**: WinUI 3 / Windows App SDK 1.5+
- **Media API**: Windows.Media.Control (GlobalSystemMediaTransportControlsSessionManager)

## License & Legal Notice

This project is licensed under the **GNU General Public License v3.0** - see the [LICENSE](LICENSE) file for details.

### Legal Disclaimer

Fluent Scrobbler is an independent open-source application developed by me. It is not affiliated with, endorsed by, or sponsored by Last.fm, CBS Interactive, ListenBrainz, or the MetaBrainz Foundation. All trademarks and brand names belong to their respective owners.

---

by [Snow Mint](https://github.com/snw-mint/fluent-scrobbler)
