<p align="center"><img src="assets/banner.png" alt="NeverFin: a fox reading a book with a play button on the cover. The season is over. The story is not."></p>

<h1 align="center">NeverFin</h1>

<p align="center"><b>You finish an anime season in Jellyfin.<br>NeverFin tells you which chapter to start reading from, and what to watch next.</b></p>

<p align="center">
<a href="https://github.com/iCosiSenpai/neverfin/releases"><img alt="Latest release" src="https://img.shields.io/github/v/release/iCosiSenpai/neverfin?include_prereleases&style=flat-square&label=release&color=ff7a59&labelColor=1b1a2e"></a>
<img alt="Jellyfin 12" src="https://img.shields.io/badge/Jellyfin-12-00a4dc?style=flat-square&labelColor=1b1a2e">
<a href="https://github.com/iCosiSenpai/neverfin/actions/workflows/ci.yml"><img alt="CI" src="https://img.shields.io/github/actions/workflow/status/iCosiSenpai/neverfin/ci.yml?branch=main&style=flat-square&label=tests&labelColor=1b1a2e"></a>
<a href="LICENSE"><img alt="GPL-3.0" src="https://img.shields.io/badge/license-GPL--3.0-fff3dc?style=flat-square&labelColor=1b1a2e"></a>
<a href="https://discord.gg/4jWhecrNgd"><img alt="Discord" src="https://img.shields.io/badge/Discord-Senpai's%20Clubroom-5865f2?style=flat-square&labelColor=1b1a2e"></a>
</p>

<p align="center">
<a href="#install">Install</a> ·
<a href="#what-it-does">What it does</a> ·
<a href="#channels">Channels</a> ·
<a href="#how-it-knows">How it knows</a> ·
<a href="#privacy">Privacy</a> ·
<a href="#questions">Questions</a> ·
<a href="docs/help.md">Help</a> ·
<a href="README.it.md">Italiano</a>
</p>

<p align="center">
<a href="https://buymeacoffee.com/iCosiSenpai"><img alt="Buy Me a Coffee" src="Jellyfin.Plugin.NeverFin/Web/Site/coffee.png" height="36"></a>&nbsp;&nbsp;
<a href="https://www.paypal.com/donate/?hosted_button_id=5A4E26XC45GLQ"><img alt="PayPal" src="assets/paypal.png" height="36"></a>
</p>

<p align="center"><img src="assets/popup.png" alt="The message after the last episode of Solo Leveling, season 2. Continue reading: the manhwa, from chapter 111, 90 of 200 chapters left. Watch next: the film Beyond the System, announced. Below, the buttons Following, Already read and Not interested." width="640"></p>

The same message reaches you on **Telegram, ntfy, Discord, Slack, Gotify, Pushover, Matrix, by email or anywhere else**, and NeverFin keeps an eye on the story from then on: when a new season, a film, a spin-off or a volume is announced, dated or out, it writes to you once.

> [!IMPORTANT]
> NeverFin is **developed mainly with AI** (Claude), under the direction of a person. It is **not an official Jellyfin project** and it is not affiliated with Jellyfin.

> [!NOTE]
> This is an early version. Discord, email, Pushover, Slack and the AI services in the cloud, except DeepSeek, were not tested with real accounts yet. The [changelog](CHANGELOG.md) lists the known limits.

## Install

You need Jellyfin **12.0 or newer**.

1. In Jellyfin open **Dashboard → Plugins → Manage Repositories** and add a repository. Call it `iCosiSenpai Plugins`, with this address:

   ```
   https://raw.githubusercontent.com/iCosiSenpai/iCosiSenpai-Plugins/main/manifest.json
   ```

2. Go back to **Plugins** and choose **Available** instead of **Installed**. Open **NeverFin**, press **Install** and confirm: Jellyfin warns about every plugin that does not come from its own catalog.
3. Restart Jellyfin: on the first page of the dashboard, press **Restart**.

