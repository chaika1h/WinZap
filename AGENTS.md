# AGENTS.md

For coding agents working on WinZap. What it is and does is in the [README](README.md), with a table of where things are; how versions are published is in [docs/RELEASING.md](docs/RELEASING.md).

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

## The app (`app`)

- **Native AOT.** Nothing found by reflection at run time: no `dynamic`, no serializing of anonymous types. JSON goes through `JsonObject` and `JsonDocument`, or a generated context as `SettingsJson` is.
- A list handed to WinUI is an array or a `List<T>`. `[a, b]` where an `IEnumerable<T>` or `IReadOnlyList<T>` is wanted makes a type WinRT doesn't know.
- **Words.** Write them in English in the code, through `Strings.T("…")`, or `Strings.F($"…")` with values in them. Then put the Turkish in the first table of `Strings.Turkish.cs`, `Turkish`, not in `TurkishBusinessCategories` below it. Each key once: a second one silently wins. Turkish says "siz".
- **Colours.** `Theme.Brush` for the theme's, `Theme.Paired` for WinZap's own light and dark. A colour set any other way stays as it was when the theme changes. A name in `ControlColours` that WinUI doesn't have stops the app as it starts.
- **Look for the piece before making one:** `HeadedDialog` and `SendDialog` (windows), `RowList` and `ListRow` (lists), `PanelSearch`, `InfoTile`, `SettingRow`, `Chip`, `Fold`, `Faces` (pictures of people), `Motion` (every animation), `FluentIcons` (icons).
- A part of the main window is a file of its own, `MainWindow.<Part>.cs`.
- No logos, icons, sounds or pictures of WhatsApp's.

## The engine (`core`)

- Commands go in as JSON and events come out as JSON (`src/lib.rs`). What the archive holds is in `src/store.rs`, what speaks WhatsApp in `src/engine/`.
- A change in what it does comes with a test.
- What comes from the network is not to be trusted: limit its size before keeping or decoding it, and no `unwrap` on it.
- `vendor/libsqlite3-sys` is changed on purpose. Read its `WINZAP.md` first.
- `Cargo.lock` changes only with a dependency. After any change of dependencies, NuGet's too, run `python tools/notices.py`.

## Privacy and safety

- No real names, phone numbers, messages, pictures, tags or keys in code, tests, commits or issues. Tests use invented numbers, such as `905551112233`.
- The logs say what went wrong, never what was written, to whom, or which address was opened.
- WinZap speaks only to those the README lists under Privacy. A new one is the owner's decision, and goes in that table.
- File names from others pass through `FileNames.Safe` (app) or `safe_file_name` (engine), and a file that can run is never opened without asking.
- The key that signs updates is outside the repository (`%USERPROFILE%\.winzap-release`). Never read, print, copy or commit it.

## Commits

- Work goes to `in-testing`. `main`, version numbers, tags and `build.ps1 -Publish` are the owner's.
- One purpose each. The first line says in plain English what is different now, and the body says why.
- No `Co-Authored-By` or "generated with" lines.
- Never rewrite what was pushed, unless the owner asks for it.
- UTF-8 without a BOM, LF, a newline at the end. Comments are plain sentences about why the code is so, not about what it used to be.
