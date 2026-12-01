<p align="center">
  <img src="Assets/logo.png" width="70" alt="Fluent Scrobbler Logo" />
</p>

<h1 align="center">Fluent Scrobbler</h1>

<p align="center">
  <a href="https://github.com/snw-mint/fluent-scrobbler/releases"><img src="https://img.shields.io/github/v/release/snw-mint/fluent-scrobbler?include_prereleases&display_name=release&style=plastic&color=%232485EC" alt="GitHub Release" /></a>
  <a href="https://github.com/snw-mint/fluent-scrobbler/activity"><img src="https://img.shields.io/github/last-commit/snw-mint/fluent-scrobbler?style=plastic&color=%234767E4" alt="last commit" /></a>
  <a href="https://github.com/snw-mint/fluent-scrobbler?tab=GPL-3.0-1-ov-file"><img src="https://img.shields.io/badge/GPLv3-message?style=plastic&label=license&color=%237642E6" alt="license" /></a>
  <img src="https://img.shields.io/badge/archived%20(BYOK%20v1.4)-label?style=plastic&label=status&color=%23D9383A" alt="status" />
</p>

> [!CAUTION]
> **Archived Project & BYOK Mode (v1.4 Final Release)**
>
> As of **December 1st, 2026**, Last.fm requires a paid **Last.fm Pro** subscription to hold an active Last.fm API key:
> *"From the 1st December, holding a Last.fm API key will require a Last.fm Pro subscription. Creating a new key will require a Pro account, and existing keys without it will stop working until you subscribe."*
>
> Because Fluent Scrobbler is a free, open-source project with no financial return, the default developer API key is no longer active and this repository has been archived. **v1.4** (the final release) runs in **BYOK (Bring Your Own Key)** mode: users with a Last.fm Pro subscription can configure their own [API Key & Shared Secret](https://www.last.fm/api/account/create) in the **Account** page.

![Fluent Scrobbler](Repo/mockup.webp)

<p align="center">
  <strong>A Lightweight, and Modern Scrobbler for Windows 11</strong>
</p>

<p align="center">
  <a href="https://github.com/snw-mint/fluent-scrobbler/releases">Download (v1.4)</a> •
  <a href="https://www.last.fm/api/account/create">Last.fm API Key</a> •
  <a href="LICENSE">License</a>
</p>

---

## Features

- **Automatic System Media Scrobbling**: Captures currently playing tracks across desktop apps and browsers using Windows System Media Transport Controls.
- **Last.fm Integration**: Seamless authentication, real-time scrobbling, and "Now Playing" status updates.
- **Scrobble History**: View your recent scrobbles and track status directly inside the application.
- **Native Fluent Design**: Built with WinUI 3 for a modern Windows 11 design aesthetic with dark and light mode support.
- **Background Execution & Startup**: Runs quietly in the system background with optional auto-start on Windows startup.

## Installation & Setup

1. **Download**: Visit the [Releases](https://github.com/snw-mint/fluent-scrobbler/releases) page and download the setup installer (`FluentScrobbler-Setup.exe`).
2. **Install**: Run the installer and follow the on-screen instructions.
3. **Configure API Key (BYOK)**: Open Fluent Scrobbler, navigate to the **Account** section, and enter your own Last.fm Pro [API Key & Shared Secret](https://www.last.fm/api/account/create).
4. **Connect Account**: Click **Connect to Last.fm** to authorize the application.
5. **Start Scrobbling**: Play music in any Windows media player or web browser, and your listening history will scrobble automatically.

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

Fluent Scrobbler is an independent open-source application developed by me. It is not affiliated with, endorsed by, or sponsored by Last.fm, CBS Interactive. All trademarks and brand names belong to their respective owners.

---

by [Snow Mint](https://github.com/snw-mint/fluent-scrobbler)
