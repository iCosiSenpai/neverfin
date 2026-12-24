<p align="center"><img src="assets/banner.png" alt="NeverFin: a fox reading a book with a play button on the cover. The season is over. The story is not."></p>

# NeverFin

[Italiano](README.it.md)

**[Join Senpai's Clubroom on Discord](https://discord.gg/4jWhecrNgd)**: help, news and chat about every iCosiSenpai project.

NeverFin is a plugin for [Jellyfin](https://jellyfin.org) 12. When someone finishes an anime season, a message on their phone tells them:

- **where to continue reading**: the chapter and volume of the manga, manhwa or light novel, and how much is left
- **what to watch next**: sequels, films and spin-offs, and which ones are already in the library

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
> This is an early version. Telegram was tested with a simulated server, not with the real one yet. The [changelog](CHANGELOG.md) lists the known limits.

## Install

You need Jellyfin **12.0 or newer**.

1. In Jellyfin open **Dashboard → Plugins → Manage Repositories** and add a repository:
   - name: `iCosiSenpai Plugins`
   - address: `https://raw.githubusercontent.com/iCosiSenpai/iCosiSenpai-Plugins/main/manifest.json`
2. Go back to **Plugins** and choose **Available** instead of **Installed**. Open **NeverFin**, press **Install** and confirm: Jellyfin warns about every plugin that does not come from its own catalog.
3. Restart Jellyfin. **NeverFin** appears in the dashboard menu, under **Plugins**.
4. Open it and follow the guide: it creates your Telegram bot with you, links a phone and sends a test message. It takes about three minutes.

<p align="center"><img src="assets/guide.png" alt="The guide in the plugin's page, at the first step: create your Telegram bot" width="620"></p>

## How it knows

NeverFin never searches by title and never guesses. It follows IDs: from the season in Jellyfin (AniList, TheTVDB or TMDB) to the anime on AniList, to the book it comes from, to MangaUpdates, where people write down the chapter each season ends at. If a link is missing or the seasons are counted differently, the message says so.

It needs no AI.

## Privacy

No telemetry. NeverFin contacts only:

| Who | Why | What it sends |
|---|---|---|
| `raw.githubusercontent.com` | lists that link the IDs | nothing |
| `graphql.anilist.co`, `api.mangabaka.org`, `api.mangaupdates.com` | data about the anime and the book | their IDs, never who is watching |
| `api.telegram.org` | delivers the messages | the messages, through your own bot |

The bot's token and the linked chats stay on your server, in the `neverfin` folder inside Jellyfin's data folder. The token is in a file only the server's user can read and is never shown again. **Remove everything** in the plugin’s page deletes them. After uninstalling, that folder can be deleted.

## Data sources

[MangaUpdates](https://www.mangaupdates.com), [AniList](https://anilist.co), [MangaBaka](https://mangabaka.org) and the ID lists of [Fribb/anime-lists](https://github.com/Fribb/anime-lists) (ODbL 1.0). Their data is for non-commercial use, belongs to them and is not included in the plugin: thank you to the people who keep it up to date.

## Development

```
dotnet test NeverFin.slnx
python3 tools/package.py
```

To add a language, copy `Jellyfin.Plugin.NeverFin/Localization/en.json`, name it after the language code (`fr.json`, `pt-BR.json`) and translate the texts. The tests check that nothing is missing.

## License

[GPL-3.0](LICENSE). The package also contains [QRCoder](THIRD-PARTY.md) (MIT). The fox was drawn with Recraft (AI) and finished by hand.
