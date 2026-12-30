<p align="center">
  <img src="app/Assets/WinZap-256.png" width="128" height="128" alt="WinZap's logo">
</p>

<h1 align="center">WinZap</h1>

<p align="center">
  <b>A fast, native WhatsApp client for Windows.</b><br>
  WinUI 3 in front, Rust behind, no web page inside.
</p>

<p align="center">
  <a href="#features">Features</a> ·
  <a href="#getting-started">Getting started</a> ·
  <a href="#privacy">Privacy</a> ·
  <a href="#building">Building</a> ·
  <a href="#contributing">Contributing</a> ·
  <a href="#thanks">Thanks</a> ·
  <a href="#license">License</a>
</p>

> [!IMPORTANT]
> WinZap is unofficial: it isn't made by, or connected with, WhatsApp or Meta. Using an unofficial client is against WhatsApp's Terms of Service and may put your account at risk.

WinZap links to your phone as WhatsApp Web does, and then works as a Windows app should: compiled to machine code (.NET Native AOT), drawn by WinUI 3, with an engine in Rust that speaks WhatsApp's protocol and keeps your messages in an encrypted archive on your PC. It uses neither WebView2 nor Electron.

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/screenshots/chat-dark.webp">
  <img src="docs/screenshots/chat-light.webp" alt="A group chat in WinZap, with a photo, a voice message, replies and reactions, beside the list of chats">
</picture>

<table>
  <tr>
    <td width="50%">
      <picture>
        <source media="(prefers-color-scheme: dark)" srcset="docs/screenshots/send-dark.webp">
        <img src="docs/screenshots/send-light.webp" alt="A photo about to be sent, with the tools to crop it and draw on it">
      </picture>
    </td>
    <td width="50%">
      <picture>
        <source media="(prefers-color-scheme: dark)" srcset="docs/screenshots/settings-dark.webp">
        <img src="docs/screenshots/settings-light.webp" alt="The Appearance page of the settings: theme, color and chat themes">
      </picture>
    </td>
  </tr>
</table>

<p align="center"><sub>The people and chats in the pictures are invented.</sub></p>

## Features

### Chats
- Your chats and history come from your phone; older messages are fetched from it as you scroll up.
- Replies, edits, reactions, polls, events, contacts, locations, `@mentions`, formatting, link previews, disappearing messages and view once.
- Search everything at once or a single chat, by day or by kind of media, in what was said in voice messages, and in what is written in photos. Accents can be left out: `gorusuruz` finds `görüşürüz`. `iban` finds the numbers themselves, whether the word is there or not. In a chat, one click finds its starred messages, IBANs, e-mail addresses, places, or where you were mentioned.
- Security codes, to compare with the other side that nobody sits between you.
- Lists and filters, archived, muted and locked chats, an app lock, and more pinned chats than the phone allows.
- Scheduled messages and reminders, drafts, a theme and a wallpaper for each chat.
- Do Not Disturb pauses the connection; your archive stays there to read.

### Calls
- Voice and video calls, with one person or a group, and calls by link. Others can be added to one under way.
- Screen sharing, a whole screen or one window, up to 1080p.
- A small window with just the picture, over whatever else you do.
- Reactions, raised hands and a waiting room, and a word on whose connection it is when the picture is poor.

### Voice messages
- Record with a pause, listen before you send, and play at 1×, 1.5× or 2× while you go on to other chats.
- Written out on your PC, without the internet, in Dutch, English, French, German, Indonesian, Italian, Polish, Portuguese, Russian, Spanish and Turkish. The one spoken is found by itself.

### Photos, files and stickers
- Drop files on any chat in the list. Send many at once with captions, in HD or as view once. Crop, turn, draw on or blur a photo, trim a video or send it as a GIF, and leaf through a PDF or listen to a sound before it goes.
- A full window viewer, and a PDF reader that searches and selects text, in scanned pages too.
- Google's 3D emoji, GIFs, your stickers from the phone, and a maker for your own, moving ones too.

### Groups and communities
- Members, admins, permissions, invite links, join requests, tags for members, and communities with their groups.

### At home in Windows
- Notifications you can answer from, the tray, a badge and your chats on the taskbar icon, and Windows' own spell checking in several languages at once.
- Light and dark, an accent colour of your own, zoom, and the interface in English, Dutch, French, German, Indonesian, Italian, Polish, Portuguese (Brazil and Portugal), Russian, Spanish and Turkish.
- An encrypted backup of the whole archive, to a file, and one every week by itself.

<details>
<summary><b>Keyboard shortcuts</b></summary>

