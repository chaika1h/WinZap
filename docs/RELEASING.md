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

`.github/workflows/build.yml` runs the tests and builds the installer on GitHub's machines:

- For a version's tag (`v0.15.0`), which `build.ps1 -Publish` pushes. The installer goes into a draft release, with [GitHub's proof](https://docs.github.com/en/actions/how-tos/secure-your-work/use-artifact-attestations/use-artifact-attestations) of the commit and the workflow it was built from.
- By hand (**Actions › Build › Run workflow**), to try a branch. The installer is an artifact of the run, kept for a week, and has no updater.

Between versions, `test.yml` runs the tests on every push to `in-testing` and for every pull request. `audit.yml` asks every Monday, and whenever a `Cargo.lock` changes, whether a problem is known in one of the crates ([RustSec](https://rustsec.org)); it fails when there is one.

## Updates

WinZap updates itself from [its releases](https://github.com/chaika1h/WinZap/releases). It looks a little after it starts and every 4 hours, downloads a newer installer in the background, and shows an **Update** button beside the chat list's title; **Restart and update** installs it quietly and opens WinZap again. Settings > About WinZap > Check for updates looks at once.

The installer puts the new version in place as a whole or not at all: it unpacks beside the old files, swaps them only when everything is there, and puts the old ones back if one is in use. After a power cut in the middle of the swap, running the installer again (it is in `%LOCALAPPDATA%\WinZap\update`) puts it right. Files the new version no longer has are removed. When an update couldn't be installed, WinZap says so when it opens again, and `crash.log` says why.

Each release holds the installer, `latest.json` (version, file, size, SHA-256, what is new in each language) and `latest.json.sig`, an ECDSA P-256 signature of `latest.json`. WinZap takes them from the release GitHub calls the latest (not a draft, nor a pre-release), without an account or a key, and runs only an installer that matches a signed `latest.json`.

The key that signs is made once by `build.ps1 -NewSigningKey` and lives outside the repository, in `%USERPROFILE%\.winzap-release`:

- `signing-private.txt` signs. It is never in WinZap, nor in git. **Keep a copy of that folder**: without it, the WinZaps already installed can't take another update.
- `signing-public.txt` checks. `app/WinZap.csproj` builds it in, and a build without it (anyone else's) has no updater, so its own changes aren't replaced by a release.

What is new is written in `docs/releases/<version>.md`, in English: the release's page shows it, and so does WinZap when it offers the update. Beside it the same is said in every other language WinZap speaks, by its code in `app/Strings.cs`: `<version>.tr.md`, `<version>.pt-PT.md`. Headings (`### New`) and lists (`- …`) only: WinZap shows no other formatting. The notes of the version before are deleted in the same commit: its release keeps them.

To release: raise the version (above), write what is new, bring everything to `main` on GitHub, and from there

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1 -Publish
```

It gives GitHub the public key (the repository's variable `UPDATE_KEY`), pushes the version's tag and waits for the build. Then it downloads the installer, checks GitHub's proof that it was built from that tag, signs `latest.json` here and makes the release public. GitHub builds, but can't make an update: the key that signs never leaves this PC. Stopped halfway, or after a build that failed and was run again, the same command goes on from there. It needs GitHub CLI (`gh`), signed in.
