<p align="center"><img src="assets/banner.png" alt="NeverFin: una volpe legge un libro con il simbolo play in copertina. La stagione è finita, la storia no."></p>

# NeverFin

[English](README.md)

**[Entra nella Senpai's Clubroom su Discord](https://discord.gg/4jWhecrNgd)**: aiuto, novità e chiacchiere su tutti i progetti di iCosiSenpai.

NeverFin è un plugin per [Jellyfin](https://jellyfin.org) 12. Quando una persona finisce la stagione di un anime, un messaggio su Telegram, ntfy, Discord, per email o su [un altro canale](#canali) le dice:

- **da dove continuare a leggere**: capitolo e volume del manga, manhwa o light novel, e quanto resta
- **che cosa guardare dopo**: seguiti, film e spin-off, e quali sono già in libreria
- **che cosa c’è di nuovo**, per le serie che segue, all’inizio tutte quelle che finisce: annunci, date, uscite e nuovi volumi, ognuno una volta sola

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
> È una versione iniziale. Discord, email, Pushover, Slack e i servizi AI nel cloud, tranne DeepSeek, non sono ancora stati provati con account veri. I limiti noti sono nel [changelog](CHANGELOG.md) (in inglese).

## Installazione

Serve Jellyfin **12.0 o successivo**.

1. In Jellyfin apri **Pannello di controllo → Plugin → Gestisci Archivi** e aggiungi un repository:
   - nome: `iCosiSenpai Plugins`
   - indirizzo: `https://raw.githubusercontent.com/iCosiSenpai/iCosiSenpai-Plugins/main/manifest.json`
2. Torna in **Plugin** e scegli **Disponibile** al posto di **Installato**. Apri **NeverFin**, premi **Installa** e conferma: Jellyfin avvisa per ogni plugin che non viene dal suo catalogo.
3. Riavvia Jellyfin. **NeverFin** compare nel menu del pannello di controllo, sotto **Plugin**.
4. La riga dentro Jellyfin funziona già. Per ricevere i messaggi anche sul telefono apri NeverFin: con Telegram crei un bot, incolli il suo token e premi Avvia. Al resto pensa lui, anche a seguire le serie.
5. Agli altri manda l’indirizzo della loro pagina personale: quello del tuo server seguito da `/NeverFin`. Entrano con il loro account di Jellyfin e scelgono i propri canali.

## Canali

| Canale | Il migliore se | Che cosa serve |
|---|---|---|
| **Telegram** | vuoi pulsanti che agiscono sotto il messaggio: per quasi tutti | un bot tutto tuo, gratis, in due minuti |
| ntfy | non vuoi né account né bot, o hai già un server ntfy | l’app gratuita |
| Discord, Slack | il tuo gruppo è già lì; niente pulsanti | un canale dove puoi aggiungere webhook |
| Email | vuoi conservare i messaggi | il fornitore di posta che hai già |
| Gotify | lo usi già | un tuo server Gotify |
| Pushover | lo usi già | l’app, gratis per 30 giorni e poi pagata una volta sola |
| Matrix | parli già lì | un account in più, solo per NeverFin |
| Apprise | il servizio che vuoi non è qui | un [piccolo container](docs/apprise/compose.yml), per [più di cento altri servizi](https://appriseit.com/services/) |
| Webhook | deve succedere altro, come accendere una luce | un tuo programma che accetta richieste web |

L’amministratore prepara un canale una volta sola, seguendo la sua guida nella pagina del plugin. Poi ognuno sceglie i suoi. Apprise è l’eccezione: è l’amministratore a collegare ogni persona, perché i suoi indirizzi possono puntare ovunque.

## Dentro Jellyfin

Quando la stagione finisce, una riga sullo schermo dice da dove continua la storia, nel browser e nelle app che possono mostrarla. Altre due cose le decidi tu:

- **Tutto il messaggio nel browser**, con link e pulsanti, se installi anche [File Transformation](https://github.com/IAmParadox27/jellyfin-plugin-file-transformation), un plugin gratuito fatto da altri. NeverFin lo trova da solo, e funziona anche senza.
- **Una riga nella descrizione di ogni stagione**, in tutte le app che la mostrano: «Dopo questa stagione la storia continua nel libro (manhwa), dal capitolo 111.» Si accende nella pagina del plugin. Viene aggiunta solo mentre la pagina è mostrata: nella banca dati di Jellyfin non si scrive niente.

<p align="center"><img src="assets/popup.png" alt="Il messaggio nel browser dopo l’ultimo episodio, con i link e i pulsanti Seguila, Già letto e Non mi interessa" width="560"></p>

## Come fa a saperlo

NeverFin non cerca mai per titolo e non tira a indovinare. Segue gli ID: dalla stagione in Jellyfin (AniList, TheTVDB o TMDB) all’anime su AniList, all’opera da cui è tratto, a MangaUpdates, dove le persone annotano a quale capitolo finisce ogni stagione. Se manca un collegamento o le stagioni sono contate in modo diverso, il messaggio lo dice.

Se sbaglia lo stesso, **Prova e correggi** nella pagina del plugin mostra che cosa direbbe di ogni stagione e permette di indicare l’anime, l’opera o il capitolo giusto. Quello che dici tu vince sempre, e lì trovi anche l’elenco delle tue correzioni.

Non serve nessuna AI.

Qualcosa non va? [I problemi più comuni e che cosa fare](docs/help.md) (in inglese).

## Testi scritti da un’AI, se vuoi

Se la attivi, un’AI scrive qualche riga sopra ai dati, e la riga sullo schermo. Il servizio lo scegli tu: Claude, OpenAI, DeepSeek, OpenCode, Ollama su un tuo computer o nel cloud, oppure qualsiasi cosa compatibile con OpenAI o Claude. Ognuno ha la sua guida nella pagina del plugin, dove vedi anche tutto ciò che l’AI riceve.

- I dati li trova NeverFin, l’AI scrive soltanto. I numeri non li riceve: lascia il posto vuoto e lo riempie NeverFin.
- Ogni testo passa un controllo. Se c’è un numero o un link inventato, un titolo che non è fra i dati o un numero al posto sbagliato, parte il messaggio normale. Lo stesso se il servizio è lento, spento o senza credito. Il controllo non può giudicare il senso di ogni frase, né riconoscere ogni nome inventato: per questo nei messaggi i dati ci sono sempre, subito sotto; solo la riga sullo schermo ne è senza.
- Il testo si prepara mentre va l’ultimo episodio, vale per tutti quelli che finiscono la stessa stagione, e c’è un limite di richieste al giorno.

## Privacy

Nessuna telemetria. NeverFin contatta solo:

| Chi | Perché | Che cosa invia |
|---|---|---|
| `raw.githubusercontent.com` | elenchi che collegano gli ID | niente |
| `graphql.anilist.co`, `api.mangabaka.org`, `api.mangaupdates.com` | dati sull’anime e sull’opera | i loro ID, mai chi sta guardando; di nuovo ogni tanto per le serie seguite |
| i canali che attivi: `api.telegram.org`, `ntfy.sh`, `discord.com`, `slack.com`, `api.pushover.net`, il tuo fornitore di posta o i server che scrivi tu | consegna dei messaggi | i messaggi; un webhook riceve anche il nome della persona; i pulsanti di Telegram contengono l’ID della persona in Jellyfin e quello dell’anime |
| il servizio AI, solo se ne attivi uno: `api.anthropic.com`, `api.openai.com`, `api.deepseek.com`, `opencode.ai`, `ollama.com` o il server che scrivi tu | scrivere il testo | il titolo nella tua libreria, i suoi dati pubblici, se anche il seguito è nella tua libreria, la lingua di chi legge, il tono e le istruzioni che hai scritto; mai chi sta guardando |

Per ogni persona NeverFin ricorda le serie finite e che cosa ne ha detto (la segue, già letta, non interessa); può leggerlo anche chi amministra. Resta sul tuo server.

Chiavi, password e indirizzi delle persone restano sul tuo server, nella cartella `neverfin` dentro la cartella dati di Jellyfin. Chiavi e password sono in un file che solo l’utente del server può leggere e non vengono più mostrate. Ognuno può cancellare i propri dati dalla sua pagina personale, e **Rimuovi tutti i dati di NeverFin** nella pagina del plugin cancella tutto. Dopo la disinstallazione quella cartella si può eliminare.

La pagina personale si apre a chiunque raggiunga il tuo Jellyfin, ma non mostra niente finché non si entra.

## Fonti dei dati

[MangaUpdates](https://www.mangaupdates.com), [AniList](https://anilist.co), [MangaBaka](https://mangabaka.org) e gli elenchi di ID di [Fribb/anime-lists](https://github.com/Fribb/anime-lists) (ODbL 1.0). I dati sono per uso non commerciale, appartengono a loro e non sono inclusi nel plugin: grazie a chi li tiene aggiornati.

## Licenza

[GPL-3.0](LICENSE). Il pacchetto contiene anche [MailKitLite, MimeKitLite e QRCoder](THIRD-PARTY.md) (MIT). La volpe è disegnata con Recraft (AI) e rifinita a mano.
