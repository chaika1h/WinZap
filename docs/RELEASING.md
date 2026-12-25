# Releasing WinZap

For whoever publishes WinZap. To build and try it, the [README](../README.md#building) is enough.

## Before a release

Go through the [checklist](../CHECKLIST.md) on Windows.

## Versions

Update `<Version>` in `app/WinZap.csproj` alongside `version` in `core/Cargo.toml` and `installer/Cargo.toml` (and their `Cargo.lock`).

## Licenses

After adding, removing or updating a dependency (Cargo's or NuGet's), and once the app was built: `python tools/notices.py` writes `app/Assets/THIRD-PARTY-NOTICES.txt` anew. A new PDFium has its own list of licenses in [its release](https://github.com/bblanchon/pdfium-binaries/releases), for `app/Assets/PDFium-LICENSE.txt`.

## Tests that ask a server

The engine's tests build OpenH264 from its source and ask no server. This one downloads Cisco's own and makes and reads a picture with it:

```bash
cargo test --locked --manifest-path core/Cargo.toml -- --ignored ciscos_own
```

## GitHub Actions

`.github/workflows/build.yml` runs the engine's tests and builds a `WinZap-windows-x64` artifact, but only when it is run by hand: builds are made locally.

## Updates

WinZap updates itself from the private repository of installers, `chaika1h/WinZap-releases` (never this one). It looks a little after it starts and every 4 hours, downloads a newer installer in the background, and shows an **Update** button beside the chat list's title; **Restart and update** installs it quietly and opens WinZap again. Settings > Help > Check for updates looks at once.

The installer puts the new version in place as a whole or not at all: it unpacks beside the old files, swaps them only when everything is there, and puts the old ones back if one is in use. After a power cut in the middle of the swap, running the installer again (it is in `%LOCALAPPDATA%\WinZap\update`) puts it right. Files the new version no longer has are removed. When an update couldn't be installed, WinZap says so when it opens again, and `crash.log` says why.

Each release there holds the installer, `latest.json` (version, file, size, SHA-256, notes) and `latest.json.sig`, an ECDSA P-256 signature of `latest.json`. WinZap runs only an installer that matches a signed `latest.json`. The keys live outside the repository, in `%USERPROFILE%\.winzap-release`, and are built in by `app/WinZap.csproj` (a build without them has no updater):

- `signing-private.txt` / `signing-public.txt`: made once by `build.ps1 -NewSigningKey`. **Keep a copy of that folder**: without the private key, the WinZaps already installed can't take another update.
- `update-token.txt`: a fine-grained GitHub token with read-only access to the contents of `WinZap-releases` alone. Anyone with WinZap could dig it out of the exe; all it opens is the installers. If it runs out, no WinZap with it can update by itself any more: WinZap warns from two weeks before, and `build.ps1 -Publish` says how long it has left. To renew it, put a new token in the file and publish a version while the old one still works; the WinZaps in use get the new one with it.

To release: raise the version (above), then

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1 -Aot -Publish -Notes "What's new"
```

which builds the installer, signs it and publishes it with GitHub CLI (`gh`, signed in).