| Keys | What they do |
| --- | --- |
| `Ctrl+K` | Go to a chat by name |
| `Ctrl+N` | New chat |
| `Ctrl+F` | Search the open chat |
| `Ctrl+Tab`, `Ctrl+Shift+Tab` | Next chat, previous chat |
| `Ctrl+1` to `Ctrl+9` | One of the first nine chats |
| `Ctrl+Shift+U` | Mark the open chat read or unread |
| `Ctrl+Shift+P` | Pin or unpin the open chat |
| `Ctrl+B`, `Ctrl+I` | Bold, italic |
| `Ctrl+Shift+X`, `Ctrl+Shift+M` | Strikethrough, monospace |
| `Ctrl+V` | Paste a picture to send it |
| `Ctrl++`, `Ctrl+-`, `Ctrl+0` | Larger, smaller, as it was |
| `Esc` | One step back |

</details>

### Not in it
- Status and channels, left out on purpose.
- The computer's sound along with a shared screen.
- Turning a group's voice call into a video call yourself (when others do, yours follows).
- The sticker store.
- A business's forms and payments, and browsing its catalog: they open on the phone, and WinZap says so. Its cards, products, orders, buttons, links, codes and lists work here.

## Getting started

You need Windows 10 (version 1809 or later) or Windows 11, 64-bit (x64), and WhatsApp on your phone.

