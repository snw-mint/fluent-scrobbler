# Contributing to Fluent Scrobbler

Thanks for wanting to help out with Fluent Scrobbler. Bug reports, ideas, docs, and pull requests are all welcome.

Note: I don't accept AI-generated contributions. To prevent security issues and keep reviews manageable, PRs written with AI tools will be closed. Please write your code yourself and make sure you understand what it does.

If you found a security issue, don't open a public issue. Follow [SECURITY.md](SECURITY.md) instead.

## How to Contribute

- Bugs: open a [Bug Report](https://github.com/snw-mint/fluent-scrobbler/issues/new?template=bug_report.yml).
- Ideas: submit a [Feature Request](https://github.com/snw-mint/fluent-scrobbler/issues/new?template=feature_request.yml).
- Questions: use [GitHub Discussions](https://github.com/snw-mint/fluent-scrobbler/discussions).
- Code: fork the repo, create a branch, and open a PR targeting `main`.

## Local Setup

You'll need Windows 10 (build 17763+) or Windows 11 and the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0). Visual Studio 2022 is optional, useful if you want XAML Hot Reload.

```powershell
git clone https://github.com/<your-username>/fluent-scrobbler.git
cd fluent-scrobbler
dotnet restore FluentScrobbler.csproj
```

For Last.fm testing, copy `secrets.json.example` to `secrets.json` and fill in your `ApiKey` and `ApiSecret` (ListenBrainz only needs a personal User Token):

```powershell
copy secrets.json.example secrets.json
```

Never commit `secrets.json`, API keys, or user tokens.

Build and run (`x64`):

```powershell
dotnet build FluentScrobbler.csproj -p:Platform=x64
.\bin\x64\Debug\net10.0-windows10.0.26100.0\win-x64\FluentScrobbler.exe
```

## Guidelines

The app stays running in the background and system tray, so keep things native and lightweight:

- Use standard WinUI 3 controls and `ThemeResource` brushes so Light, Dark, and High Contrast themes work properly.
- Use `FluentIcons.WinUI` (`xmlns:ic="using:FluentIcons.WinUI"`) for in-app icons instead of system glyph fonts.
- Dispose `IDisposable` objects, unsubscribe from events on `Page.Unloaded` or teardown, reuse `HttpClient`, and decode images at their target display size (`DecodePixelWidth`).
- Register new JSON DTOs in `Services/AppJsonContext.cs`.
- Marshal background updates to the UI thread with `DispatcherQueue.TryEnqueue`. Don't block the UI thread with `.Result` or `.Wait()`.
- No telemetry or tracking. Keep credentials encrypted via DPAPI or `PasswordVault`.

## Before Opening a PR

- Stick to one fix or feature per PR.
- Written by you (no AI-generated code).
- Builds cleanly with `dotnet build FluentScrobbler.csproj -p:Platform=x64`.
- Checked in both Light and Dark themes if you changed XAML.
- No secrets or build artifacts committed.

## License

Contributions are licensed under GPL-3.0. See [LICENSE](LICENSE).
