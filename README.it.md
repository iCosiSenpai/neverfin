<p align="center"><img src="assets/banner.png" alt="NeverFin: una volpe legge un libro con il simbolo play in copertina. La stagione è finita, la storia no."></p>

<h1 align="center">NeverFin</h1>

<p align="center"><b>Finisci la stagione di un anime in Jellyfin.<br>NeverFin ti dice da quale capitolo cominciare a leggere, e che cosa guardare dopo.</b></p>

<p align="center">
<a href="https://github.com/iCosiSenpai/neverfin/releases"><img alt="Latest release" src="https://img.shields.io/github/v/release/iCosiSenpai/neverfin?include_prereleases&style=flat-square&label=release&color=ff7a59&labelColor=1b1a2e"></a>
<img alt="Jellyfin 12" src="https://img.shields.io/badge/Jellyfin-12-00a4dc?style=flat-square&labelColor=1b1a2e">
<a href="https://github.com/iCosiSenpai/neverfin/actions/workflows/ci.yml"><img alt="CI" src="https://img.shields.io/github/actions/workflow/status/iCosiSenpai/neverfin/ci.yml?branch=main&style=flat-square&label=tests&labelColor=1b1a2e"></a>
<a href="LICENSE"><img alt="GPL-3.0" src="https://img.shields.io/badge/license-GPL--3.0-fff3dc?style=flat-square&labelColor=1b1a2e"></a>
<a href="https://discord.gg/4jWhecrNgd"><img alt="Discord" src="https://img.shields.io/badge/Discord-Senpai's%20Clubroom-5865f2?style=flat-square&labelColor=1b1a2e"></a>
</p>

<p align="center">
<a href="#installazione">Installazione</a> ·
<a href="#che-cosa-fa">Che cosa fa</a> ·
<a href="#canali">Canali</a> ·
<a href="#come-fa-a-saperlo">Come fa a saperlo</a> ·
<a href="#privacy">Privacy</a> ·
<a href="#domande">Domande</a> ·
<a href="docs/aiuto.md">Aiuto</a> ·
<a href="README.md">English</a>
</p>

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

Lo stesso messaggio ti arriva su **Telegram, ntfy, Discord, Slack, Gotify, Pushover, Matrix, per email o dove vuoi tu**. Da lì in poi NeverFin tiene d’occhio la storia: quando una nuova stagione, un film, uno spin-off o un volume viene annunciato, ha una data o esce, ti scrive una volta sola.

> [!IMPORTANT]
> NeverFin è **sviluppato principalmente con AI** (Claude), sotto la direzione di una persona. **Non è un progetto ufficiale di Jellyfin** e non è affiliato a Jellyfin.

> [!NOTE]
> È una versione iniziale. Discord, email, Pushover, Slack e i servizi AI nel cloud, tranne DeepSeek, non sono ancora stati provati con account veri. I limiti noti sono nel [changelog](CHANGELOG.md) (in inglese).

## Installazione

Serve Jellyfin **12.0 o successivo**.

1. In Jellyfin apri **Pannello di controllo → Plugin → Gestisci Archivi** e aggiungi un repository. Chiamalo `iCosiSenpai Plugins`, con questo indirizzo:

   ```
   https://raw.githubusercontent.com/iCosiSenpai/iCosiSenpai-Plugins/main/manifest.json
   ```

2. Torna in **Plugin** e scegli **Disponibile** al posto di **Installato**. Apri **NeverFin**, premi **Installa** e conferma: Jellyfin avvisa per ogni plugin che non viene dal suo catalogo.
3. Riavvia Jellyfin: nella prima pagina del pannello di controllo, premi **Riavvio**.

**Funziona già.** Quando una stagione finisce, Jellyfin mostra una riga su che cosa viene dopo. Per ricevere i messaggi anche sul telefono apri **NeverFin** nel menu del pannello di controllo, sotto **Plugin**, e segui la guida: con Telegram crei un bot, incolli il suo token e premi Avvia.

