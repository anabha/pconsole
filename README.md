# Play Console Native

A native Windows 11 **WinUI 3** desktop client for Google Play Console, powered by the official Google Play Developer APIs (`AndroidPublisher v3` and `PlayDeveloperReporting v1beta1`).

## Download

- **Latest Release:** [Download Play Console v1.0.3 Setup (win-x64)](https://github.com/anabha/pconsole/releases/download/v1.0.3/PlayConsoleNative-Setup-1.0.3-win-x64.exe)
- **All Releases:** [github.com/anabha/pconsole/releases](https://github.com/anabha/pconsole/releases/latest)

| File | Size | SHA-256 |
| --- | --- | --- |
| `PlayConsoleNative-Setup-1.0.3-win-x64.exe` | 63.56 MB | `CB1DD35370AFB5B5A1C9AC469061F0B27FEEA778BDA6ED43DD6B29128CCC0CBF` |

> **Note:** The installer is currently unsigned. Windows SmartScreen may show an "Unknown publisher" warning until code signing is enabled.

## Features

- Native Windows 11 shell (`Mica`, `Mica Alt`, and `Acrylic` backdrops, light/dark/system themes, custom title bar, and `NavigationView` sidebar)
- Manage apps, releases, existing app bundles, Google Group testers, store listings, reviews, and vitals via the official Google Play Developer APIs
- Clean `WebView2` fallback for Play Console sections not exposed via API (Inbox, Users & permissions, Order management, Reports, Activity log, Policy status, Account details)
- Per-user installer that upgrades existing installations cleanly in place

## Credentials & Security

Google Cloud Service Account JSON credentials are stored **strictly locally** on your machine at:

```text
%LocalAppData%\PlayConsoleNative\service-account.json
```

Credentials are never bundled in builds or committed to this repository.

## Building from Source

See [BUILD.md](BUILD.md) for prerequisites and build instructions.

## License

Licensed under the [Apache License 2.0](LICENSE).
