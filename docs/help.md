# When something is not right

[Italiano](aiuto.md)

Start from **Dashboard → Plugins → NeverFin → Server → What happened**. The last anime people finished are there, with the reason when no message left. **Try and correct**, in **Server → Your library**, says what NeverFin knows about any season, or why it stays silent.

## No message arrived

| What you see | What it means | What to do |
|---|---|---|
| nothing about that season | Jellyfin did not count the last episode as watched, or NeverFin was not installed yet | mark the last episode as not watched, then as watched, and wait a minute |
| still nothing, and **Try and correct** says it is not among the anime | the series is not an anime, or it has no ID and its title was not enough to be sure | open **Server → Your library**: if it is an anime, press its title in the list and say which. Once is enough |
| nothing, and you marked several seasons | many seasons marked together are someone tidying up, and get no message | mark only the last episode of one season |
| the season is still airing, or episodes are missing | there is no ending to talk about yet | nothing: finish it, or mark its last episode again, when the season is over and complete in your library |
| the numbering does not say which season it is | your library and AniList count the seasons in different ways | open **Server → Your library**: it is among those I cannot tell. Press its title and choose the right anime |
| a data source did not answer | AniList, MangaBaka or GitHub, where the lists of IDs are, is down | nothing: NeverFin tries again for three days |
| waiting for the chosen moment | quiet hours, a daily summary or the limit of messages per day | change it in **Notifications**, under **What to tell you** |
| nothing, and you chose to be told when you have seen every episode | one of the episodes in the library is still not marked as watched | watch it, or mark it, or go back to the last episode under **What to tell you** |
| the news is not about what you expected | you chose which works and which news to hear about | look under **What to tell you**, in the details |
| no channel is connected | nobody told NeverFin where to write | open `/NeverFin` on your Jellyfin and connect a channel. For the season you have just finished, mark its last episode as not watched, then as watched |

Each season is told once to each person, also if they watch it again.

## The message is wrong

Open **Try and correct** in **Server → Your library**, look for the season and press **Correct it**. Choose the anime from the list, or fill in only what is wrong. Your correction always wins, also after an update.

The chapter comes from [MangaUpdates](https://www.mangaupdates.com), where people write it down. If it is wrong there, correcting it there helps everybody.

**To be confirmed** means that the numbers do not match with certainty: your library may stop before the real end, or count the episodes in another way. Naming the anime takes that doubt away. When the doubt is about the chapter, write the right chapter or volume.

**“Pick it up from…: you have seen some of it, but you miss nothing”** means that nobody has written down where that season ends, but another point is certain. If you know the exact chapter, write it in the correction.

## The app cannot be installed

- With an `http://` address the browser only makes a shortcut: it opens the same page, inside the browser. An app needs an `https://` address.
- On iPhone and iPad it is done with Safari, from **Share → Add to Home Screen**. If you do not see Share, it is behind the three dots next to the address.
- The app needs your Jellyfin to be reachable from the phone. Away from home, it works if Jellyfin works.

## The page does not open

NeverFin stays on its logo, and below it there is a line with the reason.

- `element.nodeName.toLowerCase`: it is **Wipr Extra**, an extension of Safari for iPhone, iPad and Mac. It breaks pages that add plain text. NeverFin works beside it from version 0.11.4. If other parts of Jellyfin misbehave, turn it off for the address of Jellyfin: on an iPhone, the button at the left of the address.
- Any other reason: reload the page, then try without the extensions that block ads or scripts.
- `/NeverFin` after your server's address opens the same page without the rest of Jellyfin.

## Nothing appears on the screen

- The line at the end of an episode is shown by the browser and by the apps that accept messages from the server. Some do not, televisions above all. The message on the phone does not depend on it.
- The whole message needs [File Transformation](https://github.com/IAmParadox27/jellyfin-plugin-file-transformation) and a page that was reloaded after installing it.
- The line in the description of a season is off until you turn it on, and may be missing the first time a season is opened.
- When several people share the screen, nothing is shown that one of them may not see.

## Where the data is

In the folder `neverfin`, inside Jellyfin's data folder (`/config/data/neverfin` in the official container).

- `state.json`: people and their addresses, choices, corrections, series, history
- `secrets.json`: keys and passwords of the channels
- `cache`: answers of the data sources. It can be deleted

Never share the first two: with what is inside, others can write to your people.

In the official container, a backup of the whole `/config` folder saves NeverFin too; elsewhere, it is a backup of Jellyfin’s data folder, such as `/var/lib/jellyfin` on Debian. To copy only NeverFin, stop Jellyfin, then take the folder above and `Jellyfin.Plugin.NeverFin.xml` from `plugins/configurations`. It works on the same Jellyfin: a new one gives its users other IDs, and people have to connect again. If a file is damaged, NeverFin starts from empty and keeps the old one next to it, with `.broken` at the end of the name.

## Uninstall

**Remove all of NeverFin’s data** in **Server → Data and version**, if you do not want to keep it. Then **Dashboard → Plugins → NeverFin → Uninstall**, and restart. Nothing of NeverFin stays in Jellyfin's database.

## Tell me about a problem

[Open an issue](https://github.com/iCosiSenpai/neverfin/issues/new/choose) or ask on [Discord](https://discord.gg/4jWhecrNgd). The lines with `NeverFin` in **Dashboard → Logs** say the most. Read them before you paste them: they can contain names of people and titles.
