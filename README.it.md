# NeverFin

[English](README.md)

**La stagione è finita. La storia no.**

NeverFin è un plugin per [Jellyfin](https://jellyfin.org) 12. Quando una persona finisce la stagione di un anime, le dice:

- **da dove continuare a leggere**: capitolo e volume del manga, manhwa o light novel
- **che cosa guardare dopo**: seguiti, film e spin-off

> [!IMPORTANT]
> NeverFin è **sviluppato principalmente con AI** (Claude), diretto e provato da una persona. **Non è un progetto ufficiale di Jellyfin** e non è affiliato a Jellyfin.

> [!NOTE]
> È una versione iniziale. **La 0.1.0 controlla solo la libreria**: mostra quali serie NeverFin sa riconoscere. Le notifiche su Telegram arrivano con la 0.2.0.

## Installazione

Serve Jellyfin **12.0 o successivo**.

1. In Jellyfin apri **Pannello di controllo → Plugin → Gestisci Archivi** e aggiungi un repository:
   - nome: `NeverFin`
   - indirizzo: `https://raw.githubusercontent.com/iCosiSenpai/neverfin/main/manifest.json`
2. Torna in **Plugin**, apri **NeverFin** e premi **Installa**.
3. Riavvia Jellyfin. **NeverFin** compare nel menu del pannello di controllo, sotto **Plugin**.

## Privacy

Nessuna telemetria. NeverFin 0.1.0 non fa alcuna richiesta di rete.

## Licenza

[GPL-3.0](LICENSE)
