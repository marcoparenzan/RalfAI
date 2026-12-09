# RalfAI

<p align="center"><img src="assets/ralfai-logo.svg" alt="RalfAI" width="680"></p>

RalfAI è un coding agent .NET 11 disponibile come CLI e come **RalfAI Studio**, applicazione
Blazor Hybrid Windows con file tree, editor Monaco e anteprima Markdown.

## Installazione dei tool

CLI:

```powershell
.\ops\install-tool.ps1
ralf --version
```

Studio:

```powershell
.\ops\install-studio-tool.ps1
ralf-studio --version
ralf-studio D:\progetto
```

Gli script creano i pacchetti Release e installano o aggiornano i global tool. Per un manifest
locale aggiungere `-Local` e usare `dotnet tool run ralf` oppure `dotnet tool run ralf-studio`.

## Avvio senza installazione

```bash
ralf [cartella]
dotnet run --project src/RalfAI.Studio/RalfAI.Studio -- [cartella]
```

La CLI mostra la versione sopra ogni prompt. L'editor supporta cursore visibile, frecce,
Home/End, Backspace/Delete e incolla atomico con `Ctrl+V`; `Ctrl+Enter` invia. Durante un turno
mostra fasi operative e tool call (persistenti con `F8`). Dopo la risposta mostra token e costo
stimato; ogni turno è registrato in `.ralfai/cost-history.jsonl`.

Il costo dipende dalle tariffe configurate sotto `Pricing:<provider>:<model>` e non è una fattura:
le chat API normalmente restituiscono i token, non l'importo monetario.

## Notebook immagini (Jupyter / C#)

