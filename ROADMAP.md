# Roadmap

Stato delle iniziative macro per RalfAI. Aggiornata al 2026-12-09.

## ✅ Fatto

### Documentazione
README, architettura, guida all'uso e questa roadmap (questo set di documenti).

### Context non più hardcoded
Prima `Program.cs` istanziava `new DotNetContext()` direttamente. Ora `ContextRegistry`
risolve il context per nome (`--context <nome>` sulla riga di comando, oppure chiave
`AgentContext` in config/env — il default è cambiato più volte da allora, vedi la voce
"Global tool" più sotto per lo stato attuale). `DotNetContext` era l'unica implementazione al
momento di questa modifica — nessuna parte dell'app oltre `Program.cs` dipendeva da .NET
specificamente: aggiungere uno stack nuovo è un'implementazione di `IAgentContext` più una riga
in `ContextRegistry`, senza toccare `RalfAIApp`. Dettagli in [README.md](README.md#contexts).

### Speech-to-Text / Text-to-Speech con Azure AI Speech
Implementato con `Microsoft.CognitiveServices.Speech` (Azure Speech SDK), in
[Voice/SpeechService.cs](src/RalfAI.Core/Voice/SpeechService.cs) (motore condiviso):

- **`/voice`** (dentro `InputCollector`, console) e **bottone 🎤** (`ChatView`, Desktop) —
  ascoltano dal microfono di default, si fermano da soli alla pausa (`RecognizeOnceAsync`).
- **`/speak`** (console) e **bottone 🔊** (`ChatView`, Desktop) — leggono ad alta voce l'ultima
  risposta finale dell'agente (`AgentSession.LastFinalText`).
- Configurazione opzionale sotto `AzureSpeech` in `appsettings.json` (region, key, lingua di
  riconoscimento, voce); se assente, `SpeechService.FromConfig` ritorna `null` e le funzioni
  rispondono con un messaggio d'errore invece di far fallire l'avvio — nessun impatto sul resto
  dell'app. Dettagli in [USAGE.md](USAGE.md#voce-speech-to-text--text-to-speech) e
  [ARCHITECTURE.md](ARCHITECTURE.md).

### Motore condiviso (`RalfAI.Core`) ed estrazione di `AgentSession`
Prerequisito per avere più frontend senza duplicare la logica dell'agente. `RalfAIApp`
mischiava Semantic Kernel, rate limiting, logging e voce con il rendering Spectre.Console; è stato
estratto tutto in `AgentSession` (progetto `RalfAI.Core`, nessuna dipendenza UI), che espone
`SendAsync` più gli eventi `ToolCallStarted`/`ToolCallCompleted`/`Notice` per farsi renderizzare da
qualsiasi frontend. La console (`RalfAI`) ora è un consumer sottile di `AgentSession`, non è
cambiato nulla nel suo comportamento visibile. Dettagli in [ARCHITECTURE.md](ARCHITECTURE.md).

### Global tool (`ralf`) e cartella target opzionale
`RalfAI` si installa come [.NET global tool](https://learn.microsoft.com/dotnet/core/tools/global-tools)
(`ralf`). L'argomento posizionale con la cartella è opzionale: senza, si apre un file browser a
schermo intero (`FileBrowser`) e l'ultima cartella usata viene ricordata (`LastFolderStore`) per i
riavvii successivi. Nuovi context oltre a `dotnet`: `markdown` (default) e `html` (con tool
`StaticServer` per servire l'app su HTTP locale). Dettagli in [USAGE.md](USAGE.md) e
[README.md](README.md).

### Sessione interattiva a schermo intero
La console gira nello screen buffer alternato del terminale, con composizione multi-riga
(`Ctrl+Enter` per inviare) e tasti funzione (`F1`-`F10`) al posto della vecchia lista di comandi
`/exe`, `/cancel`, `/history`: cambio context (`F6`), cambio cartella (`F7`), toggle debug (`F8`),
dettatura/lettura vocale (`F2`/`F3`). I comandi testuali (`/exe`, `/switch-context`, …) restano
disponibili solo quando lo stdin è rediretto (input da pipe/script). Dettagli in
[USAGE.md](USAGE.md#sessione-interattiva).

### Motore condiviso (`RalfAI.Core`) ed estrazione di `AgentEngine`
Prerequisito per avere più frontend senza duplicare la logica dell'agente. `RalfAIApp`
mischiava Semantic Kernel, rate limiting, logging e voce con il rendering Spectre.Console; è stato
estratto tutto in `AgentEngine` (progetto `RalfAI.Core`, nessuna dipendenza UI), che espone
`SendAsync` più gli eventi `ToolCallStarted`/`ToolCallCompleted`/`Notice`. La console (`RalfAI`) è
un consumer sottile di `AgentEngine`. Il log di sessione vive in `<target>/.ralfai/session.md`
(non più `.chat/`). Dettagli in [ARCHITECTURE.md](ARCHITECTURE.md).

### Provider AI multipli (Azure AI Foundry, OpenAI, Anthropic)
`AgentEngine.BuildChatClient` sceglie il provider da `AIProvider` in config (`foundry` di default,
oppure `openai`/`anthropic`), ciascuno tramite l'SDK ufficiale di quel provider. Dettagli in
[README.md](README.md#choosing-a-provider) e [ARCHITECTURE.md](ARCHITECTURE.md).

### Client Decision (Microsoft-Decision-1) in `RalfAI.Abstractions`/`RalfAI.Providers`
`IDecisionClient` (Abstractions 1.0.1) e `FoundryDecisionClient` (Providers 1.0.5) chiamano un modello
di decisione su Azure AI Foundry: non genera testo, risponde a domande tipizzate (`choice`, `noul`,
`score`) con l'opzione scelta e le probabilità. Stessa config del chat client, in più la chiave
opzionale `AzureAIFoundry:DecisionModelId`. Usato da CyberQuest come parser dei comandi in
linguaggio naturale. Dettagli in [USAGE.md](USAGE.md#client-decision-decisionclient) e [ARCHITECTURE.md](ARCHITECTURE.md).

### Documentazione sempre in radice (niente `docs/`)
I prompt di sistema di `dotnet`, `html` e `markdown` non mettono più la documentazione dentro
una sottocartella `docs/`: `README.md`/`USAGE.md`/`ARCHITECTURE.md`/`ROADMAP.md` vivono sempre
alla radice della cartella target, sullo stesso modello di questo stesso repo. `dotnet` e `html`
mantengono `src/`/`ops/` per codice e config. Dettagli in [ARCHITECTURE.md](ARCHITECTURE.md) e
[USAGE.md](USAGE.md).

### Log dei prompt per progetto (`PROMPTS.md`)
Quinto file nel set canonico di documentazione, ma non opzionale come gli altri quattro: ogni
context (`dotnet`, `html`, `markdown`) ora apre ogni turno con un passo "Log" che appende la
richiesta ricevuta — verbatim o riassunta se lunga/rumorosa — a `PROMPTS.md` alla radice della
cartella target, come voce numerata, prima di qualunque altra azione. Rende la storia di un
progetto generato tracciabile fino alle richieste che l'hanno guidata, indipendentemente dal
log interno di sessione (`.ralfai/session.md`, motore, non deliverable). Applicato anche a
questo stesso repo — vedi [PROMPTS.md](PROMPTS.md). Dettagli in [USAGE.md](USAGE.md).

### Manipolazione immagini JPG/PNG (`Image.*`)
Nuovo `ImagePlugin` (`RalfAI.Core`, oggi su `SkiaSharp`, vedi sotto) con `GetInfo`, `Resize`, `Crop`,
`Rotate`, `Flip`, `Grayscale`, `ConvertFormat` — registrati come tool engine-level, sempre
disponibili in ogni context, nessuna configurazione richiesta. Dettagli in
[ARCHITECTURE.md](ARCHITECTURE.md).

### Generazione immagini via AI (`Image.GenerateAI`)
Nuovo `ImageGenerationService`/`ImageGenerationPlugin` per generare immagini (loghi, icone,
illustrazioni) da un prompt testuale via DALL-E/gpt-image su Azure AI Foundry o OpenAI —
stesso switch `AIProvider` usato per la chat, ma con la propria sezione `ImageModelId` per
provider. Non disponibile su Anthropic (nessuna API di generazione immagini) né quando
`ImageModelId` non è configurato — il tool semplicemente non viene registrato, nessun impatto
sul resto dell'app. Dettagli in [README.md](README.md) e [ARCHITECTURE.md](ARCHITECTURE.md).

### Apertura file in editor esterno dal file browser (`F4`)
`FileBrowser` (folder picker iniziale e `F7` durante una sessione) apre ora il file
selezionato in un editor esterno con `F4`, via `Process.Start(UseShellExecute: true)`
(fire-and-forget, non attende la chiusura). Comando configurabile sotto la chiave `Editor`
(`RALFAI_Editor` per l'override via env) — default `code.exe` (VS Code) se non impostato.
`FileBrowser` resta senza dipendenza da `IConfiguration`: la risoluzione del comando avviene
nei chiamanti (`Program.cs`, `RalfAIApp.SwitchFolder`). Dettagli in
[ARCHITECTURE.md](ARCHITECTURE.md) e [USAGE.md](USAGE.md#file-browser).

### Sub-agenti in parallelo con copia di lavoro separata (2026-11-01)
Nata da un porting (sqlglot) in cui servivano parser e generatore in parallelo. `Agent.Run` lancia più sub-agenti insieme, ognuno su
**una copia sua del progetto** (`.ralfai/agents/<id>/work`), con **contratti condivisi in sola lettura** (`readOnly`), **un obiettivo con
verifica** (`acceptance`, obbligatorio), **tetti di tempo e di chiamate** e **risultati persistenti** (`result.json`/`result.md`) anche se
l'agente fallisce o scade, così uno bloccato non ferma gli altri. Il **coordinatore** è l'agente principale: `Agent.Apply` porta le
modifiche nel progetto file per file (conflitti e contratti rifiutati, `/undo` vale), poi lui fa girare build e test complessivi.
Configurazione sotto `SubAgents`. Dettagli in [USAGE.md](USAGE.md#sub-agenti-agent) e [ARCHITECTURE.md](ARCHITECTURE.md).
Provato con 39 test nuovi (copia di lavoro, plugin con un runner finto, e il motore vero con un modello finto); **non provato con un
modello vero né su un progetto grande**: i valori predefiniti (3 insieme, 15 minuti, 60 chiamate) sono ipotesi da regolare.

### Libreria immagini: da ImageSharp a SkiaSharp (vulnerabilità)
`SixLabors.ImageSharp` 3.1.11 aveva 6 advisory (4 alti, 2 medi: TIFF, `HistogramEqualization`, profili ICC), corretti solo
nella 3.2.0, che però richiede una licenza Six Labors per i build non Debug (il pack falliva con "Please obtain a
license"). Sostituita con `SkiaSharp` 4.154 (+ `SkiaSharp.NativeAssets.Linux.NoDependencies`, per Linux). Tutte le
operazioni passano da un piccolo wrapper interno, `Raster` (`RalfAI.Core`), che non fa uscire i tipi di Skia dall'API:
decodifica, ridimensionamento, ritaglio, rotazione, specchiatura, grigi, appiattimento su bianco, codifica PNG/JPEG.
Cambia in modo visibile solo questo: un PNG con trasparenza salvato come JPG (`ConvertFormat`, `Image.GenerateAI`) ora
esce su fondo bianco invece che nero. Aggiunti i test di `ImagePlugin` (prima non ne aveva) e `dotnet list package
--vulnerable` non segnala più nulla.
Pacchetti nel feed locale: `RalfAI.Core` 1.0.8 (dipende da `RalfAI.Abstractions` 1.0.1 e `RalfAI.Providers` 1.0.5) e tool `RalfAI` 1.20.0.

### Incolla immagini con `Alt+V` (Windows Terminal)
`Ctrl+V` con un'immagine nella clipboard non arrivava a RalfAI in Windows Terminal: il terminale
intercetta `Ctrl+V`/`Shift+Insert` per il proprio incolla e, senza testo, non manda nulla all'app.
`Alt+V` passa sempre e incolla solo gli allegati (screenshot salvato in `.ralfai/attachments/` o
file copiati in Esplora risorse) come menzioni `@`. Dettagli in [USAGE.md](USAGE.md) e
[IMAGES.md](IMAGES.md).

### Comando sulla cartella corrente dal file browser (`F5`)
Nuova chiave `FolderCommand` (`RALFAI_FolderCommand` via env): un template con il placeholder
`$currentFolder`, es. `wt -d "$currentFolder"`. Se configurato, `FileBrowser` mostra sotto
l'elenco il comando già risolto sulla cartella corrente e `F5` lo lancia via `cmd /c`
(`/bin/sh -c` altrove), fire-and-forget e senza finestra console. Come per `Editor`, la
risoluzione della chiave avviene nei chiamanti. Dettagli in [USAGE.md](USAGE.md#file-browser).

### Help completo e separato per modalità interattiva/pipe
`F1` (interattivo) elenca ora anche `Ctrl+C` ed `Esc`/`Ctrl+X` (interruzione del turno in corso),
prima assenti dall'overlay pur essendo comportamenti reali. `/help` in modalità pipe non
richiama più la stessa tabella pensata per i tasti funzione — mostra invece la tabella dei
comandi testuali realmente disponibili in quella modalità (`/exe`, `/cancel`, `/voice`, `/speak`,
`/clear`, `/switch-context`, `/switch-folder`, `/toggle-debug`, `/help`, `exit`). Corretto anche
un bug: `/help` in modalità pipe chiamava `Console.ReadKey` su uno stdin rediretto, che lancia
`InvalidOperationException` — l'overlay pipe ora si limita a stampare la tabella senza attendere
un tasto. Dettagli in [USAGE.md](USAGE.md#sessione-interattiva).

### Audit dei link e delle voci di roadmap precedenti
Verifica sistematica di tutta la documentazione di questo repo: corretti tre anchor Markdown
rotti (due puntavano a titoli in italiano dentro `README.md`, che è in inglese; uno puntava a
una sezione mai esistita in `ARCHITECTURE.md`), un link relativo a un file sorgente che risaliva
di una cartella di troppo, e la voce "Context non più hardcoded" che citava una classe
(`AgentContextFactory`) non più presente nel codice (oggi `ContextRegistry`).

### File manager a doppio pannello stile Norton Commander (`F9`/`/files`) — poi rimosso
_Rimosso: sostituito dalle menzioni `@` nel prompt (vedi sotto). `DirectoryListing` e `FileViewer` restano, usati da `FileBrowser`._

Nuovo `NortonCommander`: due pannelli directory affiancati, `Tab` per cambiare quello attivo,
barra F-key classica (F3 view, F4 edit esterno, F5 copy, F6 move/rename, F7 mkdir, F8 delete,
F10/Esc quit) — copia e sposta usano di default la cartella dell'altro pannello come
destinazione. Nuovo `FileViewer` condiviso (scorrevole in verticale/orizzontale, numeri di riga,
rileva i binari, gestisce file fino a 5 MB) sostituisce il vecchio dump statico del `FileBrowser`
esistente, che lo riusa anch'esso per `F3` — `FileBrowser` resta il picker semplice a singolo
pannello per la cartella target (avvio senza argomenti, cambio cartella). Estratto anche
`DirectoryListing` (elenco/formattazione directory) per non duplicare quella logica fra i due.
Dettagli in [ARCHITECTURE.md](ARCHITECTURE.md) e [USAGE.md](USAGE.md#file-manager).

### Console più sobria: log di progresso senza estetica "hacker", cursore finto inequivocabile
Il log di progresso/tool-call scorrevole (introdotto per sostituire la singola riga che si
sovrascriveva) usava colori accesi (`yellow`/`cyan` in grassetto) e simboli (`⏺`/`◌`) che, in
uso, davano l'impressione di un terminale "sotto attacco". Sostituiti con testo `dim`/`grey` e un
semplice marcatore "·" — il comportamento (scorre, non si sovrascrive) resta invariato, cambia
solo lo stile. Il cursore finto dell'editor del prompt (un carattere invertito) poteva risultare
poco visibile a seconda del tema del terminale; sostituito con un blocco a colori espliciti
(`black on green`), sempre visibile indipendentemente dal tema. Dettagli in
[USAGE.md](USAGE.md#editor) e [USAGE.md](USAGE.md#progresso-e-costi).

### Editor del prompt più vicino a Claude Code, profili esterni
- **Menzioni `@file`** con popup fuzzy sui file della cartella target, **menu `/`** dei comandi,
  **cronologia** `↑`/`↓` per cartella (`.ralfai/history.jsonl`), scorciatoie readline
  (`Ctrl+A/E/U/K/W`), **`Ctrl+Z`** e paste lungo compattato (`[Pasted #1: 42 lines]`). Dettagli in
  [USAGE.md](USAGE.md).
- **Profili esterni**: i context si possono definire come file Markdown con frontmatter in
  `~/.ralfai/profiles` e `<target>/.ralfai/profiles`, senza ricompilare; `--export-profile`
  esporta un built-in come punto di partenza.
- Rimosso il file manager a doppio pannello (`NortonCommander`, `F9`/`/files`).

### Streaming di risposta e ragionamento, velocità in token/s
`AgentEngine.SendAsync` usa `RunStreamingAsync` ed emette `Streamed` (frammenti di ragionamento e di
risposta) e `RateChanged` (token/s istantanei, medi del turno e della sessione); la console stampa a
righe e mostra la velocità sullo spinner. Il provider Foundry usa l'API Responses (`AzureAIFoundry:Api`).
Dettagli in [USAGE.md](USAGE.md#streaming-ragionamento-e-velocità).

### Context Rust con toolchain scaricata in locale
`--context rust` (tool `Rust_EnsureToolchain`/`Rust_RunCargo`/`Rust_RunRustup`): usa il Rust già presente
oppure scarica `rustup-init` verificandone lo SHA-256 e installa in `~/.ralfai/rust` senza toccare profilo e
`PATH`; componenti e target extra via `rustup` su richiesta. Dettagli in [USAGE.md](USAGE.md#context-rust).

### Strumenti per i file più fini (`EditFile`, `ReplaceInFiles`, `SearchFiles`, `FindFiles`)
Modifica per sostituzione invece di riscrittura, ricerca e lettura a intervalli, elenchi senza cartelle di build
e con un tetto; corretto anche un controllo dei percorsi che ammetteva cartelle con lo stesso prefisso.
Dettagli in [USAGE.md](USAGE.md#strumenti-per-i-file).

### Tetti per turno contro i cicli del modello
`Limits:MaxToolCalls` (morbido), `MaxOutputTokens` e `MaxReasoningChars` (duri), configurabili e disattivabili.
Dettagli in [USAGE.md](USAGE.md#limiti-per-turno).

### Annullare i turni (`/undo`) e riepilogo delle modifiche
Registro per turno in `.ralfai/undo` (copia prima di ogni modifica dei tool, confronto prima/dopo per i comandi esterni),
riepilogo dei file cambiati con righe aggiunte/tolte, `/undo` con conferma che non sovrascrive modifiche successive.
Dettagli in [USAGE.md](USAGE.md#annullare-le-modifiche-undo).

### Pulizia del repo e script di installazione (2026-10-23)
`bin/` e `obj/` (circa 1.700 file) non sono più tracciati da git e sono in `.gitignore`, insieme a `.ralfai/undo/` e
`.ralfai/history.jsonl`. `ops/install-tool.ps1` e `ops/install-studio-tool.ps1` controllano il codice di uscita di ogni
comando `dotnet`, si fermano elencando i processi `ralf` / `ralf-studio` (con PID e ora di avvio) che bloccano
l'aggiornamento globale, e dicono quando la versione richiesta è già installata invece di stampare "installed".

### Registro di `PROMPTS.md` scritto dal motore (2026-10-23)
`PromptLog` aggiunge ogni richiesta a `PROMPTS.md` prima che il turno cominci, con numerazione continua (anche su file in
formati misti), titolo breve e testo completo per le richieste lunghe, data e ora. Il passo "Log" è stato tolto dai prompt
di `dotnet`, `dotnet11`, `rust`, `markdown` e `html`: un giro in meno col modello a ogni turno e nessun file di log
riscritto male. Configurabile con `PromptLog:File`. Dettagli in [USAGE.md](USAGE.md#registro-delle-richieste-promptsmd).

### Test del motore con un client finto (2026-10-23)
`AgentEngine.CreateAsync` ha un overload che accetta un `IChatClient`. `ScriptedChatClient` + `EngineHarness` permettono di
provare il ciclo del turno senza rete: streaming di risposta e ragionamento, tag `<think>` spezzati, uso dei token, richiesta
del riassunto di ragionamento e ripiego se il modello lo rifiuta, tool e risultati, riepilogo e `/undo`, tetti per turno
(morbido e duro), `PROMPTS.md`, allegati, annullamento con `Esc`, ripresa della sessione con storia limitata. 19 test nuovi
(115 in tutto); verificato con due mutazioni del motore che i test giusti falliscono. Dettagli in
[ARCHITECTURE.md](ARCHITECTURE.md#test-del-motore).

### Permessi sui comandi (2026-10-23)
`PermissionPolicy` decide se un tool che lancia processi (`DotNet.*`, `Rust.*`) può partire: il flusso normale (build, test, scaffold,
formattazione) passa senza chiedere; `run`, installazioni, registri di pacchetti e comandi non in elenco chiedono `y` / `a` / `n` sopra lo
spinner. Modalità `ask` / `allow` / `deny`, elenchi `Allow` e `Deny` a glob nel config, risposta "sempre" per la sessione, comando rifiutato non
richiesto di nuovo, nessun gestore (pipe, Studio, Jupyter) = rifiutato con un messaggio chiaro al modello. 42 test, di cui 10 sul motore.
Dettagli in [USAGE.md](USAGE.md#permessi-sui-comandi). Studio e Jupyter non possono ancora porre la domanda (vedi gli ultimi passi).

### Compattazione dei risultati vecchi dei tool (2026-10-23)
`CompactingChatClient` + `ContextCompactor` sostituiscono, nella copia inviata al modello, i risultati vecchi dei tool, i corpi dei file scritti e le
immagini non recenti con segnaposto deterministici (sessione e `/undo` intatti). Finestra "intera" `Context:RecentToolChars` = 20.000 caratteri. Misura su una
sessione di 3 turni: token in ingresso da circa 256.000 a circa 155.000 (−40%), risposte corrette; 60.000 non faceva risparmiare, quindi il valore
predefinito è stato scelto sui dati. 22 test. Dettagli in [USAGE.md](USAGE.md#contesto-compattazione-dei-risultati-vecchi).

### Log di sessione: storia in JSONL, resoconto limitato, nota sulle richieste vecchie (2026-10-23)
`session.jsonl` contiene solo i messaggi di utente e agente e serve per riprendere la sessione (rapido, robusto a righe rovinate, nessun parsing
del Markdown); un `session.md` del passato viene convertito alla prima apertura. `session.md` resta il resoconto leggibile ma con argomenti e output
dei tool accorciati (`Log:ToolOutputChars`) e rotazione oltre `Log:MaxMegabytes`. Quando la ripresa lascia fuori una parte vecchia della conversazione, il
modello trova in testa una nota con le richieste precedenti (una riga ciascuna), senza chiamate al modello. Su un progetto reale da 3 MB: avvio 136 ms la prima
volta e 1 ms dopo. 15 test. Dettagli in [USAGE.md](USAGE.md#log-di-sessione).

### Simboli e terminale: UTF-8 dove si può, ASCII dove serve (2026-10-23)
Causa del `?` al posto di `❯`, frecce ed emoji: la console Windows con codepage OEM. `TerminalGlyphs` passa a UTF-8 sui terminali che lo supportano
(o con l'uscita rediretta) e altrimenti sostituisce i simboli con equivalenti ASCII (`Ui:Glyphs` = auto / unicode / ascii, oppure `--ascii`), tenendo le lettere
accentate. L'input da pipe è letto come UTF-8 (prima "è" diventava `├¿`) e la clipboard di Windows è letta in UTF-8. 12 test. Dettagli in
[USAGE.md](USAGE.md#simboli-e-terminale---ascii).

### Contesti come file YAML e Context designer (2026-10-24)
I contesti non sono più nel codice: `dotnet`, `dotnet11`, `rust`, `markdown` e `html` sono file YAML (`name`, `description`,
`tools`, `prompt`) nella cartella dei contesti, accanto al file di configurazione esterno (o `Contexts:Folder`, o
`~/.ralfai/contexts`), più `<target>/.ralfai/contexts` per i singoli progetti. Quelli forniti vengono scritti al primo
avvio e poi sono file come gli altri (cancellati non tornano). L'elenco è letto a ogni richiesta, quindi un file nuovo è
subito in `F6` e in `--list-contexts`. Nel codice resta solo `contexts` (Context designer), che con gli strumenti
`Contexts.*` elenca strumenti e contesti, legge, controlla e salva i YAML. Provato col modello vero: ha creato un contesto
Python valido al primo tentativo. Ora un nome di strumento sbagliato dentro un gruppo esistente (`Web_Fetch`) blocca il
file invece di essere ignorato. `--export-context` sostituisce `--export-profile`; i vecchi profili `.md` sono ancora letti.
Nella console le righe degli strumenti mostrano solo la prima frase della descrizione. 30 test nuovi. Dettagli in
[USAGE.md](USAGE.md#contesti-file-yaml).

### Sorgente dei contesti, versioni, `dotnet10`, publish e global tool (2026-10-24)
I contesti forniti stanno nel repo in `config/contexts` con un `index.yaml` (versione, data, impronta SHA-256 e impronte
delle versioni precedenti); gli stessi file sono inclusi nel tool. All'avvio, se `Contexts:Check` è `true` (predefinito)
o se sono passati `Contexts:CheckEveryDays` giorni, RalfAI legge la sorgente (`Contexts:Source` o `--contexts-source`,
per difetto la cartella su GitHub), aggiunge i contesti che mancano, aggiorna quelli non modificati, lascia stare quelli
cambiati (lo dice una volta) e quelli cancellati, poi rimette `Contexts:Check` a `false` nel file di configurazione.
Stato in `.state.json`; i file della 1.15 non modificati vengono riconosciuti e aggiornati. `dotnet` segue l'ultima
versione (oggi 10), `dotnet10` è nuovo. Nel gruppo DotNet: `RunPublish` e `InstallGlobalTool` (pack in `.ralfai/nupkg` +
`dotnet tool update -g`, chiede il permesso). 29 test nuovi. La sorgente GitHub risponde 404 finché `config/contexts` non
è su `main`. Dettagli in [USAGE.md](USAGE.md#contesti-file-yaml).

### Menu e spinner che si ripetevano in modalità ASCII (2026-10-24)
I sostituti ASCII erano più lunghi dei simboli (`...` per `…`, `->` per `→`) e venivano applicati dopo l'impaginazione di
Spectre: le righe andavano a capo in più e i ridisegni (menu `F6`, spinner) scendevano ogni volta. Ora ogni sostituto ha la
stessa larghezza (misurata come la misura Spectre) e un test lo verifica. Inoltre Windows Terminal aperto come terminale
predefinito di `cmd` (senza `WT_SESSION`) viene riconosciuto dalla pseudo console, quindi lì i simboli Unicode si vedono.

### L'agente vede le immagini (`Image.View`) e la conversazione si scorre indietro (2026-10-24)
`Image.View` (strumento del motore, in tutti i contesti) controlla i file e un `ImageViewingChatClient` allega le immagini come
messaggio utente subito dopo il risultato, solo nel turno in cui sono state chieste: funziona con ogni provider, anche quelli
che non accettano immagini nei risultati degli strumenti. Fino a 8 per chiamata, `low` 512 px / `high` 1536 px, WebP e GIF
inclusi, percorsi limitati alla cartella; `Images:View` false per modelli senza visione. Provato col modello vero su un
disegno dell'utente. La sessione non usa più lo schermo alternativo (che non ha cronologia): la conversazione si scorre
indietro, e aiuto, menu dei contesti e scelta della cartella si aprono sopra senza cancellarla (`Ui:FullScreen` per il
comportamento di prima). 9 test nuovi.

### Il Context designer può scrivere nel progetto (2026-10-24)
Prima era di sola lettura sui file del progetto, e il suo prompt vietava di scriverci: non poteva salvare un set pilota di
immagini generate per provare il contesto che stava progettando. Ora ha tutti gli strumenti `FileSystem` e la regola di
scrivere quando l'utente lo chiede, senza cambiare di sua iniziativa i file esistenti; `/undo` resta disponibile.

### Immagini di riferimento per `Image.GenerateAI`; trasparenza vista come bianco (2026-10-24)
Il servizio sapeva già mandare immagini di riferimento all'endpoint `images/edits`, ma lo strumento non lo esponeva: ora
`Image.GenerateAI` ha `referencePaths` (fino a 16, WebP/GIF convertiti in PNG, max 2048 px) e `transparentBackground`.
Provato col modello vero (`gpt-image-2.5-flare`) su un disegno dell'utente: personaggio e stile mantenuti. La prova ha
mostrato che i modelli vedono la trasparenza come nero (descrizione "su fondo nero", immagine generata su nero): le parti
trasparenti ora diventano bianche per riferimenti, `Image.View` e allegati, e il risultato rifatto è su bianco. 9 test nuovi.

### Allegati dalla clipboard e contesti .NET per il web (2026-10-25)
`Ctrl+V` nel prompt accettava solo immagini: ora i file copiati in Esplora risorse (o nel file manager su Linux, via
`text/uri-list`) di qualunque tipo diventano menzioni `@`, fino a 20; quelli fuori dalla cartella target vengono copiati
in `.ralfai/attachments/` perché l'agente possa raggiungerli (`ClipboardReader.ImportFiles`). `ReadFile` su un file
binario ora risponde con un errore chiaro invece di caratteri a caso. I contesti `dotnet`, `dotnet10` e `dotnet11`
(versioni 3, 2, 3) hanno una sezione "Web Applications": Blazor Server se non specificato diversamente, Tailwind CSS v4
al posto di Bootstrap, JavaScript solo dove serve come moduli ES con classi importati da `IJSRuntime`. 5 test nuovi.
Manca ancora: far leggere al modello PDF e documenti Office (oggi solo testo e immagini).

### La shell per Ralf: PowerShell, cmd, bash e WSL (2026-11-10)
Nuovo strumento `Shell.Run` ([ShellPlugin](src/RalfAI.Core/Plugins/ShellPlugin.cs)) per eseguire un comando in `pwsh`, Windows PowerShell,
`cmd`, `bash` (Git for Windows su Windows) o `wsl`, e `bash`/`pwsh` su Linux e macOS. Cartella di lavoro confinata nel progetto, timeout che
uccide l'albero dei processi, output limitato (inizio e fine), PowerShell in `-EncodedCommand`, stdin chiuso. Passa da `PermissionPolicy` con
regole più strette per le shell: ogni comando chiede, "sempre" vale per quel comando esatto, `Allow` non copre i comandi concatenati, `Deny` vede
ogni pezzo. Configurazione `Shell:*` (`Enabled`, `ScrubEnvironment`, timeout, limite di output). Nel portale web è spenta di default
(`Portal:Shell:Enabled`), ogni comando si conferma in un riquadro nella chat, i "sempre" restano per conversazione e l'ambiente passato è ripulito
da chiavi e token. Tre gruppi di test nuovi (plugin con shell vere, politica, motore con client finto; il test su WSL salta senza distribuzioni).
Risposta «procedi fino alla fine» (`t` nel CLI, pulsante nel portale): niente più domande fino al termine della richiesta, senza scavalcare `Deny`. Documentato in [USAGE.md](USAGE.md#la-shell-shellrun) e [ARCHITECTURE.md](ARCHITECTURE.md#shell). Non provato: WSL con una distribuzione
vera (qui WSL non ne ha) e Azure App Service.

### Il contesto `markdown` per i corsi (2026-11-12)
Il contesto `markdown` (versione 2) imponeva tutti i file alla radice e solo Markdown: un corso con una cartella per lezione e gli
esempi eseguibili restava fuori. Ora la radice resta la regola, con l'eccezione dei corsi: cartella per lezione (`01-nome`), indice,
roadmap e rapporto di verifica alla radice, esempi come file sorgente separati in `samples`, descrizione e prompt iniziale estesi ai
file sorgente degli esempi. I documenti già alla radice restano dove sono. Emerso da una sessione su `D:\Ideas\Certificates`, dove
l'agente non sapeva dov'era la regola. Un file di contesto mai modificato si aggiorna da solo al primo avvio del tool nuovo; uno
modificato a mano no (vedi USAGE, "Contesti"). Il test sulle impronte (`index.yaml`) passa; il comportamento del modello con il nuovo
prompt non è stato provato.

### Aggiornare il tool in un comando; lavoro messo al sicuro (2026-11-12)
`ops/install-tool.ps1` impacchetta ora nel feed locale (`NuGetLocalFeed`, mai in `src/nupkg`), si ferma se la stessa versione avrebbe contenuto
nuovo (la cache di NuGet installerebbe la copia vecchia) o se `ralf` è in esecuzione, verifica `ralf --version` dopo l'installazione e ha
`-DryRun`. Provato in PowerShell 5.1 e 7 sui casi "già aggiornato", "pacchetto più vecchio dei sorgenti", "da impacchettare" e "feed assente";
il percorso impacchetta-e-installa dello script nuovo non è stato ancora eseguito davvero (alla prossima versione). Il lavoro non committato
(motore, CLI, contesti, portale) è in due commit; i test del portale sono nella soluzione e `dotnet test src/RalfAI.sln` esegue entrambe le suite.
Restano fuori dai commit solo i log di Ralf (`.ralfai/session.md`, `cost-history.jsonl`).

### Header e footer fissi nella CLI (fase 0 di Studio, 2026-11-13)
`FixedFrame`: due righe in alto (versione, contesto, modello, cartella) e due in basso (tasti, turni e costo) che non scorrono mai; la conversazione scorre
nella regione di scorrimento in mezzo. Le finestre a schermo intero la sospendono e la ridanno; il ridimensionamento ridisegna le barre; si spegne con
`Ui:FixedFrame: false` o `--no-frame`. 14 test su un terminale simulato (sequenze ANSI, ridimensionamento, sospensione). **Non ancora guardato in un
terminale vero** (Windows Terminal / conhost con Spectre `Live` e `Status` dentro la regione): da fare prima di darlo per buono.

## 📋 Pianificato

### Prossimi passi, in ordine di priorità
L'ordine è un giudizio (piccoli lavori che sbloccano o proteggono quelli successivi, poi i rischi, poi le prestazioni,
infine ciò che è grande). Quando un punto è fatto passa sotto "✅ Fatto" con la data.

1. **Chiave API in chiaro** (vedi sotto).
2. **Client MCP** - strumenti aggiunti senza ricompilare (database, browser, CI); si abbina ai contesti YAML (un contesto potrebbe elencare i server MCP che usa).
3. **Interfaccia per gestire la configurazione** - finestre di dialogo per le impostazioni (provider, modello, limiti,
   permessi, contesti, sorgente), scelta di file e cartelle con un browser, ricerca di cartelle. Da decidere se in
   console (Spectre.Console) o in Studio.
4. **Studio e kernel Jupyter alla pari della console** - il motore emette già streaming, velocità, allegati, riepilogo delle modifiche e richieste di permesso; manca la parte grafica (oggi in Studio e Jupyter i comandi che chiedono un permesso vengono rifiutati, salvo regole `Permissions:Allow`).
5. **Strumenti per il lavoro sui progetti** - oggi mancano: spostare/rinominare file dentro il progetto, un `Git.*` con la stessa politica dei
   permessi (lettura libera, `commit`/`push` che chiedono) e un browser per verificare layout e interazioni (es. Playwright). Emersi
   parlando di sessioni "operative"; da confermare la priorità. Con `Shell.Run` git e Playwright sono già raggiungibili (con conferma): resta da decidere se servono comunque strumenti dedicati.

### Studio: applicazione Blazor Hybrid in WinForms (deciso 2026-11-13)
Riparte da `RalfAI.Studio` (rimosso in `8131f95`, recuperabile dalla storia) sopra `AgentEngine`, che non cambia. Ordine concordato:

0. **Header e footer fissi nella CLI** - fatto (vedi sopra).
1. **Guscio Blazor Hybrid** - FATTO (2026-11-13): finestra con header fisso, conversazione che scorre, footer fisso (stato, costo, prompt); permessi come riquadro nella chat; `SessionHost`/`SessionManager`; 15 test. Provata aprendo la finestra vera e interrogando la pagina (WebView2): header 0-38 px, conversazione 38-710, footer 710-811 su 811, nessuno scorrimento della pagina, la conversazione scorre e segue la fine solo se si è in fondo. **Non provato**: una richiesta vera al modello dalla finestra (costa), un permesso reale, le immagini inline, il tema chiaro.
2. **Multi-sessione a tab** - FATTO (2026-11-13): una tab per cartella con lo stato (pronta, al lavoro, in attesa), "+" per aggiungere, chiusura con conferma se sta lavorando, bozza del prompt per sessione. `Studio <cartella>` apre quella sessione; senza argomenti riapre quelle aperte all'ultima chiusura (elenco salvato a ogni cambiamento). 30 test in tutto. Provato nella finestra vera: avvio senza argomenti con un elenco di tre cartelle (una sparita) mostra due tab con la seconda attiva e riscrive l'elenco; con una cartella sull'argomento resta una sola tab. **Non provato**: "+" con il vero selettore di cartelle, la chiusura di una tab dalla finestra, più sessioni che lavorano insieme col modello vero.
3. **Browser di cartella e file, editor** - FATTO (2026-11-13): vista Files accanto alla Chat (il footer resta); elenco della cartella con navigazione, new file/folder, rename, copy, move, delete (Cestino, con conferma), import da qualsiasi parte del disco; Monaco incluso nell'app (nessuna rete) per modificare e creare file, Ctrl+S, modifiche non salvate tenute con la sessione; scritture annunciate a `FileChangeNotifier` (con `/undo` provato in un test con il giornale vero). 74 test Studio in tutto. Provato nella finestra vera (WebView2): Monaco si carica, apre un file, la modifica segna il ● e Save scrive, markdown e JSON riconosciuti, il JSON invalido segnala l'errore (worker dei linguaggi attivo), nuovo file dal modulo, ritorno alla Chat con l'editor mantenuto. **Non provato**: Ctrl+S con la vera tastiera (solo il pulsante Save), Import e Delete con le vere finestre di Windows (Cestino compreso), copy/move dalla finestra, file grandi, trascinamento di file nella finestra (non fatto: l'import è da pulsante). **Limiti noti**: niente albero ad espansione (si naviga cartella per cartella), niente suggerimenti per TypeScript/CSS/HTML (servizi non inclusi, ~7 MB), un solo file aperto alla volta, nessuna ricerca nei file.
4. **Allegati dagli appunti** - FATTO (2026-11-13): 📎 o Ctrl+V nel prompt allega file (da Esplora risorse) o un'immagine al prossimo messaggio di quella sessione; etichette con ×; i file fuori dalla cartella e le immagini si salvano in `.ralfai/attachments`, il modello riceve l'elenco dei percorsi e vede le immagini; `@immagine.png` ora funziona anche in Studio. 20 test nuovi (94 in tutto). Provato nella finestra vera con gli appunti veri: un'immagine e un file da Esplora risorse diventano etichette, vengono copiati, la × li toglie. **Non provato**: Ctrl+V vero nel prompt (solo il pulsante), un invio vero al modello con un allegato (costa), più file insieme dagli appunti, file molto grandi. **Visto una volta e non spiegato**: in una prova la finestra si è chiusa da sola dopo l'allegato di un file (processo terminato, elenco sessioni svuotato); rifatta due volte con lo stesso procedimento non si è ripetuta. **Limiti**: niente trascinamento di file, le copie in `.ralfai/attachments` non si ripuliscono da sole.
4b. **Finestra nativa e piatta, finestra unica, tool `ralfs`** - FATTO (2026-11-13): i pulsanti sono in una `ToolStrip` nativa e lo stato in una `StatusStrip` (logica in `StudioCommands`, 12 test + quelli della pagina riscritti: 116 test Studio in tutto); aspetto piatto (CSS squadrato, colori di sistema, tab con linea sotto); Invio va a capo e Maiusc+Invio (o Ctrl+Invio) invia; un secondo avvio passa la cartella alla finestra aperta ed esce (`SingleInstance`, mutex + named pipe, 8 test); `ralfs` installato come dotnet tool globale (`ops/install-tool.ps1 -Tool ralfs|all`, pacchetto `RalfAI.Studio` 2.1.0, 16 MB). Provato con la finestra vera e UI Automation: i pulsanti nativi Files, New file e Save agiscono, Rename/Delete si abilitano con la selezione, Send si abilita scrivendo, Invio semplice non viene intercettato; con `ralfs` installato: parte in 0,13 s, la seconda chiamata aggiunge la tab alla finestra aperta, la terza senza argomenti termina. **Non provato**: Maiusc+Invio vero (invierebbe al modello), Send e Stop con una richiesta vera, Ctrl+S vero, il tema scuro di Windows (le barre native restano chiare), la finestra console che compare per un attimo se `ralfs` si lancia da Win+R, Windows ARM64 (il pacchetto ha solo `win-x64`). **Installazione**: `ralf` 1.22.0 (riquadro e intestazione fissi) e `ralfs` sono poi stati installati (2026-12-05, vedi 4e).
4c. **Modello e connessione per tab** - FATTO (2026-11-13): il menu *Model: …* della barra degli strumenti sceglie il modello della tab attiva (foundry, openai, anthropic e i `Models` di ciascuno, solo quelli con la chiave presente); il cambio crea un nuovo motore sulla stessa cartella che riprende la conversazione dal log, è ricordato per cartella (`connection:` in `.ralfai/config.yaml`) e ripristinato alla riapertura; `Connections` e `SessionHost.SwitchConnectionAsync` con 9 test nuovi (125 test Studio in tutto); Studio e `ralfs` 2.2.0 (poi 2.3.0, vedi 4d). Provato nella finestra vera con una configurazione di prova (chiavi finte, nessuna chiamata al modello): il menu elenca i tre modelli giusti (il provider con chiave segnaposto è escluso), la scelta cambia testo del menu, riga in chat *Now talking to …* e barra di stato, e dopo la chiusura e il riavvio senza argomenti la tab riparte con quel modello. **Non provato**: una richiesta vera dopo il cambio (con un provider reale), il cambio con due tab che lavorano insieme, il tema scuro del menu, un provider che rifiuta la chiave (l'errore è coperto da un test ma non visto nella finestra). **Limiti**: l'elenco viene dalla configurazione all'apertura della tab (una modifica a `config.json` richiede di riaprirla); il cambio non cambia il contesto né le regole dei permessi; `ralfs` 2.2.0 non è ancora installato (da `ops/install-tool.ps1 -Tool ralfs`, se vuoi).
4d. **Aspetto: font, prompt ridimensionabile, avvio massimizzato** - FATTO (2026-11-13): il pulsante *Font…* apre la finestra dei caratteri di Windows (tutti i font installati) e applica famiglia e dimensione a pagina, editor Monaco e barre native, salvandoli in `%LOCALAPPDATA%\RalfAI\studio-layout.json`; carattere predefinito più grande (Segoe UI 11 pt, prima 12 px); prompt alto almeno ~5 righe e ridimensionabile trascinando l'angolo; finestra massimizzata all'avvio; separatori piatti nella barra di stato. `StudioLayout`/`LayoutService`, 5 test nuovi (130 test Studio in tutto); Studio e `ralfs` 2.3.0. Provato nella finestra vera con un layout scritto a mano (Cascadia Code 14 pt): massimizzata, il font è su toolbar, tab, conversazione, prompt e barra di stato, il prompt è più alto con la maniglia. **Non provato**: la finestra dei caratteri vera (non automatizzabile qui: solo il comando con una finestra simulata), il trascinamento della maniglia del prompt, il font di Monaco in una prova visiva, ridimensionare dopo un cambio di font con un file aperto. **Limiti**: la dimensione del prompt non è ricordata tra un avvio e l'altro; con font molto grandi su una finestra stretta i pulsanti in eccesso vanno nel menu di overflow; non c'è ancora il pulsante per tornare al font predefinito (si cancella `studio-layout.json`).
4e. **.NET 11, JupyterSharp e installazione dei tool** - FATTO (2026-12-05): tutta la soluzione (motore, provider, contesti, CLI, Portal, Studio, `ralfs`) è su `net11.0` (Studio `net11.0-windows`), versioni `x.y.z-net11-preview.n`; il plugin `JupyterNet.Kernels.Ralf` è sostituito da `JupyterSharp.Kernels.Ralf` (script `ops/install-jupytersharp-kernel.ps1`); installati i tool globali `ralf` 1.22.0-net11-preview.1 e `ralfs` 2.3.0-net11-preview.1 dal feed locale. Test su .NET 11 (2026-12-09): motore 432 passati/1 saltato, Studio 130, Portal 34. **Non provato qui**: il kernel JupyterSharp (cambiato fuori da questa sessione e non esaminato), Studio e CLI contro un modello vero dopo il passaggio a .NET 11.
5. **Sessione master che ne pilota un'altra** - FATTO (2026-12-09): `Session_List`/`Session_Send`/`Session_Read` (voci `Sessions:*` in config, attive di default), `SessionTools` e `AgentEngine.CreateAsync(..., extraTools)`; la tab guidata è una tab vera (messaggio «from master», proprio modello e cartella), i permessi restano all'utente nella sua tab; tetto di messaggi per richiesta, tab occupata rifiutata, nessun giro a vuoto (una tab guidata non ne guida altre), timeout, risposta tagliata, Stop sul master ferma la guidata. 10 test nuovi (140 Studio; motore 432/1 saltato, Portal 34); versioni Core 1.1.3, CLI 1.22.1, Studio e `ralfs` 2.4.0 (`net11-preview.1`), non installate. **Non provato**: un master vero con un modello reale che decide da solo di usare gli strumenti (finora solo modelli finti che li chiamano), la domanda di permesso della tab guidata vista nella finestra, due tab con modelli diversi, un master che prova a riscrivere la tab sbagliata per un nome ambiguo (coperto solo da test). **Limiti**: la cronologia scambiata sta nelle conversazioni delle due tab (non in un registro a parte); i costi della tab guidata restano nella sua cartella.

Default adottati: la CLI resta; Studio segue il resto del repo (vedi 4e per il passaggio a .NET 11).

### Irrobustire la gestione della API key
`appsettings.json` contiene oggi la API key Azure in chiaro in `RalfAI/appsettings.json`.
Rischioso se il repo viene condiviso o versionato. Il codice supporta già l'override via variabile
d'ambiente `RALFAI_AzureAIFoundry__ApiKey` (o l'equivalente per `OpenAI`/`Anthropic`) e un
`--config`/`RALFAI_CONFIG_PATH` che punta fuori dalla cartella d'installazione; manca solo il passo
di:
- rimuovere la key da `appsettings.json` (o sostituirla con un placeholder — vedi già
  `config.example.json`),
- documentare `dotnet user-secrets` come alternativa locale.

Rimandato su richiesta esplicita — non ancora prioritario.

## Non pianificato (idee aperte, non richieste esplicitamente)
- Altri context (`IAgentContext`) per stack diversi da .NET/Markdown/HTML (Python, Node, script di
  shell…): la factory è pronta ad accoglierli, ma nessuno è stato richiesto finora.
- Un frontend grafico (Desktop o web) e l'autenticazione/multi-utente che comporterebbe.