1. Download `WinZap-Setup` from the [latest release](https://github.com/chaika1h/WinZap/releases/latest) and run it, or [build it yourself](#building). The installer isn't signed with a certificate, so Windows may say that it protected your PC: **More info › Run anyway**. GitHub builds it from the code here, which [can be checked](#checking-the-installer).
2. On your phone, open WhatsApp and go to **Settings › Linked devices › Link a device**.
3. Scan the code WinZap shows, or have it give you one to type on the phone, for your number. Your chats appear within moments, and go on filling in for a while: keep WhatsApp open on the phone until they are there.

## Privacy

WinZap has no server, no account of its own and no telemetry. What it keeps stays on your PC, in `%LOCALAPPDATA%\WinZap`:

- The message archive and the session are encrypted (SQLCipher). Windows keeps their key for your user account alone (DPAPI), so a copy of the folder can't be opened elsewhere. Photos and files you downloaded lie beside them as ordinary files.
- `engine.log` (and `engine.old.log`, the one before it), `engine-crash.log`, `crash.log` and `memory.log` say what went wrong when something does. They are never sent anywhere.
- Deleting the folder resets WinZap. Unlink it on your phone as well.

Besides WhatsApp itself, it speaks only to:

| Whom | When | What for |
| --- | --- | --- |
| Cisco | Once, soon after the first start | OpenH264, which video calls need. Can be turned off in **Settings › Video and audio** |
| Hugging Face, NuGet | Once, when you turn transcription on | The speech models and what runs them |
| GIPHY | When you look for GIFs with a key of your own | The search |
| Google | When you paste a Google Maps link to send a place | Where a short link leads, and the place's address (not asked for with link previews off in **Settings › Privacy**) |
| OpenStreetMap | When you pick a place to send | The map around it, which goes with it. Can be turned off in **Settings › Privacy** |
| A site you link to | When you type its address | The link's preview. Can be turned off in **Settings › Privacy** |
| GitHub | Soon after the start and every four hours, in the WinZap from the releases | A newer version |

## Building

On Windows x64, with:

- the [.NET 10 SDK](https://dotnet.microsoft.com/download)
- [Rust](https://rustup.rs)
- Visual Studio's C++ build tools
- [CMake](https://cmake.org) (Visual Studio's own will do)

This makes the app, the engine and the installer, which ends up in `installer\Output`:

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1 -Aot -Engine -Installer
```

A WinZap you built doesn't update itself, so your changes stay.

To try a change to the app alone, this builds it into `dist`, with the engine built before:

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1
```

The engine's tests run on any system:

```bash
cargo test --locked --manifest-path core/Cargo.toml
```

### Checking the installer

The installers in the releases are built by [GitHub Actions](.github/workflows/build.yml), and GitHub vouches for the commit each was built from. With [its CLI](https://cli.github.com):

```powershell
gh attestation verify WinZap-Setup-0.16.6.exe --repo chaika1h/WinZap
```

### Where things are

| Folder | What is in it |
| --- | --- |
| [`app`](app) | The app: C#, WinUI 3. `MainWindow.*.cs` has a file for each part of the main window, `CallWindow.*.cs` for each part of a call's |
| [`core`](core) | The engine: Rust, built as `winzap_core.dll`. JSON commands go in, events come out (`src/lib.rs`, `src/engine.rs`); the archive is in `src/store.rs`, what speaks WhatsApp in `src/engine` |
| [`installer`](installer) | The installer: Rust, one small program |
| [`tools`](tools) | What draws the logo, makes the icon and emoji fonts, gathers the licenses and checks the languages |

## Contributing

A sentence that sounds wrong in your language? [Say how it should be](https://github.com/chaika1h/WinZap/issues/new?template=translation.yml). Something else wrong? [Say what happened](https://github.com/chaika1h/WinZap/issues/new?template=bug.yml): the form asks for what helps to find it.

> [!WARNING]
> Issues are public. Cover names, numbers, photos and messages in screenshots, and read a log before you paste it.

A security problem doesn't go in an issue: [SECURITY.md](SECURITY.md) says how to report it privately.

Want to change something? For anything larger than a fix, open an issue first, so we can talk about it. Pull requests go to the `in-testing` branch, where work is tried before it reaches `main`. Run the engine's tests, and try what you changed on Windows, in light and dark.

[AGENTS.md](AGENTS.md) says what the code keeps to, for people as much as for coding agents, [CHECKLIST.md](CHECKLIST.md) how each part should behave, [docs/RELEASING.md](docs/RELEASING.md) how versions, updates and licenses are kept, and [docs/LANGUAGES.md](docs/LANGUAGES.md) what another language takes. Pictures of WinZap are taken of a [demo with invented chats](docs/SCREENSHOTS.md).

## Thanks

WinZap stands on the work of these projects. Each keeps its own license.

| Project | What it does here | License |
| --- | --- | --- |
| [whatsapp-rust](https://github.com/oxidezap/whatsapp-rust) | Talks WhatsApp's protocol: everything that is sent and received | MIT |
| [SQLCipher](https://github.com/sqlcipher/sqlcipher), [rusqlite](https://github.com/rusqlite/rusqlite) | The encrypted archive | BSD-3-Clause, MIT |
| [Opus](https://opus-codec.org), [cpal](https://github.com/RustAudio/cpal) | The sound of calls and voice messages | BSD-3-Clause, Apache-2.0 |
| [OpenH264](https://github.com/cisco/openh264), [openh264-rs](https://github.com/ralfbiedert/openh264-rs) | The picture of calls. Not in WinZap: "OpenH264 Video Codec provided by Cisco Systems, Inc.", downloaded from Cisco under [its terms](app/Assets/OpenH264-LICENSE.txt) | BSD-2-Clause |
| [libwebp](https://chromium.googlesource.com/webm/libwebp) | Stickers | BSD-3-Clause |
| [Windows App SDK](https://github.com/microsoft/WindowsAppSDK) (WinUI 3), [Win2D](https://github.com/microsoft/Win2D) | The window and what is drawn in it | Microsoft's license terms, MIT |
| [OpenStreetMap](https://www.openstreetmap.org/copyright) | The map with a place you send (© OpenStreetMap contributors) | ODbL |
| [PDFium](https://pdfium.googlesource.com/pdfium), [pdfium-binaries](https://github.com/bblanchon/pdfium-binaries) | The PDF reader | BSD-3-Clause, Apache-2.0 |
| [libphonenumber-csharp](https://github.com/twcclegg/libphonenumber-csharp) | Phone numbers, each written as in its country | Apache-2.0 |
| [sherpa-onnx](https://github.com/k2-fsa/sherpa-onnx) | Writes out voice messages (downloaded when it is turned on) | Apache-2.0 |
| [turkish-stt-66m-v2](https://huggingface.co/mihuai/turkish-stt-66m-v2) | Turkish speech (downloaded). Powered by mihu | mihu Community License |
| [Kroko-ASR](https://huggingface.co/Banafo/Kroko-ASR), community models | English speech (downloaded) | CC BY-SA |
| Telegram's [TinyASR](https://huggingface.co/TelegramMessenger/TinyASR), as ONNX files [by istupakov](https://huggingface.co/istupakov/tinyasr-onnx) and [of WinZap's own](https://huggingface.co/chaikas/tinyasr-winzap) | Dutch, French, German, Indonesian, Italian, Polish, Portuguese, Russian and Spanish speech, and telling them apart (downloaded) | GPL-3.0 |
| [onnx-asr](https://github.com/istupakov/onnx-asr) | How those are listened with | MIT |
| [Fluent UI System Icons](https://github.com/microsoft/fluentui-system-icons) | Most of the icons | MIT |
| [Noto Emoji](https://github.com/googlefonts/noto-emoji) | The 3D emoji | OFL-1.1 |
| [Unicode CLDR](https://cldr.unicode.org) | The emoji's names, in every language WinZap is in | Unicode-3.0 |
| [ZapFast](https://github.com/crmne/zapfast), with [Lucide](https://lucide.dev) icons | The doodles behind a chat | MIT, ISC |

Many smaller Rust crates are in the engine too. All that comes with WinZap, and the words of each license, is in [THIRD-PARTY-NOTICES.txt](app/Assets/THIRD-PARTY-NOTICES.txt), which is installed with it (**Settings › About WinZap › Open source licenses**).

## License

WinZap's own code is under the [MIT License](LICENSE).

WinZap is not affiliated with, endorsed by or sponsored by WhatsApp or Meta. WhatsApp is a trademark of WhatsApp LLC; its name is used here only to say what WinZap works with.
