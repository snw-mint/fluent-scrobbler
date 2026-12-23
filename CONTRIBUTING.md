# Contributing to Fluent Scrobbler

Thank you for your interest in contributing to **Fluent Scrobbler**! Contributions of all kinds are welcome, from bug reports and feature suggestions to pull requests and documentation improvements.

## Ways to Contribute

- **Report a Bug:** Open an issue using the [Bug Report template](https://github.com/snw-mint/fluent-scrobbler/issues/new?template=bug_report.yml).
- **Suggest a Feature:** Submit an idea via the [Feature Request template](https://github.com/snw-mint/fluent-scrobbler/issues/new?template=feature_request.yml).
- **Ask Questions:** Join [GitHub Discussions](https://github.com/snw-mint/fluent-scrobbler/discussions) for general questions or design feedback.
- **Submit a Pull Request:** Fork the repository, make your changes on a dedicated branch, and open a PR targeting `main`.

> [!IMPORTANT]
> If you find a security vulnerability, please do **not** open a public issue. Follow the instructions in [SECURITY.md](SECURITY.md).

## Development Setup

### Prerequisites

- **OS:** Windows 10 (build 17763 or later) or Windows 11
- **SDK:** [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) (`net10.0-windows10.0.26100.0`)
- **IDE (Optional):** Visual Studio 2022 with the *.NET desktop development* and *Windows App SDK* workloads (recommended if you need XAML Hot Reload)

### Local Build & Run

1. **Fork and clone** the repository:
   ```powershell
   git clone https://github.com/<your-username>/fluent-scrobbler.git
   cd fluent-scrobbler
   ```

2. **Restore NuGet packages:**
   ```powershell
   dotnet restore FluentScrobbler.csproj
   ```

3. **Configure API secrets (for Last.fm testing):**
   Copy `secrets.json.example` to `secrets.json` in the repository root and add your Last.fm `ApiKey` and `ApiSecret`:
   ```powershell
   copy secrets.json.example secrets.json
   ```
   *(Never commit `secrets.json`, API secrets, or user tokens. `secrets.json` is already in `.gitignore`. ListenBrainz integration does not require developer keys and only uses a personal User Token.)*

4. **Build and run (`x64`):**
   ```powershell
   dotnet build FluentScrobbler.csproj -p:Platform=x64
   .\bin\x64\Debug\net10.0-windows10.0.26100.0\win-x64\FluentScrobbler.exe
   ```

## Coding & Architecture Guidelines

Fluent Scrobbler runs continuously in the background and system tray, so UI consistency and low memory usage are top priorities:

1. **Native WinUI 3 Controls Only:** Use standard WinUI 3 controls (`NavigationView`, `InfoBar`, `ContentDialog`, `DropDownButton`, `PersonPicture`, `ThemeResource` brushes, and built-in typography styles) so Light, Dark, and High Contrast themes work automatically.
2. **Icons via `FluentIcons.WinUI`:** Use `xmlns:ic="using:FluentIcons.WinUI"` (`<ic:SymbolIcon Symbol="..." />`) for all in-app UI icons. Avoid system glyph font icons (`FontIcon` / Segoe MDL2 / Segoe Fluent Icons).
3. **Memory-First & Low Footprint:**
   - Dispose `IDisposable` resources (`HttpResponseMessage`, `Stream`, `SqliteConnection`, timers) promptly.
   - Detach event handlers on `Page.Unloaded` and session teardown.
   - Reuse `HttpClient` instances and decode images at target display sizes (`DecodePixelWidth`).
4. **JSON Source Generation:** Register new serializable DTOs in `Services/AppJsonContext.cs` instead of relying on reflection-based serialization.
5. **Threading:** Background watchers and scrobble workers run off the UI thread. Marshal all UI updates through `DispatcherQueue.TryEnqueue` and never block the UI thread with `.Result` or `.Wait()`.
6. **Credentials & Privacy:** Never introduce telemetry or tracking. Store sensitive tokens exclusively in the Windows Credential Locker (`PasswordVault`) or encrypted via DPAPI.

## Pull Request Checklist

- Keep changes focused on a single fix or feature.
- Verify the project compiles cleanly with `dotnet build FluentScrobbler.csproj -p:Platform=x64` (0 errors).
- Test both Light and Dark themes when modifying XAML views.
- Ensure no secrets (`secrets.json`) or build artifacts are included in your commits.

## License

By contributing to Fluent Scrobbler, you agree that your contributions will be licensed under the **GNU General Public License v3.0 (GPL-3.0)**. See [LICENSE](LICENSE) for full details.
