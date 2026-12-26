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

WinZap updates itself from [its releases](https://github.com/chaika1h/WinZap/releases). It looks a little after it starts and every 4 hours, downloads a newer installer in the background, and shows an **Update** button beside the chat list's title; **Restart and update** installs it quietly and opens WinZap again. Settings > About WinZap > Check for updates looks at once.

The installer puts the new version in place as a whole or not at all: it unpacks beside the old files, swaps them only when everything is there, and puts the old ones back if one is in use. After a power cut in the middle of the swap, running the installer again (it is in `%LOCALAPPDATA%\WinZap\update`) puts it right. Files the new version no longer has are removed. When an update couldn't be installed, WinZap says so when it opens again, and `crash.log` says why.

Each release holds the installer, `latest.json` (version, file, size, SHA-256, notes) and `latest.json.sig`, an ECDSA P-256 signature of `latest.json`. WinZap takes them from the release GitHub calls the latest (not a draft, nor a pre-release), without an account or a key, and runs only an installer that matches a signed `latest.json`.

The key that signs is made once by `build.ps1 -NewSigningKey` and lives outside the repository, in `%USERPROFILE%\.winzap-release`:

- `signing-private.txt` signs. It is never in WinZap, nor in git. **Keep a copy of that folder**: without it, the WinZaps already installed can't take another update.
- `signing-public.txt` checks. `app/WinZap.csproj` builds it in, and a build without it (anyone else's) has no updater, so its own changes aren't replaced by a release.

To release: raise the version (above), bring everything to `main` on GitHub, and from there

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1 -Aot -Engine -Publish -Notes "What's new"
```

which builds the installer, signs it and publishes it with GitHub CLI (`gh`, signed in), with a tag on that commit. It stops when something isn't committed or `main` on GitHub is another commit. The name of your user folder, which compilers write into what they make, is taken out of every build.

Up to 0.14.0, WinZap looked in a private repository, `chaika1h/WinZap-releases`, with a token built in. With `-AlsoOld` a version is put there too: those WinZaps take it as any other, and look here from then on. That repository and its token are needed until the last of them has moved.
