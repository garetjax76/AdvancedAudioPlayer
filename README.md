# AAP - Advanced Audio Player

> **English** — A Windows audio player and editor that also plays and rips audio CDs: instant waveform, non-destructive editing,
> playlists, playback speed without pitch change, A-B repeat, batch conversion to WAV, AIFF, FLAC, MP3, M4A and WMA.
> The interface is in English and Italian. Download **AdvancedAudioPlayer-win-Setup.exe** from the
> [latest release](https://github.com/garetjax76/AdvancedAudioPlayer/releases/latest). To translate AAP into your language, see
> [languages/README.md](languages/README.md): one text file, no programming.

Lettore ed editor audio per Windows: si sfogliano le cartelle, la forma d'onda compare subito e la
riproduzione parte immediatamente. Legge anche i **CD audio** direttamente dall'unità (con CD-Text e rip in ogni formato).
C# / .NET 10 / WPF, solo Windows.

- Albero in stile Esplora risorse con i file audio, playlist (M3U8, ripetizione, ordinamento, tracce CD)
- Forma d'onda con montaggio non distruttivo: dividi, unisci, sposta e accorcia le clip, taglia/copia/incolla, annulla/ripeti
- Velocità 0.25x–2x senza cambiare intonazione, ripetizione A-B
- Salvataggio e conversione di gruppo in WAV, AIFF, FLAC, MP3, M4A (AAC), WMA
- In italiano e in inglese; per altre lingue basta un file di testi in una cartella, da **Strumenti → Lingua** ([languages/README.md](languages/README.md))
- Integrazione con Windows: AutoPlay dei CD audio, "Apri con", istanza singola

## Installazione

Scarica **AdvancedAudioPlayer-win-Setup.exe** dall'ultima [release](https://github.com/garetjax76/AdvancedAudioPlayer/releases/latest)
e avvialo: AAP si installa per l'utente corrente (senza diritti di amministratore) e, se manca, scarica il .NET 10 Desktop Runtime.
Gli aggiornamenti arrivano da soli: all'avvio compare il pulsante verde **"Aggiorna a …"** quando su GitHub c'è una versione nuova
(oppure menu **? → Controlla aggiornamenti…**). Si disinstalla da Impostazioni → App.

Il programma non è firmato digitalmente: al primo avvio Windows può mostrare "Windows ha protetto il PC" → "Ulteriori informazioni" → "Esegui comunque".

## Build ed esecuzione

Richiede il [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0).

```bash
dotnet build CdWavePlayer.slnx
dotnet run --project src/CdWave.Player
dotnet run --project tools/CdProbe -- E
```

## Struttura

| Percorso | Cosa fa |
|---|---|
| `src/CdWave.Core/Cd/CdDrive.cs` | Apre `\\.\E:`, legge la TOC (`IOCTL_CDROM_READ_TOC`), il CD-Text (`IOCTL_CDROM_READ_TOC_EX`, formato 5) e i settori audio grezzi (`IOCTL_CDROM_RAW_READ`). |
| `src/CdWave.Core/Cd/CdText.cs` | Decodifica i pacchetti CD-Text da 18 byte: titolo e artista del disco e di ogni traccia. |
| `src/CdWave.Core/Cd/CdTrackCache.cs` | Legge in background tutta la traccia a blocchi da 27 settori, partendo dal punto di seek; si può sospendere e riprendere. |
| `src/CdWave.Core/Audio/` | Sorgenti audio ad accesso casuale: file decodificato in background a blocchi da 4 MB (`DecodingAudioSource`), traccia CD (`CdAudioSource`), audio in memoria per gli appunti (`MemoryAudioSource`), silenzio. |
| `src/CdWave.Core/Editing/` | Montaggio non distruttivo a clip: `Clip`, `TimelineLayout` (versione immutabile: dividi, unisci, sposta/accorcia le clip, sposta il punto di divisione, taglia/incolla), `EditTimeline` (annulla/ripeti), `TimelineWaveStream` (riproduzione con ripetizione A-B esatta al campione). |
| `src/CdWave.Core/Localization/`, `languages/` | I testi del programma, un file JSON per lingua, inclusi o letti dalla cartella dell'utente (`LanguageFiles`): `L.T("chiave")` nel codice, `{local:T chiave}` nelle finestre, `L.N` per i plurali. |
| `src/CdWave.Core/Playback/` | `TimeStretchSampleProvider`: velocità variabile con intonazione invariata (WSOLA). |
| `src/CdWave.Core/Peaks/` | `PeakData`: min/max per blocco, riempibile in qualsiasi ordine mentre i dati arrivano. |
| `src/CdWave.Player/Browser/` | Albero in stile Esplora risorse (Accesso rapido, Questo PC, CD) con i file audio e le tracce CD come foglie, barra degli indirizzi, menu del tasto destro, trascinamento. Segue le modifiche fatte fuori dal programma senza chiudere rami né perdere la selezione. |
| `src/CdWave.Player/Playlists/` | Playlist: aggiungi file/cartelle/CD, rimuovi, sposta, svuota, carica/salva M3U8 (tracce CD come `cdda://E:/3`; i brani si ritrovano anche su un altro PC), ripetizione nessuna/brano/playlist. |
| `src/CdWave.Player/Shell/` | Shell di Windows: icone, nomi, tipi di file, durata, tag (titolo, artista, album, anno, traccia, genere), Accesso rapido, "Proprietà", impostazioni di Esplora; `FolderChanges` avvisa quando file, cartelle e unità cambiano. |
| `src/CdWave.Player/CdLibrary.cs` | Lettori e tracce CD condivisi: una lettura alla volta, precaricamento delle tracce successive, limite di memoria (un quarto della RAM, tra 300 MB e 1,2 GB). |
| `src/CdWave.Player/Saving/` | Salvataggio in WAV, AIFF, FLAC, MP3, M4A/AAC, WMA (`AudioSaver`; gli ultimi quattro con i codificatori di Windows), rip e conversione di gruppo (`SaveTracksWindow`, `BatchSaver`), nomi dei file (`TrackNames`). A 16 e 24 bit la copia è identica campione per campione. Si scrive in un file temporaneo, che prende il posto di quello vecchio solo alla fine. |
| `src/CdWave.Player/` | `MainWindow` (menu, barra degli strumenti, albero e playlist a sinistra, brano a destra), `WaveformView`, `AudioPlayer` (WASAPI condiviso, segue il dispositivo predefinito di Windows), `HeardPosition` (quale punto del brano si sta sentendo, pezzo per pezzo), `AppSettings`. |
| `src/CdWave.Player/CompositorLayer.cs`, `PlayheadClock.cs`, `TimeCounter.cs` | Barra e tempo di riproduzione fluidi: forma d'onda e linee affidate al compositore di Windows (DirectComposition), che muove la barra da solo; `PlayheadClock` ne prepara la corsa e la tiene al passo con l'audio. `TimeCounter` gli dà le cifre da mostrare a ogni fotogramma. Se il compositore non è disponibile si disegna tutto con WPF. |
| `src/CdWave.Player/Assets/aap.ico` | Icona (orso polare con cuffie verdi, senza sfondo), generata da `tools/IconGen`. |
| `tests/CdWave.Tests/` | Prove della logica: barra, conteggio, posizione che si sta sentendo, montaggio, ripetizione, velocità, nomi dei file, copie esatte, playlist, albero delle cartelle, lingue, note di rilascio. |
| `tests/ScreenCheck/` | Prove dallo schermo: apre AAP, legge i pixel e il suono in uscita e controlla fluidità, pausa, ripresa, ripetizione, lettura da CD (simulata), CPU. Poi un giro d'uso: coda, cartelle, salvataggi, conversione, rip (CD simulato), cambio di lingua. |
| `tools/CdProbe/` | Prova da riga di comando: stampa la TOC e misura la velocità di lettura. |
| `tools/IconGen/` | Disegna l'icona e crea il `.ico`: `dotnet run --project tools/IconGen -- src/CdWave.Player/Assets/aap.ico anteprima.png` |
## Come funziona il montaggio

Il brano non viene mai modificato: è una sequenza di **clip** (come in Audacity), ognuna
fatta di segmenti che puntano all'audio originale (file decodificato o traccia CD).
Tra una clip e l'altra può esserci silenzio. Ogni modifica crea una nuova versione;
annulla/ripeti tornano a quella precedente. Per questo si può montare una traccia CD
mentre è ancora in lettura. Solo copia/taglia (che mettono audio vero negli appunti) e
l'esportazione aspettano che la zona interessata sia stata letta.

- **Dividi** (Ctrl+I): spezza la clip al cursore (mentre suona: nel punto che si sente), o ai due bordi della selezione.
- **Sposta il punto di divisione**: trascina il triangolo rosa in alto. Una clip si allunga e l'altra si accorcia, l'audio non si sposta.
- **Sposta una clip**: trascina la sua barra in alto. Non si sovrappone mai alle altre: se nel punto
  scelto non c'è posto va nello spazio libero più vicino (anche scavalcando un'altra clip).
