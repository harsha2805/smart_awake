# Building and releasing Smart Awake

## Prerequisites

- [.NET 10 SDK](https://dotnet.microsoft.com/download)
- [Inno Setup 6](https://jrsoftware.org/isinfo.php) — only needed for the installer

  ```powershell
  winget install -e --id JRSoftware.InnoSetup --scope user
  ```

  > User-scope install puts the compiler at
  > `%LocalAppData%\Programs\Inno Setup 6\ISCC.exe`

- First build needs internet access once, to restore the **WPF-UI** NuGet
  package (the app's only third-party dependency).

---

## 1. Build (Debug)

```bash
cd SmartAwake
dotnet build
```

> Output: `SmartAwake\bin\Debug\net10.0-windows\`

> ⚠️ Stop any running SmartAwake instance first (tray → Exit), or the build
> fails with a locked-file error.

---

## 2. Run (Debug)

```bash
cd SmartAwake
dotnet run
```

---

## 3. Publish (Release — single-file EXE)

**Portable (self-contained)** — runs on any 64-bit Windows, nothing to install:

```bash
cd SmartAwake
dotnet publish -c Release
```

> Output: `SmartAwake\bin\Release\net10.0-windows\win-x64\publish\SmartAwake.exe` (~80 MB)

**Portable Lite (framework-dependent)** — ~7 MB, but the target machine
needs the [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0):

```bash
cd SmartAwake
dotnet publish -c Release -p:SelfContained=false -p:PublishReadyToRun=false -o bin/Release/publish-lite
```

> Output: `SmartAwake\bin\Release\publish-lite\SmartAwake.exe` (~7 MB)

Release builds are hardened: high-entropy ASLR + DEP, CET shadow-stack
compatible host, managed-debugger attach disabled, EventSource diagnostics
and hot-reload metadata updates off, no debug symbols. WPF does not support
IL trimming, so the self-contained size floor is the compressed runtime.

---

## 4. Share the EXE Directly (no installer)

Zip and send either portable exe from step 3 (a release build puts ready-made
`SmartAwake_<version>_Portable.zip` / `_Portable_Lite.zip` in `installer_output\`,
with `SHA256SUMS.txt` so recipients can verify integrity:
`Get-FileHash <file> -Algorithm SHA256`).

The recipient can run it from anywhere — no installation required.
Settings are stored in `%LocalAppData%\SmartAwake\settings.json`.

> Note: running a loose EXE creates no Start Menu entry, so the app won't
> show up in Windows search — only the installer does that. If "Start with
> Windows" is enabled in the app, the registry entry points at wherever the
> EXE was when it was last launched; moving or deleting the EXE breaks
> auto-start. Prefer the installer for a permanent setup.

---

## 5. Build the Installer (Inno Setup)

**Step 1:** Publish first (see step 3 above)

```bash
cd SmartAwake
dotnet publish -c Release
```

**Step 2:** Run the Inno Setup compiler from the repo root

```bash
# Git Bash
"$LOCALAPPDATA/Programs/Inno Setup 6/ISCC.exe" installer.iss
```

```powershell
# PowerShell
& "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe" installer.iss
```

> Output: `installer_output\SmartAwake_Setup_<version>.exe` (~75 MB)

The installer includes:

- Desktop shortcut (optional)
- Start with Windows (optional) — writes the same `HKCU\...\Run\SmartAwake` value as
  the in-app Settings toggle, so the two always match. The checkbox starts from the
  current state; silent (in-app) updates leave it unchanged.
- Launch after install
- Clean uninstall (removes `%LocalAppData%\SmartAwake` data)

---

## 6. Release

Commits to `main` and pull requests are built and tested by
[ci.yml](../.github/workflows/ci.yml). To release:

1. Bump the version and date the changelog heading (step 7), commit, and push.
2. `.\publish-release.ps1 -Version 3.1.1` tags the commit `v3.1.1` and pushes the tag.
   [release.yml](../.github/workflows/release.yml) tests it, builds the installer and
   both portable zips, and leaves them in a **draft** GitHub release.
3. The script downloads the draft's files into `installer_output\`, checks them against
   `SHA256SUMS.txt`, signs `latest.json` with the release key on this PC, attaches it,
   and publishes the GitHub release.
4. Upload the files to holostack.in, `latest.json` last (step 8). **Installed copies
   see the update only after this step.**

The signing key never goes to GitHub. The repository belongs to `harsha2805`, so the
script uses that account's `gh` sign-in whichever account is active.

To build everything locally instead, without GitHub:

```powershell
.\build-release.ps1 -Notes "One-line summary shown in the update prompt."
```

It writes the installer, zips, `SHA256SUMS.txt` and signed `latest.json` to
`installer_output\`; earlier release files move to `installer_output\old_installations\<version>\`.
`-SkipFeed` builds without the signing key. Exit a copy of Smart Awake that runs from
this folder first (an installed copy can keep running).

### Tests

`.\run-tests.ps1` builds and runs every suite; `-Extended` adds the real-time idle-grace
checks (about 2.5 minutes).

### Installing over an older version

Running a newer installer **upgrades in place**. It uses the same `AppId`, so
it installs to the same folder, replaces `SmartAwake.exe`, keeps a single
Apps & Features entry, and keeps your settings (`%LocalAppData%\SmartAwake`
is only deleted on uninstall). If the app is running, Setup offers to close it.

---

## 7. Version Bump

Before a release, update:

| File                           | Fields                                  |
| ------------------------------ | --------------------------------------- |
| `SmartAwake\SmartAwake.csproj` | `<Version>`, `<FileVersion>`            |
| `CHANGELOG.md`                 | Add a dated section; its bold lead-ins become the update notes |

Everything else follows automatically: `installer.iss` reads the version
from the published exe, and the app shows its own assembly version in the
About menu and Settings.

---

## 8. Publish an Update (in-app "Check for updates")

The app reads `https://holostack.in/smartawake/latest.json`:

```json
{
  "version": "3.0.0",
  "url": "https://holostack.in/smartawake/SmartAwake_Setup_3.0.0.exe",
  "sha256": "<SHA-256 of the installer>",
  "notes": "Shown in the update prompt.",
  "page": "https://holostack.in/smartawake",
  "signature": "<ECDSA P-256 signature, added by SmartAwake.FeedSigner>"
}
```

1. Release as in step 6. `installer_output\latest.json` then has the correct hash and
   is signed.
2. Upload `SmartAwake_Setup_<version>.exe` (and the zips) to
   `https://holostack.in/smartawake/`.
3. Upload `latest.json` **last**, so the feed never points at a missing file.

Installed copies download the installer, check its SHA-256, run it silently
(`/SILENT /CLOSEAPPLICATIONS`), and reopen after the upgrade. Portable copies
open `page` in the browser instead. `url` and `page` must be `https://`.

### Release signing key

From 3.0.0 the app only accepts a feed signed by a key listed in
`UpdateService.TrustedFeedKeys`. The signature covers `version`, `url`, `sha256`,
`page`, and `notes`, so **never edit `latest.json` by hand after signing** — re-run
`dotnet run --project SmartAwake.FeedSigner -- sign installer_output\latest.json`.

- The private key lives outside the repo at
  `%APPDATA%\SmartAwake-Release\update-signing-key.pem` (or the path in the
  `SMARTAWAKE_UPDATE_KEY` environment variable). **Back it up offline** (for
  example an encrypted USB drive or a password manager). Never commit it.
- `dotnet run --project SmartAwake.FeedSigner -- check` confirms the key matches the
  app; `build-release.ps1` runs this before building.
- **Lost key:** released apps can't verify new feeds. Generate a new key (`keygen`
  with a fresh `SMARTAWAKE_UPDATE_KEY` path), add its public key to
  `TrustedFeedKeys`, and ship that build; existing users must install it manually
  from the download page once.
- **Rotating a key:** add the new public key alongside the old one, release, and
  remove the old key only after users have moved to a build that trusts the new one.