**It already works.** When a season ends, Jellyfin shows a line about what comes next. To get the messages on the phone too, open **NeverFin** in the dashboard menu, under **Plugins**: a short setup asks one thing at a time: your language, where to write to you, whether an AI should write the messages, and what to tell you. Every step can be left for later, and it goes on from the same point on any device.

<img src="assets/setup.png" alt="The step of the setup about the AI: an example of a message with a line written by an AI, and four services to choose from, DeepSeek, Claude, OpenAI and Ollama.">

The others in the house open your server’s address followed by `/NeverFin` and sign in with their Jellyfin account: the same pages, without the server.

### An app on the phone, if you want

NeverFin can sit among your apps, with its own icon and without a store. The last step of the setup shows how: a code to scan from the computer, or the three things to press on the phone you are holding. The notifications do not need it.

## What it does

### The whole story, not only the next season

NeverFin walks along the seasons before and after the one you finished, and picks up the films, spin-offs and OVAs (episodes made for sale, not for television) of each. Finish season three, and you still hear about the spin-off of season one. It says what is already in your library, and leaves out what you have already seen there and the films that only tell a season again.

### Always from where to read

When the sources know the exact chapter, you get it. When they do not, NeverFin still says something true that you can use: a point to start from without missing anything, or where a later season arrives. And when the anime has told the whole story, it says that there is nothing left to read.

### Your series, with what comes next

<img src="assets/app.png" alt="The same page on a computer and on a phone. Your series: Chainsaw Man and Solo Leveling. Under Solo Leveling, what comes next: chapter 111 of the manhwa and a film.">

It follows by itself the series you finish. With one press you can also add the ones you had finished before installing it, when your library says clearly which season they are. Or search for any anime, even one that is not out yet. **What comes next** answers at once, without waiting for the end of a season.

### Only what you want to hear

<img src="assets/choices.gif" alt="The page where you choose what to be told. Choosing Essential, or changing a detail, changes the example message next to it.">

Start from a profile and change what you like: an example shows at once what a message would say.

| You decide | For example |
|---|---|
| which works | other seasons, spin-offs, side stories, anything related |
| which news | announced, dated, out, arrived in your library, new volume |
| when a season is finished | at its last episode, or only when you have seen them all |
| when it arrives | at once, every day or every week, never in your quiet hours |
| how much | all of it or a few lines, and a limit of messages per day |
| where | each kind of message on the channel you prefer |

### For whoever runs the server

<img src="assets/server.png" alt="The Server tab: a list with channels, people, library, AI and the rest, each with how it is doing, and the library open next to it.">

<table>
<tr>
<td width="50%" valign="top"><img src="assets/correct.png" alt="Try and correct: what NeverFin would say about Solo Leveling, season 2, and a button to correct it."></td>
<td width="50%" valign="top">
<b>A guide for every channel</b>, one step at a time, that checks what you paste and says what is wrong.<br><br>
<b>Try and correct</b> shows what it would say about any season. If it is wrong, set the right anime, book or chapter: what you say always wins.<br><br>
<b>Series without an ID</b> are recognised by their title, now and when you add new ones. The few it is not sure about are listed: press the title, choose the anime, and it counts for every season.<br><br>
<b>An “i” next to the harder words</b> says what they mean. Everything is in English and in Italian.
</td>
</tr>
</table>

### Inside Jellyfin

