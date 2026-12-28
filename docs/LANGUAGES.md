# Adding a language

WinZap is written in English and translated into the languages in `Strings.Languages`. This is all there is to do for another one, in the order it is easiest done in. Swedish (`sv`) stands for the new one here.

## Before starting

- [ ] Somebody speaks it well and stays with it: there are about 1,900 sentences, and most versions bring new ones. What isn't translated shows in English.
- [ ] It is written from left to right. Arabic and Hebrew need the window itself turned round first, which WinZap can't do yet.
- [ ] How it counts. Mostly the code knows two forms, `1 chat` and `{0} chats`; where it has only the second, `Strings.English.cs` has the sentence with both, `"{0} {0:member|members}"`, and a language with two writes it so too. Where a language has more, the translation has them all, with the number they go by: `"{0} chats"` is `"{0} {0:чат|чата|чатов}"` in Russian. `Strings.Counts.cs` says which one a number takes, for Russian, Ukrainian, Belarusian, Serbian, Croatian, Bosnian, Polish, Czech, Slovak, Romanian, Lithuanian and Slovene; another one is a line there.
- [ ] Whether it is one country's. `pt-PT` or `zh-Hant` in `Languages` goes before `pt` or `zh` where Windows is in it, and everyone else gets the one without a country.

## The app's words

- [ ] `python tools/languages.py --new Swedish` makes `app/Strings.Swedish.cs`: every sentence, in English until it is translated in its place. The second table is what kinds of businesses are called.
- [ ] `app/Strings.cs`: the language in `Languages`, its tables in `TableOf` and `CategoriesOf`, the culture its days, months and numbers come from in `CultureOf`, in `Dates` how a date is put together, where it isn't "5 May 2023", and in `Day` where the day of the week stands.
- [ ] `python tools/languages.py` finds nothing missing, nothing there twice, the same `{0}` and `*bold*` in all, and as many forms after every number. GitHub runs it on a pull request too.

While translating:

- What WhatsApp has a name for is called what WhatsApp calls it on a phone in that language (*Linked devices*, *View once*), and what Windows has a name for, what Windows calls it. People look for that very word.
- One way to speak to people all through, WhatsApp's: Turkish says "siz", French "vous", Russian "вы", Indonesian "Anda", German "du", Dutch "je", Spanish and Italian "tú" and "tu", Polish "ty", Portuguese "você", which Portugal's leaves to the verb. One country's words all through as well: the Spanish is Latin America's ("computadora"), the Portuguese Brazil's ("celular"), beside Portugal's own ("telemóvel").
- `Video|call` is "Video" where it is said of a call. The part after the line is not shown. `{0} joined|several` is for "Ada and Bora joined".
- Some sentences are put together from two: those that begin or end with a space, and "You can update your {0} in Settings." with "default message timer" in it. Read them as one.
- The words in lower case that no one sees ("blue ticks", "disk space clean") are what a setting is found by. Write what people would type, rather than a translation.

## What isn't in the table

- [ ] "Created in May 2023": `Format.InMonth`, for a language that puts an ending on the year or the month, as Turkish does.
- [ ] How long a chat is muted, with capitals as WhatsApp has them: `MuteLength` in `MainWindow.Communities.cs`, where it is so in Turkish.
- [ ] `LinkSite.cs` takes the name and the words out of a post's title as Instagram and X write it, in English and Turkish. Worth adding if they write it in another way.

The groups' notices ("Ada added Bora") are in the table with everything else. The archive keeps them in English and they are translated as they are shown, never in the engine.

## Emoji and countries

- [ ] `app/Assets/Emoji/sv.tsv`, from Unicode CLDR and made as `tr.tsv` is. Emoji are found by it, and the countries of the phone number box are called what their flags are called in it.

## The installer and the releases

- [ ] `installer/src/i18n.rs`: its words, and the number Windows has for the language in `detect` (one country's by the whole number, before the others).
- [ ] `docs/releases/<version>.sv.md` with each release from then on. The build takes it by its name, and WinZap shows it when it offers the update.
- [ ] The README, where it names the languages, and the list in `.github/ISSUE_TEMPLATE/translation.yml`, where people say what sounds wrong.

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
