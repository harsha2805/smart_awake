<p align="center">
  <a href="https://holostack.in/smartawake">
    <img src="assets/icon.png" width="96" height="96" alt="Smart Awake logo">
  </a>
</p>

<h1 align="center">Smart Awake</h1>

<p align="center">
  <b>Awake until the work is done.</b><br>
  A Windows tray app that keeps your PC on while a download or an app is busy, then lets it sleep or shuts it down.
</p>

<p align="center">
  <a href="https://github.com/harsha2805/smart_awake/releases/latest"><img alt="Latest release" src="https://img.shields.io/github/v/release/harsha2805/smart_awake?style=flat-square&label=release&color=A84726"></a>
  <a href="https://github.com/harsha2805/smart_awake/actions/workflows/ci.yml"><img alt="Tests" src="https://img.shields.io/github/actions/workflow/status/harsha2805/smart_awake/ci.yml?branch=main&style=flat-square&label=tests"></a>
  <a href="LICENSE"><img alt="License: Apache 2.0" src="https://img.shields.io/badge/license-Apache%202.0-2E7D32?style=flat-square"></a>
  <img alt="Windows 10 and 11" src="https://img.shields.io/badge/Windows-10%20%7C%2011-0078D4?style=flat-square">
</p>

<p align="center">
  <a href="https://holostack.in/smartawake"><b>Download for Windows</b></a> ·
  <a href="CHANGELOG.md">Changelog</a>
</p>

<p align="center">
  <img src="assets/main-dark.png" width="820" alt="The Smart Awake window: Until work finishes, Keep awake and Power timer side by side">
</p>

## Features

- **Until work finishes.** Stays awake until downloads go quiet, or until an app you pick exits or goes idle. Then it
  allows sleep, sleeps, hibernates or shuts down, as you choose.
- **Keep awake.** Until you turn it off, or until a clock time such as 18:30.
- **Power timer.** Sleep, hibernate or shut down after a countdown, shown in the tray icon.
- **Screensaver.** Starts after a time you choose, without locking the PC: a black screen
  (pixels off on OLED), a drifting clock, or floating shapes, set for each monitor.
- **Mouse mover.** Runs alongside any mode, with a global shortcut (Ctrl+Alt+M).
- **Screen control.** Keep the screen on, leave it to Windows, or turn it off without locking the PC.
- **Fits in.** Light, dark and high-contrast themes, a wake-up alarm, Start with Windows and a low memory mode.

## Install

Download the installer from [holostack.in/smartawake](https://holostack.in/smartawake) and run it. It installs for your
account, with no administrator prompt. The installer and a portable zip that runs from any folder are also on
[GitHub Releases](https://github.com/harsha2805/smart_awake/releases/latest).

> [!NOTE]
> Smart Awake isn't code-signed yet, so Windows may show "Windows protected your PC" the first time: choose **More
> info → Run anyway**. Releases are built by [GitHub Actions](.github/workflows/release.yml) from a tagged commit, with
> their hashes in `SHA256SUMS.txt`.

## Build from source

Needs the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) or newer, on Windows:

```powershell
dotnet run --project SmartAwake     # run the app
.\run-tests.ps1                     # run the tests
```

Installers and releases: [docs/RELEASING.md](docs/RELEASING.md). Measurements and open technical items:
[PERFORMANCE_AUDIT.md](PERFORMANCE_AUDIT.md).

## Privacy

Settings stay on your PC, in `%LocalAppData%\SmartAwake`. Update information is accepted only if it carries a valid
release signature.

## License

[Apache 2.0](LICENSE), by Harsha ([HoloStack](https://holostack.in)). Keep the [NOTICE](NOTICE) file if you
redistribute it, and give a fork its own name.

<p align="center">
  <sub><a href="https://github.com/sponsors/harsha2805">Sponsor the work ❤️</a></sub>
</p>