- **A line on the screen** when the season ends, in the browser and in the apps that can show it.
- **The whole message in the browser**, with links and buttons like the one above, if you also install [File Transformation](https://github.com/IAmParadox27/jellyfin-plugin-file-transformation), a free plugin made by others. The steps are in **Server → Inside Jellyfin**. NeverFin finds it by itself, and works without it too.
- **A line in the description of each season**, if you turn it on: “After this season the story goes on in the manhwa, from chapter 111.” It is only added while the page is being shown: nothing is written in Jellyfin’s database.

## Channels

| Channel | Best if | What you need |
|---|---|---|
| **Telegram** | you want buttons that act under the message: for almost everyone | a bot of your own, free, in two minutes |
| ntfy | you want no account and no bot, or have an ntfy server | the free app |
| Discord, Slack | your group is already there; no buttons | a channel where you may add a webhook, an address that lets others write there |
| Email | you want to keep the messages | the mail provider you already have |
| Gotify | you already use it | your own Gotify server |
| Pushover | you already use it | the app, free for 30 days and then paid once |
| Matrix | you already talk there | one more account, only for NeverFin |
| Apprise | the service you want is not here | a [small container](docs/apprise/compose.yml), for [more than a hundred other services](https://appriseit.com/services/) |
| Webhook | something else has to happen, such as turning on a light | a program of yours that accepts web requests |

The administrator prepares a channel once, following its guide under **Server**. Then everyone chooses their own. Apprise is the exception: the administrator connects each person, because its addresses can point anywhere.

## How it knows

```mermaid
flowchart LR
  A["Season in your library<br>its ID or, without one, its title"] --> B["The anime<br>AniList"]
  B --> C["Its seasons, films and spin-offs<br>AniList"]
  B --> D["The book it comes from<br>AniList, MangaBaka"]
  D --> E["The chapter the season ends at<br>MangaUpdates"]
  C --> F(["Message"])
  E --> F
```

NeverFin follows IDs (AniList, TheTVDB, TMDB, AniDB), up to MangaUpdates, where people write down the chapter each season ends at. When a series has no ID that leads to an anime, it looks for its title on AniList and trusts it only if the title is the very same, the year agrees (or, without a year, the library says that it is animation) and nothing else fits. It never guesses: when it is not sure, it says so. It needs no AI.

<details>
<summary><b>Texts written by an AI, if you want</b></summary>
<br>

If you turn it on, an AI writes a few lines above the facts, and the line on the screen. You choose the service: Claude, OpenAI, DeepSeek, OpenCode, Ollama on your own computer or in the cloud, or anything compatible with OpenAI or Claude. Each has its guide in the setup, and under **Server → Messages written by an AI**: paste the key, and NeverFin chooses a light model, tries it and shows you what it writes. There you also see everything the AI is told.

- NeverFin finds the facts, the AI only writes. It is not told the numbers: it leaves a gap for them, and NeverFin fills it.
- Every text is checked. An invented number or link, a title that is not among the facts or a number in the wrong place, and the usual message leaves instead. The same happens when the service is slow, down or out of credit. The check cannot judge the meaning of every sentence, nor recognize every invented name, so in the messages the facts are always there, right below; the line on the screen is the only one without them.
- The text is prepared while the last episode plays, used again for everyone who finishes the same season, and there is a limit of requests per day.

</details>

## Privacy

No telemetry. NeverFin contacts only:

| Who | Why | What it sends |
|---|---|---|
| `raw.githubusercontent.com` | lists that link the IDs | nothing |
| `graphql.anilist.co`, `api.mangabaka.org`, `api.mangaupdates.com` | data about the anime and the book | their IDs, never who is watching; again from time to time for the series people follow. AniList also gets the title, and the original title, of the series and films that have no ID from AniList, AniDB, TheTVDB or TMDB, whether they are anime or not, and of animation too new for the lists. You can turn that off in **Server → Your library**. It also gets what someone writes to look for a series to follow |
| the channels you turn on: `api.telegram.org`, `ntfy.sh`, `discord.com`, `slack.com` and `hooks.slack.com`, `api.pushover.net`, your mail provider or the servers you write | deliver the messages | the messages; a webhook also gets the name of the person; the buttons on Telegram carry the ID of the person in Jellyfin and of the anime |
| the AI service, only if you turn one on: `api.anthropic.com`, `api.openai.com`, `api.deepseek.com`, `opencode.ai`, `ollama.com` or the server you write | write the text | the title in your library, the public facts about it, whether what comes next is in your library too, the language of the reader, and the tone and the instructions you wrote; never who is watching |

For each person NeverFin remembers the series they finished or added, and what they said about them (following, already read, not interested); administrators can read it too. It stays on your server.

Keys, passwords and the addresses of the people stay on your server, in the `neverfin` folder inside Jellyfin's data folder. Keys and passwords are in a file only the server's user can read and are never shown again. Everyone can delete their own data from **Help**, and **Remove all of NeverFin’s data** in **Server → Data and version** deletes everything. After uninstalling, that folder can be deleted.

The page at `/NeverFin` can be opened by anyone who reaches your Jellyfin, but it shows nothing until they sign in.

## Questions

<details>
<summary><b>What counts as finishing a season?</b></summary>
<br>

Seeing its last episode to the end, or marking it as watched. Specials do not count. If you prefer, NeverFin waits until you have seen every episode there is in the library. Each season is told once.
</details>

<details>
<summary><b>What if the anime is still airing?</b></summary>
<br>

You are only up to date, not at the end, so it stays silent. If you follow the series, it writes when there is news.
</details>

<details>
<summary><b>Will it write too much?</b></summary>
<br>

Every season and every piece of news is told once. You can have them all in one message a day or a week, set quiet hours and a limit per day, or choose fewer kinds of news.
</details>

<details>
<summary><b>Do I need an account on AniList or MangaUpdates?</b></summary>
<br>

No. No account and no key: NeverFin reads what those sites publish.
</details>

<details>
<summary><b>Does it download anything, or say where to read?</b></summary>
<br>

No. It says what comes next, and links to the page about the work on MangaUpdates, MangaBaka or AniList.
</details>

<details>
<summary><b>Does it work for series that are not anime?</b></summary>
<br>

No. Everything it knows comes from sites about anime and manga.
</details>

<details>
<summary><b>It says the wrong thing, or nothing at all</b></summary>
<br>

[The most common problems, and what to do](docs/help.md). For anything else [open an issue](https://github.com/iCosiSenpai/neverfin/issues/new/choose) or ask in [Senpai's Clubroom on Discord](https://discord.gg/4jWhecrNgd).
</details>

## Support

NeverFin is free and will stay free. If it is useful to you, you can support its author:

<p align="center">
<a href="https://buymeacoffee.com/iCosiSenpai"><img alt="Buy Me a Coffee" src="Jellyfin.Plugin.NeverFin/Web/Site/coffee.png" height="36"></a>&nbsp;&nbsp;
<a href="https://www.paypal.com/donate/?hosted_button_id=5A4E26XC45GLQ"><img alt="PayPal" src="assets/paypal.png" height="36"></a>
</p>

## Data sources

[MangaUpdates](https://www.mangaupdates.com), [AniList](https://anilist.co), [MangaBaka](https://mangabaka.org) and the ID lists of [Fribb/anime-lists](https://github.com/Fribb/anime-lists) (ODbL 1.0). Their data is for non-commercial use, belongs to them and is not included in the plugin: thank you to the people who keep it up to date.

## Development

```
dotnet test NeverFin.slnx
python3 tools/package.py
```

To add a language, copy `Jellyfin.Plugin.NeverFin/Localization/en.json`, name it after the language code (`fr.json`, `pt-BR.json`) and translate the texts. The tests check that nothing is missing. The texts whose key starts with `ai.` are regular expressions that check what an AI writes in that language: ask for help in an issue if you need it.

## License

[GPL-3.0](LICENSE). The package also contains [MailKitLite, MimeKitLite and QRCoder](THIRD-PARTY.md) (MIT), the typeface Mochiy Pop One (OFL) and the logos of Buy Me a Coffee and PayPal, which belong to them. The fox was drawn with Recraft (AI) and finished by hand.