Gli altri hanno una pagina tutta loro, all’indirizzo del tuo server seguito da `/NeverFin`. Entrano con il loro account di Jellyfin e scelgono i propri canali.

## Che cosa fa

Le immagini sono in inglese, ma le pagine e i messaggi ci sono anche in italiano.

### Tutta la storia, non solo la stagione dopo

NeverFin percorre le stagioni prima e dopo quella che hai finito, e di ognuna raccoglie film, spin-off e OVA (episodi fatti per la vendita, non per la televisione). Se finisci la terza stagione, vieni a sapere anche dello spin-off della prima. Dice che cosa c’è già nella tua libreria, e lascia fuori ciò che lì hai già visto e i film che raccontano di nuovo una stagione.

### Le tue serie, con che cosa c’è dopo

<img src="assets/series.png" alt="Le tue serie: Chainsaw Man, Mushoku Tensei e Solo Leveling, ognuna con i pulsanti Seguila, Già letto e Non mi interessa. Sotto Solo Leveling, che cosa c’è dopo: il capitolo 111 del manhwa e un film.">

Segue da solo le serie che finisci. Con un tocco puoi aggiungere anche quelle finite prima di installarlo, quando la tua libreria dice con chiarezza che stagione sono. Oppure cerca qualsiasi anime, anche non ancora uscito. **Che cosa c’è dopo** risponde subito, senza aspettare la fine di una stagione.

### Solo quello che vuoi sapere

<img src="assets/choices.gif" alt="La pagina dove scegli che cosa sapere. Se scegli Essenziale, o cambi un dettaglio, cambia anche il messaggio di esempio accanto.">

Parti da un profilo e cambia quello che vuoi: un esempio mostra subito che cosa direbbe un messaggio.

| Decidi tu | Per esempio |
|---|---|
| quali opere | altre stagioni, spin-off, storie parallele, tutto ciò che è collegato |
| quali novità | annunciata, con una data, uscita, arrivata nella libreria, nuovo volume |
| quando una stagione è finita | all’ultimo episodio, o solo quando li hai visti tutti |
| quando arriva | subito, ogni giorno o ogni settimana, mai negli orari silenziosi |
| quanto | tutto o poche righe, e un limite di messaggi al giorno |
| dove | ogni tipo di messaggio sul canale che preferisci |

### Per chi gestisce il server

<img src="assets/home.png" alt="La panoramica nel pannello di controllo: tutto funziona, un canale, 2 persone su 3 collegate, 6 serie su 7 con un ID.">

<table>
<tr>
<td width="50%" valign="top"><img src="assets/guide.png" alt="La guida, al primo passo: Telegram, con le tre cose da fare in BotFather e il campo per il token."></td>
<td width="50%" valign="top"><img src="assets/correct.png" alt="Prova e correggi: che cosa direbbe NeverFin di Solo Leveling, stagione 2, e un pulsante per correggerlo."></td>
</tr>
<tr>
<td valign="top"><b>Una guida per ogni canale</b>, un passo alla volta, che controlla ciò che incolli e dice che cosa non va.</td>
<td valign="top"><b>Prova e correggi</b> mostra che cosa direbbe di ogni stagione. Se sbaglia, indica l’anime, l’opera o il capitolo giusto: quello che dici tu vince sempre.</td>
</tr>
</table>

### Dentro Jellyfin

