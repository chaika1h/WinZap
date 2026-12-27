# Adding a language

WinZap is written in English and translated into Turkish. This is all there is to do for another language, in the order it is easiest done in. German (`de`) stands for the new one here.

## Before starting

- [ ] Somebody speaks it well and stays with it: there are about 1,900 sentences, and most versions bring new ones. What isn't translated shows in English.
- [ ] It is written from left to right. Arabic and Hebrew need the window itself turned round first, which WinZap can't do yet.
- [ ] How it counts. The code knows two forms, `1 chat` and `{0} chats`. That does for German, French or Spanish. Russian, Polish or Arabic need more, so `Strings.F` has to learn to choose by the number first.

## The app's words

- [ ] `app/Strings.cs`: the language in `Languages`, its table in `TableOf`, and its culture in `Use`, where it is Turkish or else American English today. Days, months and numbers come from the culture.
- [ ] `app/Strings.German.cs`: the first table of `Strings.Turkish.cs`, with the same English keys.
- [ ] The second table there, the business categories, in a table of its own. `BusinessCategory` in `Strings.cs` looks only in the Turkish one today.
- [ ] `python tools/languages.py` finds nothing missing, nothing there twice, and the same `{0}` and `*bold*` in both.

While translating:

- What WhatsApp has a name for is called what WhatsApp calls it on a phone in that language (*Linked devices*, *View once*), and what Windows has a name for, what Windows calls it. People look for that very word.
- One way to speak to people all through (Turkish says "siz").
- `Video|call` is "Video" where it is said of a call. The part after the line is not shown.
- Some sentences are put together from two: those that begin or end with a space, and "You can update your {0} in Settings." with "default message timer" in it. Read them as one.
- The words in lower case that no one sees ("blue ticks", "disk space clean") are what a setting is found by. Write what people would type, rather than a translation.

## What isn't in the table

These ask whether the language is Turkish, so another one falls back to English in them until it is added:

- [ ] The groups' notices ("Ada added Bora"): `TurkishNotices` and `JoinedInTurkish` in `Strings.cs`. The archive keeps them in English and they are translated as they are shown, never in the engine.
- [ ] Albums and labels with more after them ("🎤 Voice message (0:07)"): `TurkishAlbums` and `MediaLabel` in `Strings.cs`.
- [ ] "Created in May 2023": `Format.InMonth`, for languages that put an ending on the year or the month.
- [ ] How long a chat is muted, with capitals as WhatsApp has them: `MuteLength` in `MainWindow.Communities.cs`.
- [ ] `LinkSite.cs` takes the name and the words out of a post's title as Instagram and X write it, in English and Turkish. Worth adding if they write it in another way.

## Emoji and countries

- [ ] `app/Assets/Emoji/de.tsv`, from Unicode CLDR and made as `tr.tsv` is. Emoji are found by it, and the countries of the phone number box are called what their flags are called in it.

## The installer and the releases

- [ ] `installer/src/i18n.rs`: its words, and the number Windows has for the language in `detect`.
- [ ] `docs/releases/<version>.de.md` with each release from then on. The build takes it by its name, and WinZap shows it when it offers the update.
- [ ] The README, where it names the languages: the interface, and the emoji's names in the table of what WinZap uses.

Turning voice messages into text is another matter: each language there is a model of its own to download (`VoiceTranscriber.cs`), and a new one is the owner's decision.

## On the screen

Words are often longer than in English. With WinZap in the new language, and once more at 150% in **Settings › General**, look at:

- [ ] The linking card, both ways: the steps, and what is said under the number (two lines at most).
- [ ] The buttons of a call, narrow and wide, and the one that says someone wants to switch to video.
- [ ] Message info with all four tabs.
- [ ] The tabs over the chat list, the tiles of the start screen and of a contact's info.
- [ ] Every page of the settings, and finding a setting by a word of that language.
- [ ] A group with notices in it: someone added, left, made an admin, a new name, disappearing messages.
- [ ] A notification and its buttons, the tray's menu, and the taskbar icon's list.
- [ ] Dates and times: today, yesterday, this week, last year, and the calendar in a chat's search. The clock stays as Windows has it.
- [ ] The installer, with Windows in that language.
- [ ] An account that isn't linked, WinZap closed and opened again after the language was changed, and "Same as Windows" chosen with Windows in that language.
