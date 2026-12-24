<p align="center"><img src="assets/banner.png" alt="NeverFin: una volpe legge un libro con il simbolo play in copertina. La stagione è finita, la storia no."></p>

# NeverFin

[English](README.md)

**[Entra nella Senpai's Clubroom su Discord](https://discord.gg/4jWhecrNgd)**: aiuto, novità e chiacchiere su tutti i progetti di iCosiSenpai.

NeverFin è un plugin per [Jellyfin](https://jellyfin.org) 12. Quando una persona finisce la stagione di un anime, un messaggio sul telefono le dice:

- **da dove continuare a leggere**: capitolo e volume del manga, manhwa o light novel, e quanto resta
- **che cosa guardare dopo**: seguiti, film e spin-off, e quali sono già in libreria

> **Hai finito Solo Leveling, stagione 2**
>
> **Continua a leggere**<br>
> [Solo Leveling](https://www.mangaupdates.com/series/6z1uqw7/solo-leveling) (manhwa)<br>
> Dal capitolo 111<br>
> Restano 90 capitoli su 200, 15 volumi, opera conclusa<br>
> Altro da leggere: Solo Leveling: Ragnarok (seguito), Solo Leveling: Arise (spin-off)
>
> **Da guardare**<br>
> [Solo Leveling: Beyond the System](https://anilist.co/anime/213846) (seguito, film, annunciato)

> [!IMPORTANT]
> NeverFin è **sviluppato principalmente con AI** (Claude), sotto la direzione di una persona. **Non è un progetto ufficiale di Jellyfin** e non è affiliato a Jellyfin.

> [!NOTE]
> È una versione iniziale. Telegram è stato provato con un server simulato, non ancora con quello vero. I limiti noti sono nel [changelog](CHANGELOG.md) (in inglese).

## Installazione

Serve Jellyfin **12.0 o successivo**.

1. In Jellyfin apri **Pannello di controllo → Plugin → Gestisci Archivi** e aggiungi un repository:
   - nome: `iCosiSenpai Plugins`
   - indirizzo: `https://raw.githubusercontent.com/iCosiSenpai/iCosiSenpai-Plugins/main/manifest.json`
2. Torna in **Plugin** e scegli **Disponibile** al posto di **Installato**. Apri **NeverFin**, premi **Installa** e conferma: Jellyfin avvisa per ogni plugin che non viene dal suo catalogo.
3. Riavvia Jellyfin. **NeverFin** compare nel menu del pannello di controllo, sotto **Plugin**.
4. Aprilo e segui la guida: crea con te il bot Telegram, collega un telefono e manda un messaggio di prova. Bastano circa tre minuti.

## Come fa a saperlo

NeverFin non cerca mai per titolo e non tira a indovinare. Segue gli ID: dalla stagione in Jellyfin (AniList, TheTVDB o TMDB) all’anime su AniList, all’opera da cui è tratto, a MangaUpdates, dove le persone annotano a quale capitolo finisce ogni stagione. Se manca un collegamento o le stagioni sono contate in modo diverso, il messaggio lo dice.

Non serve nessuna AI.

## Privacy

Nessuna telemetria. NeverFin contatta solo:

| Chi | Perché | Che cosa invia |
|---|---|---|
| `raw.githubusercontent.com` | elenchi che collegano gli ID | niente |
| `graphql.anilist.co`, `api.mangabaka.org`, `api.mangaupdates.com` | dati sull’anime e sull’opera | i loro ID, mai chi sta guardando |
| `api.telegram.org` | consegna dei messaggi | i messaggi, con il tuo bot |

Il token del bot e le chat collegate restano sul tuo server, nella cartella `neverfin` dentro la cartella dati di Jellyfin. Il token è in un file che solo l’utente del server può leggere e non viene più mostrato. **Rimuovi tutto** nella pagina del plugin li cancella. Dopo la disinstallazione quella cartella si può eliminare.

## Fonti dei dati

[MangaUpdates](https://www.mangaupdates.com), [AniList](https://anilist.co), [MangaBaka](https://mangabaka.org) e gli elenchi di ID di [Fribb/anime-lists](https://github.com/Fribb/anime-lists) (ODbL 1.0). I dati sono per uso non commerciale, appartengono a loro e non sono inclusi nel plugin: grazie a chi li tiene aggiornati.

## Licenza

[GPL-3.0](LICENSE). Il pacchetto contiene anche [QRCoder](THIRD-PARTY.md) (MIT). La volpe è disegnata con Recraft (AI) e rifinita a mano.