- **Una riga sullo schermo** quando la stagione finisce, nel browser e nelle app che possono mostrarla.
- **Tutto il messaggio nel browser**, con link e pulsanti, se installi anche [File Transformation](https://github.com/IAmParadox27/jellyfin-plugin-file-transformation), un plugin gratuito fatto da altri. I passi sono nella pagina del plugin, in **Impostazioni**. NeverFin lo trova da solo, e funziona anche senza.
- **Una riga nella descrizione di ogni stagione**, in tutte le app che la mostrano: «Dopo questa stagione la storia continua nel libro (manhwa), dal capitolo 111.» Si accende nella pagina del plugin. Viene aggiunta solo mentre la pagina è mostrata: nella banca dati di Jellyfin non si scrive niente.

<p align="center"><img src="assets/popup.png" alt="Il messaggio nel browser dopo l’ultimo episodio, con i link e i pulsanti Seguila, Già letto e Non mi interessa" width="560"></p>

## Canali

| Canale | Il migliore se | Che cosa serve |
|---|---|---|
| **Telegram** | vuoi pulsanti che agiscono sotto il messaggio: per quasi tutti | un bot tutto tuo, gratis, in due minuti |
| ntfy | non vuoi né account né bot, o hai già un server ntfy | l’app gratuita |
| Discord, Slack | il tuo gruppo è già lì; niente pulsanti | un canale dove puoi aggiungere un webhook, cioè un indirizzo che lascia scrivere lì altri programmi |
| Email | vuoi conservare i messaggi | il fornitore di posta che hai già |
| Gotify | lo usi già | un tuo server Gotify |
| Pushover | lo usi già | l’app, gratis per 30 giorni e poi pagata una volta sola |
| Matrix | parli già lì | un account in più, solo per NeverFin |
| Apprise | il servizio che vuoi non è qui | un [piccolo container](docs/apprise/compose.yml), per [più di cento altri servizi](https://appriseit.com/services/) |
| Webhook | deve succedere altro, come accendere una luce | un tuo programma che accetta richieste web |

L’amministratore prepara un canale una volta sola, seguendo la sua guida nella pagina del plugin. Poi ognuno sceglie i suoi. Apprise è l’eccezione: è l’amministratore a collegare ogni persona, perché i suoi indirizzi possono puntare ovunque.

## Come fa a saperlo

```mermaid
flowchart LR
  A["Stagione nella tua libreria<br>ID di AniList, TheTVDB o TMDB"] --> B["L’anime<br>AniList"]
  B --> C["Stagioni, film e spin-off<br>AniList"]
  B --> D["L’opera da cui è tratto<br>AniList, MangaBaka"]
  D --> E["Il capitolo a cui finisce<br>MangaUpdates"]
  C --> F(["Messaggio"])
  E --> F
```

NeverFin non riconosce mai una stagione dal titolo e non tira a indovinare. Segue gli ID, fino a MangaUpdates, dove le persone annotano a quale capitolo finisce ogni stagione. Se manca un collegamento o le stagioni sono contate in modo diverso, il messaggio lo dice. Non serve nessuna AI.

<details>
<summary><b>Testi scritti da un’AI, se vuoi</b></summary>
<br>

Se la attivi, un’AI scrive qualche riga sopra ai dati, e la riga sullo schermo. Il servizio lo scegli tu: Claude, OpenAI, DeepSeek, OpenCode, Ollama su un tuo computer o nel cloud, oppure qualsiasi cosa compatibile con OpenAI o Claude. Ognuno ha la sua guida nella pagina del plugin, dove vedi anche tutto ciò che l’AI riceve.

- I dati li trova NeverFin, l’AI scrive soltanto. I numeri non li riceve: lascia il posto vuoto e lo riempie NeverFin.
- Ogni testo passa un controllo. Se c’è un numero o un link inventato, un titolo che non è fra i dati o un numero al posto sbagliato, parte il messaggio normale. Lo stesso se il servizio è lento, spento o senza credito. Il controllo non può giudicare il senso di ogni frase, né riconoscere ogni nome inventato: per questo nei messaggi i dati ci sono sempre, subito sotto; solo la riga sullo schermo ne è senza.
- Il testo si prepara mentre va l’ultimo episodio, vale per tutti quelli che finiscono la stessa stagione, e c’è un limite di richieste al giorno.

</details>

## Privacy

Nessuna telemetria. NeverFin contatta solo:

| Chi | Perché | Che cosa invia |
|---|---|---|
| `raw.githubusercontent.com` | elenchi che collegano gli ID | niente |
| `graphql.anilist.co`, `api.mangabaka.org`, `api.mangaupdates.com` | dati sull’anime e sull’opera | i loro ID, mai chi sta guardando; di nuovo ogni tanto per le serie seguite. AniList riceve anche il titolo scritto da chi cerca una serie da seguire |
| i canali che attivi: `api.telegram.org`, `ntfy.sh`, `discord.com`, `slack.com`, `api.pushover.net`, il tuo fornitore di posta o i server che scrivi tu | consegna dei messaggi | i messaggi; un webhook riceve anche il nome della persona; i pulsanti di Telegram contengono l’ID della persona in Jellyfin e quello dell’anime |
| il servizio AI, solo se ne attivi uno: `api.anthropic.com`, `api.openai.com`, `api.deepseek.com`, `opencode.ai`, `ollama.com` o il server che scrivi tu | scrivere il testo | il titolo nella tua libreria, i suoi dati pubblici, se anche il seguito è nella tua libreria, la lingua di chi legge, il tono e le istruzioni che hai scritto; mai chi sta guardando |

Per ogni persona NeverFin ricorda le serie finite o aggiunte e che cosa ne ha detto (la segue, già letta, non interessa); può leggerlo anche chi amministra. Resta sul tuo server.

Chiavi, password e indirizzi delle persone restano sul tuo server, nella cartella `neverfin` dentro la cartella dati di Jellyfin. Chiavi e password sono in un file che solo l’utente del server può leggere e non vengono più mostrate. Ognuno può cancellare i propri dati dalla sua pagina personale, e **Rimuovi tutti i dati di NeverFin** nella pagina del plugin cancella tutto. Dopo la disinstallazione quella cartella si può eliminare.

La pagina personale si apre a chiunque raggiunga il tuo Jellyfin, ma non mostra niente finché non si entra.

## Domande

<details>
<summary><b>Quando una stagione è finita?</b></summary>
<br>

Quando vedi l’ultimo episodio fino in fondo, o lo segni come visto. Gli speciali non contano. Se preferisci, NeverFin aspetta che tu abbia visto tutti gli episodi che ci sono in libreria. Ogni stagione si racconta una volta sola.
</details>

<details>
<summary><b>E se l’anime è ancora in corso?</b></summary>
<br>

Sei in pari, non alla fine: non dice niente. Se segui la serie, ti scrive quando c’è una novità.
</details>

<details>
<summary><b>Scriverà troppo?</b></summary>
<br>

Ogni stagione e ogni novità si racconta una volta sola. Puoi riceverle tutte in un messaggio al giorno o alla settimana, impostare orari silenziosi e un limite al giorno, o scegliere meno tipi di novità.
</details>

<details>
<summary><b>Serve un account su AniList o MangaUpdates?</b></summary>
<br>

No. Né account né chiavi: NeverFin legge ciò che quei siti pubblicano.
</details>

<details>
<summary><b>Scarica qualcosa, o dice dove leggere?</b></summary>
<br>

No. Dice che cosa viene dopo, e porta alla pagina dell’opera su MangaUpdates, MangaBaka o AniList.
</details>

<details>
<summary><b>Funziona con serie che non sono anime?</b></summary>
<br>

No. Tutto quello che sa viene da siti su anime e manga.
</details>

<details>
<summary><b>Dice una cosa sbagliata, o non dice niente</b></summary>
<br>

[I problemi più comuni e che cosa fare](docs/aiuto.md). Per il resto [apri una segnalazione](https://github.com/iCosiSenpai/neverfin/issues/new/choose) o chiedi nella [Senpai's Clubroom su Discord](https://discord.gg/4jWhecrNgd).
</details>

## Fonti dei dati

[MangaUpdates](https://www.mangaupdates.com), [AniList](https://anilist.co), [MangaBaka](https://mangabaka.org) e gli elenchi di ID di [Fribb/anime-lists](https://github.com/Fribb/anime-lists) (ODbL 1.0). I dati sono per uso non commerciale, appartengono a loro e non sono inclusi nel plugin: grazie a chi li tiene aggiornati.

## Licenza

[GPL-3.0](LICENSE). Il pacchetto contiene anche [MailKitLite, MimeKitLite e QRCoder](THIRD-PARTY.md) (MIT). La volpe è disegnata con Recraft (AI) e rifinita a mano.