Apri [src/notebooks/ralf-images.ipynb](src/notebooks/ralf-images.ipynb) con il kernel
**.NET (C#)** in JupyterLab o con Polyglot Notebooks in VS Code. Include un'immagine
campione generata localmente, tutti i prompt per i tool immagini di Ralf, avvio della CLI
in una console Windows, trasformazioni equivalenti in C# e preview incorporate.

Per registrare il kernel Jupyter (richiede Jupyter già installato):

```powershell
dotnet tool install -g Microsoft.dotnet-interactive
dotnet interactive jupyter install
```

Eseguire le celle in ordine. Le trasformazioni C# non richiedono API; visione/generazione
tramite Ralf richiedono provider configurati e possono avere costi. Il notebook include
anche una cella opt-in per invocare direttamente la CLI aggiornata con `--prompt-file`.
È disabilitata per default (`enableRalfApi=false`) e usa il progetto sorgente specificato
in `ralfProject`, senza presumere che il global tool installato sia aggiornato.

### Richiesta singola non interattiva

```powershell
dotnet run --project src/RalfAI -- D:\workspace-demo --prompt-file D:\prompt.txt --allow-api
# Con una versione del tool che include questa funzione:
ralf D:\workspace-demo --prompt-file D:\prompt.txt --allow-api
```

Il prompt è letto da un file UTF-8. `--allow-api` autorizza una richiesta potenzialmente
a pagamento e modifiche alla workspace. Sono disponibili anche `--config` e `--context`.
La modalità batch non mostra picker o UI terminale: progressi su stderr, risultato JSON su
stdout con risposta, token/costo stimato quando disponibili e percorso dello storico costi.
Da **1.20.2**: `--timeout-seconds` imposta un timeout cooperativo (default 300 secondi;
valori validi 1–86400), propagato al provider e agli strumenti che rispettano il token.
Exit code: 0 successo, 1 errore di esecuzione, 2 input non valido, 124 timeout,
130 cancellazione rilevata. Timeout/cancellazione non annullano automaticamente modifiche
già effettuate né garantiscono l'assenza di costi presso il provider.
La cella del notebook dispone anche di un watchdog del processo (timeout richiesta + 120
secondi per build/avvio): allo scadere termina il processo e i figli. Può usare il sorgente
`ralfProject` oppure un percorso assoluto `ralfExecutable` del tool >= 1.20.2. Il consenso
rimane disabilitato per default. Il timeout batch è incluso nel pacchetto 1.20.2;
il watchdog è implementato nella cella del notebook.
Il batch non concede automaticamente autorizzazioni ai process tool: le operazioni che
richiederebbero conferma sono rifiutate secondo la policy del motore.
Le richieste AI reali non sono state provate in questa sessione; i test usano un provider simulato.
Un test batch attraversa anche la tool call reale `Image_Resize`: crea un PNG 64x40,
lo ridimensiona a 32x20 con il motore SkiaSharp di Ralf e verifica file, progressi,
risultato JSON e salvataggio dello storico costi. Questo prova il percorso locale del
motore, non la compatibilità con un provider remoto o il rendering in Jupyter.

La modalità batch con timeout è inclusa nel pacchetto **RalfAI 1.20.2**, generato in
`.ralfai/nupkg/RalfAI.1.20.2.nupkg`. Il pacchetto è stato installato in una cartella separata:
lo smoke test ha eseguito il vero shim `ralf.exe`, verificando versione, consenso
obbligatorio e rifiuto di timeout non validi. Non ha inviato richieste AI valide.
L'aggiornamento globale ha ricevuto accesso negato alla cartella 1.20.0.
Chiudere Ralf e, dalla radice del repository, eseguire:

```powershell
dotnet tool update --global RalfAI --add-source ./.ralfai/nupkg --version 1.20.2
ralf --version
```

Per usare subito l'installazione separata senza cambiare il tool globale:

```powershell
.\.ralfai\verify-tools-1.20.2\ralf.exe --version
```

Per ripetere lo smoke test del tool installato (usare solo eseguibili Ralf fidati):

```powershell
dotnet run --project src/RalfAI.NotebookCheck/RalfAI.NotebookCheck -- --tool ./.ralfai/verify-tools-1.20.2/ralf.exe
```

Lo smoke test usa una workspace temporanea, non esegue celle del notebook e ha un
limite di 15 secondi per processo. Rifiuta tool più vecchi di 1.20.2 prima di provare i
flag batch, così non rischia di aprire accidentalmente una vecchia UI interattiva.

### Verifica delle celle C# senza Jupyter

Dalla radice del repository:

```powershell
dotnet run --project src/RalfAI.NotebookCheck/RalfAI.NotebookCheck
```

Il verificatore compila ed esegue le celle locali del notebook in una directory temporanea
isolata, poi la rimuove. Compila anche la cella `ralf-batch` all'interno di una funzione
mai invocata: ne verifica la sintassi senza avviare processi Ralf o richieste AI, anche se
il flag di consenso nel notebook fosse stato modificato. Verifica dimensioni e formato degli output, pixel delle specchiature
e scala di grigi, ritaglio, rotazione oraria e composizione della trasparenza JPEG su bianco.
Il notebook e il verificatore usano **SkiaSharp 4.154.0**, lo stesso motore di Ralf,
con helper C# autonomi. Non richiedono ImageSharp o licenze Six Labors.
Su Linux è incluso `SkiaSharp.NativeAssets.Linux.NoDependencies`; Windows/macOS usano
gli asset transitivi SkiaSharp. L'esecuzione è stata verificata su Windows, non sulle altre
piattaforme. In caso di errore `libSkiaSharp`, verificare architettura e asset nativi.
Non apre Ralf e non invia richieste AI. Richiede .NET 11 e restore
NuGet; non verifica il rendering grafico in Jupyter. Esegue codice del notebook: usarlo solo
con notebook fidati.

### Confronti e costi nel notebook

Dopo le richieste a Ralf, eseguire le celle **comparison** e **costs**:
- confronto fra output `ralf-*` e `csharp-*`: pixel per PNG deterministici,
  solo dimensioni/formato per JPEG o conversioni lossy;
- file mancanti indicati come non verificati; mismatch segnalati come errori;
- lettura dello storico `.ralfai/cost-history.jsonl` della workspace demo;
- totale dei soli costi noti e conteggio dei turni senza stima o senza token.

Le celle non chiamano API e non scrivono lo storico. Il costo è una stima, può essere
parziale e non è una fattura. Il verificatore esegue anche queste celle nella propria
workspace temporanea: senza risultati Ralf mostra esplicitamente file e storico mancanti.

### Galleria offline dei risultati

Una galleria già generata è disponibile in
[assets/examples/skia-gallery.html](assets/examples/skia-gallery.html): scaricarla o aprirla
localmente nel browser (il visualizzatore del repository può mostrare il solo sorgente).

Per eseguire le celle e salvare un report visualizzabile nel browser:

```powershell
dotnet run --project src/RalfAI.NotebookCheck/RalfAI.NotebookCheck -- --report ./gallery.html
Start-Process ./gallery.html
```

La galleria incorpora PNG/JPEG come data URI: non richiede CDN, server o connessione
Internet per la consultazione. Il restore iniziale dei pacchetti richiede comunque NuGet.
Il report viene scritto solo se tutti i controlli locali passano e non sovrascrive file
esistenti. I file temporanei vengono eliminati; le immagini rimangono incorporate nell'HTML.
Per controllare un altro notebook fidato, passarlo come primo argomento. `--help` mostra
la sintassi senza eseguire celle. Questa esportazione non verifica il rendering in Jupyter.

**JupyterSharp non è .NET Interactive.** Il repository contiene anche il plugin
`src/JupyterSharp.Kernels.Ralf`: [JupyterSharp](https://github.com/marcoparenzan/JupyterSharp) lo carica ed esegue
celle di linguaggio `ralf` direttamente con AgentEngine, senza aprire la CLI.

```powershell
dotnet publish src/JupyterSharp.Kernels.Ralf -c Release --artifacts-path D:\Dev\BuildArtifacts\RalfAI `
  -o D:\Dev\BuildArtifacts\RalfAI\publish\JupyterSharp.Kernels.Ralf
```

La cartella pubblicata va indicata a JupyterSharp (`--kernel-paths`, o `jupytersharp.kernelPaths` in VS Code). La
configurazione del provider si passa con `RALFAI_CONFIG_PATH`. Ralf lavora nella cartella del notebook e vi scrive
`.ralfai`; le immagini generate compaiono nell'output della cella. Il file `.ipynb` fornito qui usa invece il kernel C#
di .NET Interactive: non basta cambiare il nome del kernel.

Vedi [USAGE.md](USAGE.md), [ARCHITECTURE.md](ARCHITECTURE.md) e [PROMPTS.md](PROMPTS.md).
