<p align="center"><img src="assets/banner.png" alt="NeverFin: a fox reading a book with a play button on the cover. The season is over. The story is not."></p>

# NeverFin

[Italiano](README.it.md)

**[Join Senpai's Clubroom on Discord](https://discord.gg/4jWhecrNgd)**: help, news and chat about every iCosiSenpai project.

NeverFin is a plugin for [Jellyfin](https://jellyfin.org) 12. When someone finishes an anime season, a message on Telegram, ntfy, Discord, by email or on [another channel](#channels) tells them:

- **where to continue reading**: the chapter and volume of the manga, manhwa or light novel, and how much is left
- **what to watch next**: sequels, films and spin-offs, and which ones are already in the library
- **what is new**, for the series they follow, which to begin with are all those they finish: announcements, dates, releases and new volumes, each one once

> **You finished Solo Leveling, season 2**
>
> **Continue reading**<br>
> [Solo Leveling](https://www.mangaupdates.com/series/6z1uqw7/solo-leveling) (manhwa)<br>
> From chapter 111<br>
> 90 of 200 chapters left, 15 volumes, complete<br>
> Also: Solo Leveling: Ragnarok (sequel), Solo Leveling: Arise (spin-off)
>
> **Watch next**<br>
> [Solo Leveling: Beyond the System](https://anilist.co/anime/213846) (sequel, film, announced)

> [!IMPORTANT]
> NeverFin is **developed mainly with AI** (Claude), under the direction of a person. It is **not an official Jellyfin project** and it is not affiliated with Jellyfin.

> [!NOTE]
> This is an early version. Discord, email, Pushover, Slack and the AI services in the cloud, except DeepSeek, were not tested with real accounts yet. The [changelog](CHANGELOG.md) lists the known limits.

## Install

You need Jellyfin **12.0 or newer**.

1. In Jellyfin open **Dashboard → Plugins → Manage Repositories** and add a repository:
   - name: `iCosiSenpai Plugins`
   - address: `https://raw.githubusercontent.com/iCosiSenpai/iCosiSenpai-Plugins/main/manifest.json`
2. Go back to **Plugins** and choose **Available** instead of **Installed**. Open **NeverFin**, press **Install** and confirm: Jellyfin warns about every plugin that does not come from its own catalog.
3. Restart Jellyfin. **NeverFin** appears in the dashboard menu, under **Plugins**.
4. The line inside Jellyfin already works. To get the messages on the phone too, open NeverFin: with Telegram you make a bot, paste its token and press Start. The rest is done for you, following the series included.
5. Send everyone else the address of their personal page: your server’s address followed by `/NeverFin`. They sign in with their Jellyfin account and choose their own channels.

<p align="center"><img src="assets/guide.png" alt="The guide in the plugin's page, at the first step: choose where the messages arrive" width="620"></p>

## Channels

| Channel | Best if | What you need |
|---|---|---|
| **Telegram** | you want buttons that act under the message: for almost everyone | a bot of your own, free, in two minutes |
| ntfy | you want no account and no bot, or have an ntfy server | the free app |
| Discord, Slack | your group is already there; no buttons | a channel where you may add webhooks |
| Email | you want to keep the messages | the mail provider you already have |
| Gotify | you already use it | your own Gotify server |
| Pushover | you already use it | the app, free for 30 days and then paid once |
| Matrix | you already talk there | one more account, only for NeverFin |
| Apprise | the service you want is not here | a [small container](docs/apprise/compose.yml), for [more than a hundred other services](https://appriseit.com/services/) |
| Webhook | something else has to happen, such as turning on a light | a program of yours that accepts web requests |

The administrator prepares a channel once, following its guide in the plugin's page. Then everyone chooses their own. Apprise is the exception: the administrator connects each person, because its addresses can point anywhere.

## Inside Jellyfin

When the season ends, a line on the screen says where the story goes on, in the browser and in the apps that can show it. Two more things are up to you:

- **The whole message in the browser**, with links and buttons, if you also install [File Transformation](https://github.com/IAmParadox27/jellyfin-plugin-file-transformation), a free plugin made by others. NeverFin finds it by itself, and works without it too.
- **A line in the description of each season**, in every app that shows it: “After this season the story goes on in the manhwa, from chapter 111.” You turn it on in the plugin’s page. It is only added while the page is being shown: nothing is written in Jellyfin’s database.

<p align="center"><img src="assets/popup.png" alt="The message in the browser after the last episode, with links, and the buttons Follow, Already read and Not interested" width="560"></p>

## How it knows

NeverFin never searches by title and never guesses. It follows IDs: from the season in Jellyfin (AniList, TheTVDB or TMDB) to the anime on AniList, to the book it comes from, to MangaUpdates, where people write down the chapter each season ends at. If a link is missing or the seasons are counted differently, the message says so.

If it is wrong all the same, **Try and correct** in the plugin’s page shows what it would say about any season and lets you set the right anime, book or chapter. What you say always wins, and the list of your corrections is there too.

It needs no AI.

Something is not right? [The most common problems, and what to do](docs/help.md).

## Texts written by an AI, if you want

If you turn it on, an AI writes a few lines above the facts, and the line on the screen. You choose the service: Claude, OpenAI, DeepSeek, OpenCode, Ollama on your own computer or in the cloud, or anything compatible with OpenAI or Claude. Each has its guide in the plugin's page, where you also see everything the AI is told.

- NeverFin finds the facts, the AI only writes. It is not told the numbers: it leaves a gap for them, and NeverFin fills it.
- Every text is checked. An invented number or link, a title that is not among the facts or a number in the wrong place, and the usual message leaves instead. The same happens when the service is slow, down or out of credit. The check cannot judge the meaning of every sentence, nor recognize every invented name, so in the messages the facts are always there, right below; the line on the screen is the only one without them.
- The text is prepared while the last episode plays, used again for everyone who finishes the same season, and there is a limit of requests per day.

## Privacy

No telemetry. NeverFin contacts only:

| Who | Why | What it sends |
|---|---|---|
| `raw.githubusercontent.com` | lists that link the IDs | nothing |
| `graphql.anilist.co`, `api.mangabaka.org`, `api.mangaupdates.com` | data about the anime and the book | their IDs, never who is watching; again from time to time for the series people follow |
| the channels you turn on: `api.telegram.org`, `ntfy.sh`, `discord.com`, `slack.com`, `api.pushover.net`, your mail provider or the servers you write | deliver the messages | the messages; a webhook also gets the name of the person; the buttons on Telegram carry the ID of the person in Jellyfin and of the anime |
| the AI service, only if you turn one on: `api.anthropic.com`, `api.openai.com`, `api.deepseek.com`, `opencode.ai`, `ollama.com` or the server you write | write the text | the title in your library, the public facts about it, whether what comes next is in your library too, the language of the reader, and the tone and the instructions you wrote; never who is watching |

For each person NeverFin remembers the series they finished and what they said about them (following, already read, not interested); administrators can read it too. It stays on your server.

Keys, passwords and the addresses of the people stay on your server, in the `neverfin` folder inside Jellyfin's data folder. Keys and passwords are in a file only the server's user can read and are never shown again. Everyone can delete their own data from their personal page, and **Remove all of NeverFin’s data** in the plugin’s page deletes everything. After uninstalling, that folder can be deleted.

The personal page can be opened by anyone who reaches your Jellyfin, but it shows nothing until they sign in.

## Data sources

[MangaUpdates](https://www.mangaupdates.com), [AniList](https://anilist.co), [MangaBaka](https://mangabaka.org) and the ID lists of [Fribb/anime-lists](https://github.com/Fribb/anime-lists) (ODbL 1.0). Their data is for non-commercial use, belongs to them and is not included in the plugin: thank you to the people who keep it up to date.

## Development

```
dotnet test NeverFin.slnx
python3 tools/package.py
```

To add a language, copy `Jellyfin.Plugin.NeverFin/Localization/en.json`, name it after the language code (`fr.json`, `pt-BR.json`) and translate the texts. The tests check that nothing is missing. The texts whose key starts with `ai.` are regular expressions that check what an AI writes in that language: ask for help in an issue if you need it.

## License

[GPL-3.0](LICENSE). The package also contains [MailKitLite, MimeKitLite and QRCoder](THIRD-PARTY.md) (MIT). The fox was drawn with Recraft (AI) and finished by hand.