- **Accorcia / allarga**: trascina un bordo della clip. Verso l'interno nasconde audio; verso l'esterno
  lo recupera (anche quello "dall'altra parte" di una divisione), fino alla clip vicina o ai limiti del file.
  Sulla riga di una divisione conta il lato del mouse: appena a sinistra si prende la clip sinistra, appena a destra la destra.
- Taglia, elimina e incolla fanno scorrere ciò che segue (come prima); incollando dentro una clip
  l'audio entra nella clip, incollando nel silenzio diventa una clip nuova.

Gli appunti sono interni al programma e sopravvivono al cambio di brano: si può copiare da
una traccia CD e incollare in un'altra, o in un file con lo stesso formato (frequenza e canali).


## Tasti e comandi

| Azione | Comando |
|---|---|
| Albero | ↑/↓ suona subito i file audio · Invio/doppio click suona · Backspace o Alt+↑ cartella superiore · F5 aggiorna · Ctrl+L barra degli indirizzi · tasto destro: riproduci, aggiungi alla playlist (anche cartelle intere, con o senza sottocartelle, o tutte le tracce del CD), rippa CD, Esplora risorse, copia percorso, proprietà |
| Playlist | pulsanti nella colonna a destra dell'elenco: ▷ riproduci tutto dall'inizio · aggiungi file, cartella (finestra con l'albero e l'anteprima dei file audio, spunta, durate, opzione sottocartelle), CD · rimuovi · su/giù · svuota · carica/salva M3U8 · Rippa CD · converti · ripeti (nessuna → brano → playlist) · trascina da albero o Esplora per aggiungere, dentro l'elenco per riordinare · Canc rimuove · Alt+↑/↓ sposta · alla fine di un brano parte il successivo, anche se lo si è aggiunto alla coda mentre suonava · un file .m3u8/.m3u aperto da Esplora risorse prende il posto della coda e parte · chiudendo il programma la coda si svuota · colonne Titolo, Durata, Ultima modifica: un click sull'intestazione riordina la playlist, un secondo click inverte (per la data il primo click mette prima i più recenti; le tracce CD vanno in fondo) |
| Trasporto | Spazio play/pausa (la pausa non sposta il cursore) · ⏮ brano precedente · |◁ con due stanghette: torna all'inizio e suona (Home) · ▶ ⏸ · ⏹ ferma e torna all'inizio · ▷| con due stanghette: vai alla fine (Fine) · ⏭ successivo · tasti multimediali |
| A-B | pulsante A-B o Ctrl+R: ripete la selezione · Shift+Spazio = A-B e play |
| Velocità | slider 0.25x–2x a passi di 0.05, intonazione invariata · `<` / `>` ±0.05 · click sul valore = 1x |
| Volume | slider e muto · Ctrl+↑/↓ ±5% · Ctrl+M muto |
| Spostare la barra | ←/→ 1 s · Ctrl+←/→ 10 ms · Ctrl+Shift+←/→ 1 campione · **Alt+←/→ interruzione precedente/successiva**: ogni divisione, e con gli spazi prima la fine di una clip e poi l'inizio della seguente |
| Cursore | linea ambra con triangolino in basso; si sposta solo con il click sulla forma d'onda · la barra di riproduzione è azzurra con triangolino in alto |
| Selezione | trascina · Shift+click estende · un click semplice la toglie, anche al suo interno · click sulla barra di una clip = seleziona la clip · Ctrl+A tutto · Esc toglie · trascinando dentro la selezione si sposta la selezione (l'audio resta dov'è) · trascinando una delle due barre gialle ai bordi si allarga o restringe · inizio, fine e durata sono in basso accanto al tempo |
| Dividi / unisci | Ctrl+I divide al cursore, o mentre suona nel punto esatto che si sente, o ai bordi della selezione · Ctrl+J unisce · **trascina il triangolo rosa per spostare il punto di divisione** |
| Clip | trascina la barra in alto = sposta · trascina un bordo = accorcia/allarga · sulla riga di una divisione il lato del mouse decide quale clip, e la freccia del puntatore la indica (se il bordo coincide con quello della selezione e lì non c'è una divisione, prendilo dalla barra in alto) |
| Modifica | pulsante "Modifica ▾" o menu Modifica: taglia (Ctrl+X), copia (Ctrl+C), incolla (Ctrl+V), elimina (Canc) · annulla/ripeti Ctrl+Z / Ctrl+Y |
| Zoom | + (Ctrl+1) · − (Ctrl+3) · Selezione (Ctrl+E) · Tutto (Ctrl+0) · Ctrl+rotellina · rotellina scorre · lo zoom resta centrato sulla barra di riproduzione |
| Blocca sulla selezione | pulsantino 📌 accanto a "Selezione": la vista resta sulla selezione anche mentre la barra si muove, e lo zoom agisce sulla selezione |
| Mano | pulsante "Mano" o H: trascinando si scorre la vista senza toccare cursore e selezione |
| Vista | "Canali separati" (di default una forma d'onda sola) |
| Salva | Ctrl+S / Ctrl+Shift+S · WAV 16/24/32 float, AIFF 16/24, FLAC 16/24, MP3 64–320, M4A (AAC) 96–192, WMA 64–192 · propone il nome originale; se il file c'è già si sceglie tra sovrascrivere e aggiungere un numero, "Brano (1)" |
| Rip | menu File o pulsante "Rippa CD", o tasto destro sul CD: si scelgono le tracce (con spunta, titoli dal CD-Text), il formato e la cartella, anche nuova |
| Conversione | menu Playlist, pulsante nell'elenco o tasto destro: converte insieme i brani spuntati, accanto agli originali o in un'altra cartella; titolo, artista e album passano nei file nuovi |
| Lingua | menu Strumenti → Lingua: automatica (quella di Windows), italiano, inglese |
| Novità | menu ? → Novità: cosa è cambiato nell'ultima versione e nelle precedenti |

Nell'intestazione del brano compaiono titolo e, sotto, artista, album, numero di traccia e genere: dal CD-Text per i CD, dai tag
per i file (MP3, FLAC, M4A, WMA…). A destra il formato (es. "FLAC · 24 bit", "MP3 · 320 kbps") e frequenza, canali e durata;
il percorso del file è nel tooltip del titolo.

## Limiti di memoria

I file vengono decodificati in memoria (4 byte per campione): il limite è metà della RAM disponibile, almeno
200 milioni di campioni (circa 38 minuti di stereo 44,1 kHz). Su un PC con 16 GB sono circa 6 ore e mezza.
Le tracce CD in memoria occupano al massimo un quarto della RAM (tra 300 MB e 1,2 GB); quelle meno recenti vengono liberate.
## Aprire il programma con i CD e i file audio

1. Installa AAP con il setup (vedi sopra), oppure pubblicalo in una cartella stabile (la registrazione memorizza il percorso dell'eseguibile,
   e `bin\Debug` cambia a ogni compilazione):
   ```bash
   dotnet publish src/CdWave.Player -c Release -o "C:\Users\<utente>\AppData\Local\Programs\AAP"
   ```
2. Avvia `AAP.exe` da quella cartella → **Integrazione con Windows…** → **Registra AAP** (file audio, playlist e CD).
   Scrive solo in `HKCU` (nessun diritto di amministratore); "Rimuovi registrazione" la toglie.
3. Windows fa scegliere i predefiniti all'utente:
   - **Impostazioni → Dispositivi → AutoPlay → CD audio** → "Riproduci CD audio (AAP - Advanced Audio Player)":
     inserendo un CD il programma si apre e suona la prima traccia;
   - **Impostazioni → App → App predefinite → Scegli le app predefinite per tipo di file** (.wav, .mp3, .flac…),
     oppure tasto destro su un file → Apri con → Scegli un'altra app → AAP - Advanced Audio Player → "Usa sempre questa app".

Il programma gira in **istanza singola**: con la finestra già aperta, un CD inserito o un doppio click su un file
vengono aperti nella finestra esistente.


## Prove

```bash
dotnet test tests/CdWave.Tests -c Release                      # logica: pochi secondi, senza finestre
dotnet run --project tests/ScreenCheck -c Release              # schermo e uso: circa due minuti
dotnet run --project tests/ScreenCheck -c Release -- pausa cd  # solo alcune: barra conteggio pausa ab cpu cd suono uso
```

Le prove dallo schermo vogliono lo schermo acceso e sbloccato e la finestra di prova (in alto a sinistra) non coperta; se il PC sta
suonando altro, quelle del suono vengono saltate. Il giro d'uso (`-- uso`) funziona anche a schermo bloccato. Usano impostazioni e playlist proprie (`AAP_DATA=<cartella>`), quindi non toccano
quelle vere. Un CD vero va comunque provato a mano.

Quando si corregge un difetto si aggiunge la prova che lo avrebbe trovato, e si controlla che fallisca rimettendo il difetto.

## Pubblicare una nuova versione

Installer e aggiornamenti sono fatti con [Velopack](https://velopack.io); li crea la GitHub Action `.github/workflows/release.yml`.

1. scrivi le note in `release-notes/v1.2.3.md` e in inglese in `release-notes/en/v1.2.3.md`: titolo `##` ed elenco compaiono anche nel programma (menu ? → Novità), il resto solo sulla pagina della release;
2. aggiorna `<Version>` in `src/CdWave.Player/CdWave.Player.csproj` (serve solo per le build locali: la Action usa quella del tag);
3. lancia le prove (sezione qui sopra): quelle della logica le ripete la Action, e se falliscono non pubblica niente;
4. `git commit` e poi `git tag v1.2.3` e `git push origin main v1.2.3`.

La Action compila, crea `AdvancedAudioPlayer-win-Setup.exe`, il pacchetto portable e i pacchetti di aggiornamento (anche "delta",
con le sole differenze rispetto alla versione precedente) e pubblica la release. Le copie installate la trovano al successivo avvio.

## Prossimi passi

- Cache dei picchi su disco e limite LRU anche per i file.
- Titoli da MusicBrainz (disc ID) per i CD senza CD-Text.
- Rilettura settore per settore dei blocchi con errori; correzione dell'offset di lettura del drive (rip "accurato").
- Formati extra (OGG/Opus) con un decoder dedicato.
- Micro-dissolvenze (2–5 ms) ai punti di taglio, oppure aggancio allo zero-crossing, per evitare i click.
- Zoom più profondo e disegno dei singoli campioni.
- Resampling / conversione mono↔stereo per incollare tra formati diversi.
- Appunti di Windows (WAV) per scambiare audio con altri programmi.
- Marker, salvataggio della sola selezione.
- Aggancio dei bordi tra clip durante il trascinamento.

## Licenza

Copyright © 2026 Jax. Tutti i diritti riservati.
Il codice è pubblicato per essere consultato; non è concesso alcun permesso di copia, modifica o ridistribuzione.

Usa [NAudio](https://github.com/naudio/NAudio) (licenza MIT), scaricato da NuGet durante la compilazione.
