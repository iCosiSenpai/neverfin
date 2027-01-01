# Quando qualcosa non va

[English](help.md)

Parti da **Pannello di controllo → Plugin → NeverFin → Gestione → Che cosa è successo**. Ci sono gli ultimi anime finiti dalle persone, con il motivo quando non è partito nessun messaggio. **Prova e correggi**, in **Gestione → La tua libreria**, dice che cosa sa NeverFin di una stagione qualsiasi, o perché resta in silenzio.

## Non è arrivato nessun messaggio

| Che cosa vedi | Che cosa vuol dire | Che cosa fare |
|---|---|---|
| niente su quella stagione | per Jellyfin l’ultimo episodio non è visto, o NeverFin non era ancora installato | segna l’ultimo episodio come non visto, poi come visto, e aspetta un minuto |
| ancora niente, e **Prova e correggi** dice che non la trova fra gli anime | la serie non è un anime, oppure non ha un ID e il titolo non è bastato per essere sicuri | apri **Gestione → La tua libreria**: se è un anime, premi il suo titolo nell’elenco e indica quale. Basta una volta |
| niente, e hai segnato più stagioni | tante stagioni segnate insieme vogliono dire che stai riordinando: non parte nessun messaggio | segna solo l’ultimo episodio di una stagione |
| la stagione è ancora in corso, o mancano episodi | non c’è ancora un finale di cui parlare | niente: finiscila, o segna di nuovo il suo ultimo episodio, quando sarà conclusa e completa nella tua libreria |
| la numerazione non dice quale stagione sia | la tua libreria e AniList contano le stagioni in modo diverso | apri **Gestione → La tua libreria**: è fra quelle che non so distinguere. Premi il suo titolo e scegli l’anime giusto |
| una fonte dei dati non ha risposto | AniList, MangaBaka o GitHub, dove stanno gli elenchi degli ID, non funziona | niente: NeverFin riprova per tre giorni |
| aspetta il momento scelto | orari silenziosi, un riepilogo al giorno o il limite di messaggi al giorno | cambialo in **Notifiche**, sotto **Che cosa dirti** |
| niente, e hai scelto di saperlo quando hai visto tutti gli episodi | uno degli episodi in libreria non risulta ancora visto | guardalo, o segnalo, o torna all’ultimo episodio in **Che cosa dirti** |
| le novità non sono quelle che ti aspettavi | hai scelto di quali opere e di quali novità sapere | guarda in **Che cosa dirti**, nei dettagli |
| nessun canale collegato | nessuno ha detto a NeverFin dove scrivere | apri `/NeverFin` sul tuo Jellyfin e collega un canale. Per la stagione appena finita, segna il suo ultimo episodio come non visto, poi come visto |

Ogni stagione si racconta una volta sola a ogni persona, anche se la riguarda.

## Il messaggio è sbagliato

Apri **Prova e correggi** in **Gestione → La tua libreria**, cerca la stagione e premi **Correggi**. Scegli l’anime dall’elenco, oppure compila solo ciò che è sbagliato. La tua correzione vince sempre, anche dopo un aggiornamento.

Il capitolo viene da [MangaUpdates](https://www.mangaupdates.com), dove lo scrivono le persone. Se lì è sbagliato, correggerlo lì aiuta tutti.

**Da confermare** vuol dire che i numeri non tornano con certezza: la tua libreria potrebbe fermarsi prima della vera fine, o contare gli episodi in un altro modo. Indicare l’anime toglie questo dubbio. Quando il dubbio è sul capitolo, scrivi il capitolo o il volume giusto.

**«Riparti da…: qualcosa l’hai già visto, ma non perdi niente»** vuol dire che nessuno ha annotato dove finisce quella stagione, ma un altro punto è certo. Se sai il capitolo esatto, scrivilo nella correzione.

## L’app non si installa

- Con un indirizzo `http://` il browser crea solo un collegamento: apre la stessa pagina, ma dentro il browser. Per un’app serve un indirizzo `https://`.
- Su iPhone e iPad si fa con Safari, da **Condividi → Aggiungi alla schermata Home**. Se non vedi Condividi, è dietro i tre puntini accanto all’indirizzo.
- L’app ha bisogno che il telefono raggiunga il tuo Jellyfin. Fuori casa funziona se funziona Jellyfin.

## La pagina non si apre

NeverFin resta sul logo, e sotto c’è una riga con il motivo.

- `element.nodeName.toLowerCase`: è **Wipr Extra**, un’estensione di Safari per iPhone, iPad e Mac. Rompe le pagine che aggiungono testo semplice. NeverFin ci convive dalla versione 0.11.4. Se altre parti di Jellyfin si comportano male, disattivala per l’indirizzo di Jellyfin: su iPhone, dal pulsante a sinistra dell’indirizzo.
- Un altro motivo: ricarica la pagina, poi prova senza le estensioni che bloccano pubblicità o script.
- `/NeverFin` dopo l’indirizzo del tuo server apre la stessa pagina senza il resto di Jellyfin.

## Sullo schermo non compare niente

- La riga alla fine di un episodio la mostrano il browser e le app che accettano messaggi dal server. Alcune non lo fanno, soprattutto sui televisori. Il messaggio sul telefono non dipende da questo.
- Per il messaggio intero servono [File Transformation](https://github.com/IAmParadox27/jellyfin-plugin-file-transformation) e una pagina ricaricata dopo averlo installato.
- La riga nella descrizione di una stagione è spenta finché non la accendi, e può mancare la prima volta che apri una stagione.
- Quando più persone guardano insieme, non compare niente che una di loro non possa vedere.

## Dove sono i dati

Nella cartella `neverfin`, dentro la cartella dei dati di Jellyfin (`/config/data/neverfin` nel container ufficiale).

- `state.json`: persone e loro indirizzi, scelte, correzioni, serie, storico
- `secrets.json`: chiavi e password dei canali
- `cache`: risposte delle fonti dei dati. Si può cancellare

Non dare a nessuno i primi due: con quello che contengono, altri possono scrivere alle tue persone.

Nel container ufficiale, una copia di tutta la cartella `/config` salva anche NeverFin; altrove, lo fa una copia della cartella dei dati di Jellyfin, come `/var/lib/jellyfin` su Debian. Per copiare solo NeverFin, ferma Jellyfin, poi prendi la cartella qui sopra e `Jellyfin.Plugin.NeverFin.xml` da `plugins/configurations`. Vale per lo stesso Jellyfin: uno nuovo dà altri ID ai suoi utenti, e le persone devono collegarsi di nuovo. Se un file è rovinato, NeverFin riparte da vuoto e tiene lì accanto quello vecchio, con `.broken` alla fine del nome.

## Disinstallare

Se non vuoi tenere i dati, premi **Rimuovi tutti i dati di NeverFin** in **Gestione → Dati e versione**. Poi **Pannello di controllo → Plugin → NeverFin → Disinstalla**, e riavvia. Nella banca dati di Jellyfin non resta niente di NeverFin.

## Raccontami un problema

[Apri una segnalazione](https://github.com/iCosiSenpai/neverfin/issues/new/choose) o chiedi su [Discord](https://discord.gg/4jWhecrNgd). Le righe con `NeverFin` in **Pannello di controllo → Log** dicono più di tutto. Leggile prima di incollarle: possono contenere nomi di persone e titoli.
