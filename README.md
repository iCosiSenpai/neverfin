# NeverFin

[Italiano](README.it.md)

**The season is over. The story is not.**

NeverFin is a plugin for [Jellyfin](https://jellyfin.org) 12. When someone finishes an anime season, it tells them:

- **where to continue reading**: the chapter and volume of the manga, manhwa or light novel
- **what to watch next**: sequels, films and spin-offs

> [!IMPORTANT]
> NeverFin is **developed mainly with AI** (Claude), under the direction of a person. It is **not an official Jellyfin project** and it is not affiliated with Jellyfin.

> [!NOTE]
> This is an early version. **0.1.0 only checks your library**: it shows which series have an ID that NeverFin will be able to use. Notifications on Telegram come with 0.2.0.

## Install

You need Jellyfin **12.0 or newer**.

1. In Jellyfin open **Dashboard → Plugins → Manage Repositories** and add a repository:
   - name: `NeverFin`
   - address: `https://raw.githubusercontent.com/iCosiSenpai/neverfin/main/manifest.json`
2. Go back to **Plugins** and choose **Available** instead of **Installed**. Open **NeverFin**, press **Install** and confirm: Jellyfin warns about every plugin that does not come from its own catalog.
3. Restart Jellyfin. **NeverFin** appears in the dashboard menu, under **Plugins**.

## Privacy

No telemetry. NeverFin 0.1.0 makes no network requests at all.

## Data sources

Not used yet in 0.1.0. From 0.2.0 the information will come from [MangaUpdates](https://www.mangaupdates.com), [AniList](https://anilist.co), [MangaBaka](https://mangabaka.org) and the ID lists of [Fribb/anime-lists](https://github.com/Fribb/anime-lists).

## Development

```
dotnet test NeverFin.slnx
python3 tools/package.py
```

To add a language, copy `Jellyfin.Plugin.NeverFin/Localization/en.json`, name it after the language code (`fr.json`, `pt-BR.json`) and translate the texts. The tests check that nothing is missing.

## License

[GPL-3.0](LICENSE)
