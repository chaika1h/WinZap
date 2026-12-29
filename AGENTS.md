# AGENTS.md

For coding agents working on WinZap. What it is and does is in the [README](README.md), with a table of where things are; how versions are published is in [docs/RELEASING.md](docs/RELEASING.md).

## What WinZap is, and isn't

- A native Windows app for a person's own WhatsApp: no web page inside, no server, no account of its own, no telemetry.
- Status and channels are left out on purpose. What else is missing is in the README, and isn't a decision against it.
- Ask the owner before adding a setting, a dependency from Git, somewhere new that WinZap connects to, or a way for other programs to read or send messages.
- Do what was asked, not the refactoring beside it. What works for people today goes on working.

## Building and checking

The app (C#, WinUI 3) builds only on Windows:

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1 -Engine   # the engine and the app, into dist
powershell -ExecutionPolicy Bypass -File .\build.ps1           # the app, with the engine built before
```

The engine's and the installer's tests run anywhere (on Linux they need a C compiler, CMake and `libasound2-dev`):

```bash
cargo test --locked --manifest-path core/Cargo.toml
cargo test --locked --manifest-path installer/Cargo.toml
```

- Not on Windows? Then you can't build the app, nor see it. **Actions › Build › Run workflow** builds a branch. Say plainly what was not built or not seen on screen; don't report a change to the window as working because it compiles.
- The app builds with 0 warnings. The trimming and AOT ones are real bugs in the release build.
- [CHECKLIST.md](CHECKLIST.md) says how each part should behave, for trying it by hand. Add a line when a part is new.
- Format the Rust files you touched, one by one, with `rustfmt --edition 2024 --config skip_children=true <file>`. Not `core/src/engine.rs`, which isn't formatted, and so not `cargo fmt`.
- `build.ps1` runs in Windows PowerShell 5.1 too: no newer syntax in it.

## How it holds together

- The app loads the engine as a library, `winzap_core.dll`. `Engine.cs` sends commands (`wz_command`) and gets events, on the engine's own thread; `MainWindow` takes them to the window's thread before touching anything. An answer can come after another chat was opened: check whose it is.
- In the engine, one loop takes WhatsApp's events and the app's commands one at a time (`engine.rs`). Nothing slow runs in it: downloads, encoding and requests are tasks of their own.
- The archive (`archive.db`) and the session (`session.db`) are SQLCipher databases under one key, which Windows seals for the user (`vault.rs`). WhatsApp sends the history once, when the device is linked, so what is lost from the archive may be lost for good: no error is answered by deleting or replacing it, and a new column is added to the archives people have (`store.rs`).
- Chats and people are filed by phone number, also when WhatsApp names them by a private id (`@lid`).
- The speech models and OpenH264 aren't in the installer: they are downloaded, checked against a known checksum and then used.

## The app (`app`)

- **Native AOT.** Nothing found by reflection at run time: no `dynamic`, no serializing of anonymous types. JSON goes through `JsonObject` and `JsonDocument`, or a generated context as `SettingsJson` is.
- A list handed to WinUI is an array or a `List<T>`. `[a, b]` where an `IEnumerable<T>` or `IReadOnlyList<T>` is wanted makes a type WinRT doesn't know.
- **Words.** Write them in English in the code, through `Strings.T("…")`, or `Strings.F($"…")` with values in them. Then put it in every language's first table (`Strings.Turkish.cs`, `Strings.German.cs` and the others), not in the `…BusinessCategories` below it. Each key once: a second one silently wins (`python tools/languages.py` finds those, and the ones missing). Turkish says "siz", French "vous", Russian "вы", Indonesian "Anda", and German, Dutch, Spanish, Italian and Polish the plain "you". `Strings.Portuguese.cs` is Brazil's and says "você"; `Strings.EuropeanPortuguese.cs` is Portugal's and says it by the verb alone. Polish and Russian write the word after a number in three forms: `{0} {0:plik|pliki|plików}`. A number that can be 1 without a sentence of its own needs both in English as well, in `Strings.English.cs`: `{0} {0:file|files}`. A sentence the engine shows (a `Notice` or an `Error` event) also goes in `Strings.Said.cs`, with `{0}` for what changes in it.
- **Say less.** A line under a name, a dialog's text or a hint is there only when somebody would choose wrongly or be stuck without it: what can't be undone, who will see it, a limit, how to put an error right. Not what the name says already, what a button is about to do, or that all is well.
- **Colours.** `Theme.Brush` for the theme's, `Theme.Paired` for WinZap's own light and dark. A colour set any other way stays as it was when the theme changes. A name in `ControlColours` that WinUI doesn't have stops the app as it starts.
- **Look for the piece before making one:** `HeadedDialog` and `SendDialog` (windows), `RowList` and `ListRow` (lists), `PanelSearch`, `InfoTile`, `SettingRow`, `Chip`, `Fold`, `Faces` (pictures of people), `Motion` (every animation), `FluentIcons` (icons).
- A part of the main window is a file of its own, `MainWindow.<Part>.cs`.
- No logos, icons, sounds or pictures of WhatsApp's.

## The engine (`core`)

- Commands go in as JSON and events come out as JSON (`src/lib.rs`). What the archive holds is in `src/store.rs`, what speaks WhatsApp in `src/engine/`.
- A change in what it does comes with a test.
- The demo (`src/engine/demo.rs`, the `demo` feature) is for [pictures](docs/SCREENSHOTS.md): nothing of it goes in a release, and it opens no folder but its own, since it empties the archive there.
- What comes from the network is not to be trusted: limit its size before keeping or decoding it, and no `unwrap` on it.
- `vendor/libsqlite3-sys` is changed on purpose. Read its `WINZAP.md` first.
- `Cargo.lock` changes only with a dependency. After any change of dependencies, NuGet's too, run `python tools/notices.py`.

## Privacy and safety

- No real names, phone numbers, messages, pictures, tags or keys in code, tests, commits or issues. Tests use invented numbers, such as `905551112233`.
- The data folder (`%LOCALAPPDATA%\WinZap`) is somebody's private life. Don't open the archive, the media or an export, not even to look: give the user the command, and let them say what came out.
- The logs say what went wrong, never what was written, to whom, or which address was opened.
- WinZap speaks only to those the README lists under Privacy. A new one is the owner's decision, and goes in that table.
- File names from others pass through `FileNames.Safe` (app) or `safe_file_name` (engine), and a file that can run is never opened without asking.
- The key that signs updates is outside the repository (`%USERPROFILE%\.winzap-release`). Never read, print, copy or commit it.

## Commits

- Work goes to `in-testing`. `main`, version numbers, tags and `build.ps1 -Publish` are the owner's.
- One purpose each, written as [Conventional Commits](https://www.conventionalcommits.org): `type(scope): what it does`. In English and lower case, as an order, without a full stop, in 60 characters or so: `feat(calls): dismiss missed calls`, `fix(lock): keep reminders after unlocking`.
- Types: `feat`, `fix`, `perf`, `refactor`, `docs`, `test`, `build`, `ci`, `chore`. The scope is the part of WinZap in a word (`calls`, `chat`, `lock`, `media`, `stickers`, `settings`, `storage`, `i18n`, `installer`), and is left out when none fits.
- A body only when the first line doesn't say why: a sentence or two. A new version is `chore: release 0.16.5`.
- No `Co-Authored-By` or "generated with" lines.
- Never rewrite what was pushed, unless the owner asks for it.
- UTF-8 without a BOM, LF, a newline at the end. Comments are plain sentences about why the code is so, not about what it used to be.
