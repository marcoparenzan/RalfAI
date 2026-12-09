# Guida all'uso

## CLI

```bash
ralf
ralf D:\progetto --context dotnet --debug
ralf --version
```

La testata del prompt riporta sempre `RalfAI v<version>`, context, modello e cartella.

### Editor

- frecce e `Home`/`End`: spostamento del cursore;
- `Ctrl+←/→` e `Ctrl+Home/End`: parola/documento;
- `Backspace` e `Delete`: cancellazione;
- `Ctrl+V` o `Shift+Insert`: incolla atomico, senza consumare eventi tastiera;
- `Enter`: nuova riga; `Ctrl+Enter`: invio; `Esc`: pulizia bozza.

### File browser

`F7` (o `ralf` senza cartella, la prima volta) apre il browser delle cartelle: `F9` usa la cartella
corrente come target, `F3` mostra un file, `F4` lo apre nell'editor esterno (chiave `Editor`, default
`code.exe`), `F2`/`F7`/`F8` rinominano, creano cartelle, cancellano; `F1` elenca tutti i tasti.

Con la chiave `FolderCommand` impostata, sotto l'elenco compare il comando già risolto sulla cartella
corrente (lo puoi anche copiare) e `F5` lo lancia. `$currentFolder` viene sostituito con il percorso
completo; le virgolette le metti tu nel template:

```json
"FolderCommand": "wt -d \"$currentFolder\""
```

Gira via `cmd /c` (`/bin/sh -c` fuori da Windows) nella cartella corrente, senza finestra propria e
senza attendere la fine: adatto a programmi con interfaccia (`wt`, `code`, `explorer`). Vuoto o
assente, `F5` non c'è. Override via env: `RALFAI_FolderCommand`.

### Context .NET 10 e .NET 11

`--context dotnet` genera progetti `net11.0` (C# 15); `--context dotnet11` genera progetti `net11.0`
(C# 15, serve l'SDK 11 installato per compilarli). `--context dotnet` segue l'ultima versione uscita (oggi uguale a
`dotnet10`). Sono file YAML con gli stessi strumenti e lo stesso flusso (scaffold in `src/`, build, test); cambiano
framework e versione di C# nel prompt.

Oltre a build e test, quando lo chiedi l'agente può:

- **pubblicare** (`DotNet.RunPublish`): `dotnet publish` in Release in `publish/<progetto>`, con runtime
  (`win-x64`, `linux-x64`…), self-contained, single file o AOT se richiesti;
- **installare come global tool** (`DotNet.InstallGlobalTool`): aggiunge al .csproj `PackAsTool`, `ToolCommandName` e
  `Version` se mancano, impacchetta in `.ralfai/nupkg` e installa o aggiorna con `dotnet tool update -g`. Per
  aggiornare un tool già installato alza `Version`. Chiede il permesso, come ogni installazione; fallisce se il tool
  è in esecuzione.
Per cambiare al volo usa `F6`; la scelta è ricordata per cartella in `.ralfai/config.yaml`.

### Velocità

Un turno con molti tool è lento soprattutto per il numero di giri col modello: ogni giro rimanda tutta la
conversazione (in una sessione lunga anche 40.000+ token) e il modello ragiona prima di rispondere.
I limiti `RateLimits` **non** sono il collo di bottiglia: il limitatore distanzia solo l'inizio di ogni
turno (circa 2,5 s a 30 richieste/min) e non interviene tra le chiamate ai tool dello stesso turno;
alzarli non accelera nulla, serve solo se compaiono errori 429 (attesa di 60 s).

Leve che contano, in ordine di effetto:

- **Chiamate in parallelo**: il prompt di sistema chiede al modello di emettere insieme i tool
  indipendenti (più `WriteFile`, più `ReadFile`) invece di uno per giro.
- **`Reasoning:Effort`** (`none`, `low`, `medium`, `high`, `xhigh`; vuoto = default del provider):
  `"Reasoning": { "Effort": "low" }` riduce i tempi di ragionamento a ogni giro.
- **`History:ResumeMaxTokens`** (default 30000): all'avvio si rimanda al modello solo la parte più
  recente del log di sessione, non tutta la storia. `0` = tutto.

In una prova (stesso compito, un campione ciascuno): 99 s e 133k token in ingresso senza queste
misure, 76 s e 48k con le chiamate in parallelo, 54 s e 33k aggiungendo `Effort: low`.

### Context Rust

`--context rust` costruisce crate con Cargo (`cargo new/build/test/fmt/clippy`) e **scarica da solo gli
strumenti Rust che servono**, in locale:

- Se Rust c'è già (nel `PATH`, in `$CARGO_HOME` o in `~/.cargo`) viene usato così com'è.
- Se manca, l'agente scarica il `rustup-init` ufficiale da `static.rust-lang.org`, ne **verifica lo
  SHA-256** pubblicato e installa Rust stable in `~/.ralfai/rust` (o nella cartella indicata da
  `RALFAI_RUST_HOME`). Non tocca il profilo utente né il `PATH`: RalfAI passa `CARGO_HOME`/`RUSTUP_HOME`
  ai propri processi. Servono Internet e circa 1 GB di disco; la prima volta ci vogliono alcuni minuti.
- Componenti, target e toolchain aggiuntivi (`rust-src`, `wasm32-unknown-unknown`, `nightly`…) li scarica
  con `rustup` solo quando il compito li richiede; gli strumenti distribuiti come crate con `cargo install`.
- Su Windows il linker è quello MSVC: i **Visual Studio Build Tools** ("Sviluppo di applicazioni desktop
  con C++") non vengono installati da RalfAI; se mancano l'agente lo segnala all'avvio.
- L'output di cargo oltre 30.000 caratteri viene accorciato (inizio e fine) per non appesantire il contesto.

Per un contesto personalizzato basta `tools: [FileSystem, Web, Rust]` (vedi [Contesti](#contesti-file-yaml)).

### Strumenti per i file

Tutti i context danno all'agente lo stesso set `FileSystem.*`, pensato per tenere basso il contesto:

| Strumento | A cosa serve |
|---|---|
| `EditFile` | cambia un pezzo di un file sostituendo un testo esatto e unico (`replaceAll` per tutte le occorrenze); mantiene fine riga e BOM |
| `ReplaceInFiles` | stessa modifica in molti file (rinomine, costanti), testo o regex, limitabile con un glob |
| `ReadFile` | legge un file; con `startLine`/`endLine` solo l'intervallo che serve; oltre ~100.000 caratteri taglia e lo dice |
| `SearchFiles` | cerca testo o regex nei file e restituisce `percorso:riga: testo` |
| `FindFiles` | trova file per nome con un glob (`**/*.cs`, `*.md`) |
| `ListFiles` | elenca la cartella, senza `bin`, `obj`, `.git`, `node_modules`, `.ralfai` (né `target` accanto a un `Cargo.toml`), fino a 500 voci |
| `WriteFile`, `DeleteFile` | crea o riscrive per intero; elimina. I file nuovi non hanno BOM; uno esistente tiene il suo |

Il prompt di sistema chiede di preferire `EditFile`/`ReplaceInFiles` alla riscrittura e di cercare con
`SearchFiles`/`FindFiles` invece di leggere tutto. Su un compito di prova (rinominare un metodo, cambiare una
costante e una riga in 10 file) le chiamate sono scese da circa 20 a 9 e i token in ingresso da circa 174.000 a
45.000, a parità di tempo e di risultato. Inoltre il controllo dei percorsi ora blocca anche le cartelle
"sorelle" con lo stesso prefisso (`D:\prog` non ammette più `D:\prog-altro`).

### Limiti per turno

Per fermare un modello che va in ciclo ci sono tre tetti per ogni turno, sotto `Limits` nel config (`0` = spento):

```json
"Limits": { "MaxToolCalls": 150, "MaxOutputTokens": 50000, "MaxReasoningChars": 30000 }
```

- **`MaxToolCalls`** (150) - *morbido*: oltre la soglia i tool non vengono più eseguiti e rispondono al modello
  "limite raggiunto, riassumi e fermati". Il turno finisce con un resoconto e puoi scrivere "continua". Compare un avviso
  giallo. Se il modello ignora l'istruzione per altre 10 chiamate, il turno viene interrotto.
- **`MaxOutputTokens`** (50000) - *duro*: se l'output di un turno (stimato mentre scorre, poi con i numeri reali del
  provider) supera il limite, il turno si interrompe con un errore che spiega il perché.
- **`MaxReasoningChars`** (30000) - *duro*: caratteri di ragionamento mostrati in un turno. Un turno sano ne ha poche migliaia;
  un modello che si ripete ne produce centinaia di migliaia.

Un turno interrotto in modo duro non viene ricordato dal modello (resta nel log come `[stopped]`) e il suo costo non
finisce in `cost-history.jsonl`, perché il provider non ha ancora comunicato l'uso. A 20.000 token compare comunque un avviso
con il suggerimento di premere `Esc`. Gli avvisi di tipo *warning* (limiti di token al minuto, tetto sui tool) ora si vedono
sempre, non solo con `--debug`.

### Sub-agenti (`Agent.*`)

Per un lavoro grande che si divide in parti indipendenti (un parser e un generatore, due moduli di un porting) l'agente principale, il
**coordinatore**, può lanciare dei sub-agenti che lavorano insieme. Il modello decide da solo quando serve; tu puoi anche chiederlo
("fai fare il parser a un agente e il generatore a un altro"). Non servono per i lavori piccoli.

- **`Agent.Run`** avvia gli agenti in parallelo e aspetta che finiscano. Per ognuno servono un `name`, un `task`, un `acceptance` (come
  capire che ha finito, controllabile da lui: "`dotnet test --filter Parser` passa e il corpus in `tests/corpus` si legge", non
  "continua il porting") e, se serve, `readOnly`: i file condivisi che non deve toccare (AST, token, errori, serializzazione).
- **Una copia del progetto per agente** in `.ralfai/agents/<id>/work` (senza `.git`, `bin`, `obj`, `node_modules`, `target`…). Gli
  agenti compilano e provano in parallelo senza pestarsi i piedi né toccare il progetto. I file `readOnly` sono in sola lettura
  nella copia, e se un agente ne aggiunge accanto, `Agent.Apply` li rifiuta.
- **`Agent.Apply <id>`** porta le modifiche dell'agente nel progetto, file per file. Un file che nel progetto è cambiato dopo la
  copia è un **conflitto**: non viene toccato e te lo dice (la versione dell'agente resta nella sua copia). Le modifiche passano dal
  registro, quindi `/undo` le annulla. Se tutto è applicato la copia viene cancellata; altrimenti resta.
- **`Agent.Results`** elenca gli agenti già eseguiti, anche di sessioni precedenti; **`Agent.Discard <id>`** butta la copia senza applicare.
- **Il coordinatore integra**: legge i resoconti, applica ciò che accetta e poi fa girare lui la build e tutti i test, perché ogni
  agente ha provato solo la sua copia.
- **Un agente bloccato non ferma gli altri.** Ognuno ha un tetto di chiamate ai tool e di tempo; se fallisce, scade o arriva al
  tetto, il suo resoconto e le modifiche già fatte restano in `result.json` / `result.md` e in `Agent.Results`, e il coordinatore decide se
  applicarle, rifarle o farle da sé. Esc interrompe tutti.

```json
"SubAgents": { "Enabled": true, "MaxParallel": 3, "MaxPerTurn": 8, "TimeoutMinutes": 15, "MaxToolCalls": 60, "MaxCopyMegabytes": 500 }
```

`MaxParallel` agenti girano insieme (gli altri aspettano), `MaxPerTurn` è il numero massimo di agenti in un turno del coordinatore,
`TimeoutMinutes` e `MaxToolCalls` valgono per ciascun agente, e una copia più grande di `MaxCopyMegabytes` (senza `bin`/`obj`) viene
rifiutata. `"Enabled": false` toglie gli strumenti.

Un sub-agente ha gli stessi strumenti dell'agente principale (file, `DotNet.*`, immagini) ma radicati nella sua copia, e non ha né voce,
né generazione di immagini, né sub-agenti suoi. I permessi sono quelli della sessione: se un agente vuole un comando che chiede il permesso
(`dotnet run`…), la domanda arriva a te, una alla volta, e un "sempre" vale per tutti. I costi di ogni agente finiscono in
`cost-history.jsonl`. Nel progresso i loro strumenti compaiono come `[nome] FileSystem.WriteFile`.

Limiti onesti: gli agenti non si vedono tra loro, quindi il lavoro va diviso per file (due agenti sullo stesso file producono un
conflitto in `Apply`, non un'unione); la copia costa disco e tempo su progetti grandi; più agenti vuol dire più chiamate al modello nello stesso minuto
(limiti di velocità del provider) e più token. Le copie sono grandi: aggiungi `.ralfai/agents/` al `.gitignore`.

### Annullare le modifiche (`/undo`)

A fine turno, se l'agente ha cambiato dei file, compare un riepilogo:

```text
✎ 5 file changed · /undo to revert
    - old.txt  [deleted]
    ~ README.md  +1 -0
    + src/App/Program.cs  [new, 12 lines]
```

`/undo` (anche dal menu `/`) mostra cosa verrebbe annullato, chiede conferma e riporta tutto com'era prima di quel turno:
i file modificati o cancellati tornano al contenuto di partenza, quelli nuovi vengono rimossi (insieme alle cartelle rimaste
vuote). Si può ripetere per tornare indietro di più turni.

- **Come funziona**: prima di ogni modifica fatta con i tool (`WriteFile`, `EditFile`, `ReplaceInFiles`, `DeleteFile`, gli
  strumenti per le immagini) il file viene copiato in `.ralfai/undo/<turno>/`. Le modifiche dei comandi esterni
  (`dotnet new`, `cargo new`…) si riconoscono confrontando l'elenco dei file prima e dopo il turno. Non serve git.
- **Cosa non si può annullare**: un file che esisteva già e che un *comando* ha modificato o cancellato (per esempio
  `dotnet add package` su un `.csproj`): il suo contenuto precedente non è stato salvato, quindi è solo segnalato come
  "cannot be reverted". Cartelle di build (`bin`, `obj`), `.git` e `.ralfai` non sono controllate.
- **Sicurezza**: se hai modificato a mano un file *dopo* il turno, `/undo` non lo sovrascrive e lo elenca tra i saltati.
  Funziona anche per un turno annullato con `Esc` o finito in errore.
- **Configurazione**: `"Undo": { "Keep": 10 }` sono i turni conservati (`0` disattiva tutto). Le copie stanno nella cartella
  del progetto, come il log di sessione: se il progetto contiene segreti, anche le copie li contengono.

### Registro delle richieste (`PROMPTS.md`)

Ogni richiesta che invii viene aggiunta da RalfAI stesso a `PROMPTS.md` nella radice della cartella target, prima che il
modello cominci a lavorare:

```markdown
## 31. "Aggiungi lo scenario RUST, con lo scaricamento dello strumento se manca"

_2026-10-23 16:30_
```

Una richiesta su più righe o più lunga di 100 caratteri ha un titolo breve e il testo completo sotto (fino a 4.000
caratteri). La numerazione prosegue dal numero più alto già nel file, qualunque formato abbia (`12. "testo"` o
`## 12. "testo"`), quindi i file scritti a mano o da versioni precedenti continuano a funzionare. Non costa nessuna chiamata
al modello, che infatti non è più incaricato di scriverlo, e non compare tra le modifiche annullabili con `/undo`.
Con `"PromptLog": { "File": "" }` si disattiva; un altro nome di file si indica nella stessa chiave.

### Permessi sui comandi

I tool sui file lavorano solo dentro la cartella del progetto e si possono annullare con `/undo`. I tool che lanciano
processi (`DotNet.*`, `Rust.*`, `Shell.*`) possono invece eseguire qualunque cosa, quindi passano da una politica:

- **Senza chiedere** (il flusso normale): `dotnet build/test/restore/new/add/format/publish/pack…`, `cargo build/check/test/new/add/fmt/clippy/doc…`,
  `rustup show` e le sole richieste di elenco.
- **Chiedono prima**: ciò che esegue il codice del progetto o altro codice (`dotnet run`, `dotnet exec`, `cargo run`), ciò che scarica o
  installa software (`dotnet tool`, `dotnet new install`, `cargo install`, `rustup target add`, `rustup toolchain install`, l'installazione
  di Rust), ciò che parla con un registro di pacchetti (`publish`, `login`) e tutto ciò che non è in elenco.

Quando serve un permesso compare, sopra lo spinner:

```text
⚠ Permission needed - this runs the project's code
    dotnet run --project src/App
    [y] allow once   [a] always allow dotnet run* this session   [t] allow everything until this request ends   [n] deny (Esc too)
```

`y` lo consente una volta, `a` per il resto della sessione (la regola è `dotnet run*`), `n` o `Esc` lo rifiuta; un comando rifiutato
non viene richiesto di nuovo nella stessa sessione e il modello riceve il motivo, così può scegliere un'altra strada o dirti di
eseguirlo tu. Mentre la domanda è sul schermo `Esc` non interrompe il turno: i tasti rispondono alla domanda.

**`t` - "procedi fino alla fine".** Smette di chiedere per tutto il resto della richiesta in corso (anche per i sub-agenti) e le domande
ricominciano alla richiesta successiva. Non scavalca le regole `Deny` né i comandi già rifiutati. Va data con questo tasto (nel portale
con il pulsante «Consenti tutto fino alla fine della richiesta»): scriverlo nel prompt non cambia i permessi, perché lo stesso testo potrebbe
stare in un file o in una pagina web che Ralf legge. Per non essere mai interrogato, `"Mode": "allow"` o regole `Allow` nel config.

Configurazione (`Permissions` nel config):

```json
"Permissions": {
  "Mode": "ask",
  "Allow": [ "dotnet run*", "cargo run*" ],
  "Deny":  [ "dotnet nuget push*", "cargo publish*" ]
}
```

- `Mode`: `ask` (predefinito), `allow` (mai domande, come prima di questa funzione; vale ancora l'elenco `Deny`), `deny` (niente domande, ciò che
  non è consentito è rifiutato).
- Le regole sono glob sulla riga di comando in minuscolo, con `*`. Ordine: `Deny`, poi `Allow`, poi i "sempre" della sessione, poi l'elenco
  predefinito di ciò che chiede, poi quello di ciò che passa, infine la modalità.
- **Senza nessuno a cui chiedere** (input da pipe, script, Jupyter, Studio): un comando che richiede il permesso viene rifiutato e il modello
  riceve il messaggio. Per questi casi aggiungi i comandi a `Allow` o imposta `"Mode": "allow"`.
- Limite onesto: `build` e `test` eseguono comunque codice del progetto (target MSBuild, test), e un agente può scrivere un `.csproj` con
  un'azione `Exec`. La politica evita i casi evidenti, non è un sandbox.

### La shell (`Shell.Run`)

Oltre ai tool dedicati (`FileSystem.*`, `DotNet.*`, `Rust.*`) Ralf può eseguire un comando in una shell vera. È in tutti i contesti,
solo per l'agente principale (i sub-agenti non l'hanno), e ogni comando passa dalla politica dei permessi qui sopra.

| `shell` | Cosa esegue |
|---|---|
| `auto` (predefinita) | Windows: PowerShell 7 (`pwsh`) se c'è, altrimenti Windows PowerShell. Linux/macOS: `bash`, altrimenti `pwsh`. |
| `powershell` | Windows PowerShell 5.1 (solo Windows). |
| `pwsh` | PowerShell 7. |
| `cmd` | Prompt dei comandi (solo Windows; un comando su una riga). |
| `bash` | Su Windows quello di Git for Windows, non lo stub di WSL (che è la shell `wsl`). |
| `wsl` | La distribuzione WSL predefinita, per comandi Linux (`wsl --cd <cartella> --exec bash -c …`). Serve almeno una distribuzione (`wsl --install`). |

Parametri: `command`; `shell`; `workingDirectory` (relativa alla cartella del progetto, non può uscirne); `timeoutSeconds` (predefinito 120,
massimo 600: allo scadere si uccide tutto l'albero dei processi). Il risultato riporta shell, cartella, codice di uscita e durata, poi
stdout e stderr insieme; un output lungo mantiene l'inizio e la fine e dice quanti caratteri ha omesso. Il comando non riceve input (stdin chiuso)
e per PowerShell il testo viaggia codificato, quindi apici e caratteri speciali non si rompono.

Differenze rispetto ai permessi degli altri tool:

- **Ogni comando chiede**, non c'è un elenco di comandi "innocui": solo `Allow` o `"Mode": "allow"` evitano la domanda.
- **`a` (sempre) vale per quel solo comando**, identico: un pattern ammetterebbe anche `ls; rm -rf x`.
- Le regole **`Allow` non coprono i comandi concatenati** (`;` `&` `|` `<` `>`, apice inverso, `$(`, a capo): quelli chiedono sempre.
- Le regole **`Deny` valgono anche per ogni pezzo** di una concatenazione, e anche con `"Mode": "allow"`.
- Le regole si scrivono con il nome della shell davanti, in minuscolo: `"Allow": ["pwsh get-childitem*", "bash ls*"]`,
  `"Deny": ["*remove-item*", "*rm -rf*"]`. Nella domanda un a capo si vede come `⏎`.

```json
"Shell": { "Enabled": true, "ScrubEnvironment": false, "DefaultTimeoutSeconds": 120, "MaxTimeoutSeconds": 600, "MaxOutputChars": 20000 }
```

`Enabled: false` toglie lo strumento e la sua riga nel prompt. `ScrubEnvironment: true` toglie dall'ambiente del comando le variabili con
`KEY`, `SECRET`, `PASSWORD`, `TOKEN`, `CREDENTIAL` o `CONNECTIONSTRING` nel nome (per impostazione predefinita il comando eredita tutto, come in
un terminale tuo).

Limiti onesti: non è un sandbox. Il comando gira con i tuoi privilegi, parte dalla cartella del progetto ma può uscirne, leggere file e
variabili (chiavi comprese) e usare la rete; la conferma e la regola `Deny` sono le difese. Senza nessuno a cui chiedere (input da pipe, Jupyter)
un comando che richiede il permesso è rifiutato. Nel portale web è spenta di default (vedi `src/RalfAI.PortalApp/README.md`).

### Contesto: compattazione dei risultati vecchi

Ogni chiamata al modello rimanda l'intera conversazione, e in una sessione lunga la maggior parte è output vecchio dei tool: file letti, corpi
interi di file scritti, log di build, screenshot. RalfAI sostituisce il grosso di ciò che è vecchio con un segnaposto **nella copia inviata al
modello**; la sessione, il log e `/undo` non cambiano:

- un risultato vecchio diventa `[earlier tool result omitted to save context: 5,016 characters. It began: "...". Call the tool again if you need its content.]`;
- il corpo di un file scritto, negli argomenti di una vecchia chiamata, diventa i primi 60 caratteri più `[N characters omitted…]` (il percorso resta);
- le immagini restano solo negli ultimi 2 messaggi dell'utente.

Gli ultimi 20.000 caratteri di output dei tool restano interi, così l'agente conserva la memoria di ciò che sta facendo adesso. I segnaposto sono
identici a ogni chiamata (e non dipendono dalla lingua del computer), quindi il prefisso del prompt non cambia e la cache del provider continua a servire.
Con `--debug` compare un avviso quando la compattazione aumenta.

```json
"Context": { "Compaction": "on", "RecentToolChars": 20000, "CompactMinChars": 600, "KeepImages": 2 }
```

`Compaction: "off"` la spegne; `RecentToolChars` è la finestra "intera" (più stretta = più risparmio, ma il modello può dover rileggere); sotto
`CompactMinChars` nulla viene sostituito. **Misure** (sessione di 3 turni su 10 moduli da 76 KB: leggili tutti, rinomina un metodo, due domande):
token in ingresso circa 256.000 senza compattazione, 178.000 con finestra 30.000, 155.000 con 20.000 (predefinito), 92.000 con 15.000, stessi file e risposte
corrette, tempi simili. Con 60.000 non si guadagnava nulla. Sessioni molto più lunghe risparmiano di più.

### Log di sessione

In `.ralfai/` di ogni progetto restano due file con compiti diversi:

- **`session.md`** - il resoconto leggibile: richieste, chiamate ai tool, risposte e ragionamento. Argomenti e output dei tool sono accorciati a
  `Log:ToolOutputChars` caratteri (2.000; `0` = per intero), così un file letto non resta lì per sempre. Oltre `Log:MaxMegabytes` (5; `0` = mai) viene
  rinominato `session.<data-ora>.md` e ne inizia uno nuovo.
- **`session.jsonl`** - ciò che serve per riprendere: un oggetto JSON per messaggio dell'utente o dell'agente, e nient'altro. È piccolo, si legge in
  un attimo e non dipende dal parsing del Markdown; una riga rovinata da un'interruzione non fa perdere il resto. Un progetto che ha solo il vecchio
  `session.md` viene convertito alla prima apertura (prima dell'eventuale rotazione, quindi la conversazione non si perde).

Alla ripresa il modello riceve solo la parte più recente (`History:ResumeMaxTokens`, 30.000 token stimati). Se una parte più vecchia è stata lasciata fuori, in
testa trova una **nota** con le richieste precedenti dell'utente, una riga ciascuna (le ultime 25, in ordine), e l'invito a controllare i file e `PROMPTS.md`
invece di indovinare. Costa poche centinaia di token e non richiede nessuna chiamata al modello. Su un progetto reale da 3 MB: migrazione in 0,1 s la
prima volta, 1 ms dopo; la storia di ripresa pesa 113 KB.

### Simboli e terminale (`--ascii`)

Frecce, puntini, righe e icone dell'interfaccia hanno bisogno di un terminale che le mostri. Su Windows una console aperta con la codepage OEM (850, 437…)
non sa rappresentarle e le scrive come `?`: era il `❯` del prompt che compariva come `?`. All'avvio RalfAI sceglie:

- **terminale moderno** (Windows Terminal, anche quando apre `cmd` come terminale predefinito; VS Code, ConEmu, WSL; un locale UTF-8
  su Linux/macOS) o **uscita rediretta** (file, pipe): l'uscita passa a UTF-8 e i simboli si vedono. Su Windows il terminale moderno
  si riconosce dalla console "pseudo" (ConPTY) che usa, oltre che da `WT_SESSION`;
- **altrimenti**: i simboli vengono sostituiti con caratteri semplici **della stessa larghezza** (`→` diventa `>`, `…` diventa `.`,
  le righe diventano `-`, `✎` diventa `~`, un'emoji due caratteri). La stessa larghezza conta: con sostituti più lunghi (`...`) le
  righe andavano a capo dove Spectre non se l'aspettava, e menu e spinner si ridisegnavano uno sotto l'altro. Le lettere accentate si
  vedono sempre.

Si forza con `"Ui": { "Glyphs": "ascii" }` (valori `auto`, `unicode`, `ascii`; variabile d'ambiente `RALFAI_Ui__Glyphs`) oppure con `--ascii` sulla riga di comando.
Anche l'input da pipe viene letto come UTF-8 (prima "è" arrivava come `├¿`) e il testo incollato dalla clipboard di Windows non perde più i caratteri fuori dalla codepage OEM.

### Header e footer fissi (`Ui:FixedFrame`, `--no-frame`)

Nella CLI le prime due righe del terminale sono l'**header** (versione, contesto, modello, cartella) e le ultime due il **footer** (i tasti, `F1 help · F5 clear · F6 context · …`, e a destra i turni e il costo della cartella). Non scorrono mai: la conversazione scorre solo nello spazio in mezzo, quindi si vede sempre dove si è. Cambiando contesto o cartella (`F6`, `F7`) l'header si aggiorna.

Il terminale limita lo scorrimento alle righe centrali (regione di scorrimento ANSI). Conseguenza: le righe che escono dall'alto di quella zona **non entrano nella cronologia del terminale**; per rileggere il passato si usa il log della sessione (`session.md`) o `--no-frame`. Le finestre a tutto schermo (`F1`, `F6`, `F7`) coprono tutto e a chiusura restituiscono le barre; se si ridimensiona la finestra le barre si ridisegnano da sole.
Non c'è con input da pipe, con uscita rediretta, con un terminale senza ANSI o una finestra più piccola di 40×10. Si spegne con `"Ui": { "FixedFrame": false }` o `--no-frame`.

### RalfAI Studio (finestra)

`ralfs [cartella] [--config <file o cartella>]` apre una finestra con **una tab per cartella**, ognuna una sessione a sé (motore, conversazione e richiesta in corso propri: più sessioni lavorano insieme). Si installa con `.\ops\install-tool.ps1 -Tool ralfs` (vedi in fondo); `ralfs --version` e `ralfs --help` rispondono nel terminale.

- **Con una cartella** apre quella sessione; le altre si aggiungono con **+** (scelta di una cartella). Una cartella già aperta non si duplica: si mostra la sua tab.
- **Senza argomenti** riapre le sessioni che erano aperte all'ultima chiusura, nello stesso ordine e con la stessa tab in primo piano. Una cartella sparita viene saltata; una che non si riesce ad aprire viene elencata in un avviso. Se non c'è niente da riaprire usa l'ultima cartella della CLI, altrimenti chiede una cartella.
- L'elenco si salva a ogni cambiamento (apri, chiudi, cambia tab), in `%LOCALAPPDATA%\RalfAI\studio-sessions.json`: torna anche dopo una chiusura anomala.
- Il pallino sulla tab dice cosa fa la sessione: grigio pronta, azzurro che pulsa al lavoro, giallo in attesa di una tua risposta (un comando che chiede conferma compare come riquadro nella chat di quella sessione). Chiudere una tab che sta lavorando chiede conferma e interrompe la richiesta.
- La bozza del prompt resta con la sessione quando cambi tab.
- **Una sola finestra per utente.** Un secondo `ralfs <cartella>` (o `RalfAI.Studio.exe`) non apre un'altra finestra: passa la cartella a quella già aperta, che la porta in primo piano e apre la tab, e termina subito (circa 0,1 s). Senza cartella porta solo la finestra in primo piano. Lo scambio avviene prima che il secondo processo crei finestre, con un mutex con nome (chi è il primo) e una named pipe riservata all'utente corrente (la cartella). Se la prima finestra sta ancora partendo, il secondo processo aspetta fino a 8 s; se nessuno risponde lo dice in un avviso. `--config` di un secondo avvio è ignorato: vale quello della finestra aperta.

Come la CLI usa `config.json`, i contesti e la memoria della cartella.

**Aspetto.** Piatto, con i comandi nativi di Windows: in alto una **barra degli strumenti** (`ToolStrip`) con tutti i pulsanti, sotto le **tab**, poi la conversazione (o i file) e il prompt, in basso una **barra di stato** (`StatusStrip`). Barra degli strumenti, tab e barra di stato non scorrono mai: scorre solo la conversazione, che segue la fine finché non scorri verso l'alto.

- **Barra degli strumenti:** *Open folder…*, *Close tab* | *Chat*, *Files* (quello attivo è premuto) | *Attach*, *Send*, *Stop* | *New file*, *New folder*, *Import…*, *Rename*, *Copy to…*, *Move to…*, *Delete* | *Save*, *Discard*, *Close file*. Un pulsante è grigio quando non si può usare: *Send* senza testo o mentre l'agente lavora, *Stop* se non lavora, i comandi sui file fuori dalla vista Files o senza selezione, *Save* e *Discard* senza modifiche non salvate. Il suggerimento (tooltip) di ogni pulsante spiega cosa fa.
- **Barra di stato:** a sinistra lo stato (*ready*, cosa sta facendo l'agente, *waiting for your answer…*, oppure il messaggio dell'ultima operazione sui file) e le note sugli allegati rifiutati; a destra contesto, modello, turni e costo, cartella. Segue la tab attiva.
- **Modello di ogni tab:** a destra della barra degli strumenti il menu *Model: …* mostra il modello della tab attiva e permette di sceglierne un altro; ogni tab ha il suo. Cambiando, la conversazione continua con il nuovo modello (un nuovo motore sulla stessa cartella riprende la conversazione dal log) e in chat compare *Now talking to …*. Il menu è grigio mentre una richiesta è in corso e non compare se la configurazione offre un solo modello. La scelta è ricordata per cartella (`connection:` in `.ralfai/config.yaml`) e ripristinata a ogni apertura; se quel modello non è più configurato si usa quello predefinito. I modelli offerti sono quelli di `config.json` con la chiave presente (una chiave ancora `<your-…>` esclude il provider): il modello predefinito di ciascun provider (`AzureAIFoundry:ModelId`, `OpenAI:ModelId`, `Anthropic:ModelId`) e, in più, quelli elencati sotto `Models` del provider, per esempio `"AzureAIFoundry": { "ModelId": "gpt", "Models": { "deepseek": { "ModelId": "DeepSeek-R1" } } }` oppure `"OpenAI": { "ModelId": "gpt-5.1", "Models": { "gpt-5.1-mini": {} } }`. Il costo di ogni richiesta usa il prezzo (`Pricing`) del provider e del modello scelti.
- **Una tab che ne pilota un'altra (sessione master):** con due o più tab aperte, l'agente di una tab può passare lavoro a un'altra con tre strumenti: `Session_List` (le altre tab: nome, cartella, stato, modello), `Session_Send` (manda un messaggio a una tab, come se lo avessi scritto lì, e attende la risposta) e `Session_Read` (legge la fine della conversazione di un'altra tab senza scrivere). Si usa a parole, per esempio «chiedi alla tab `documenti` di riassumere il README e poi usa il riassunto qui». La tab guidata è una tab vera: il messaggio compare nella sua conversazione con «from <master>», lavora nella sua cartella, con il suo modello e il suo contesto, e **se ha bisogno di un permesso la domanda compare a te in quella tab**: il master non può rispondere al posto tuo (finché non rispondi il master attende). Limiti: una tab occupata viene rifiutata; una tab che sta venendo guidata non può guidarne un'altra (niente giri a vuoto); al massimo `Sessions:MaxSendsPerTurn` messaggi (5) per ogni tua richiesta; attesa massima `Sessions:TimeoutMinutes` (15) dopo cui la tab guidata continua e il master può leggerla più tardi; risposte tagliate a `Sessions:MaxReplyChars` (8000); **Stop sul master interrompe anche la tab che sta aspettando**. Si spegne con `"Sessions": { "Enabled": false }` in `config.json` (gli strumenti, che occupano un po' di contesto a ogni richiesta, non vengono più offerti).
- **Aspetto e font:** la finestra parte **massimizzata** (la dimensione normale è quella a cui torna). Il pulsante *Font…* a destra della barra degli strumenti apre la finestra dei caratteri di Windows, con tutti i font installati: la famiglia e la dimensione scelte valgono per la pagina (conversazione, tab, file, prompt, dimensione del testo di Monaco) e per le barre native, subito e a ogni avvio successivo (`%LOCALAPPDATA%\RalfAI\studio-layout.json`, dimensione da 8 a 28 pt; predefinito Segoe UI 11 pt, più grande di prima). Il blocco del prompt è più alto (almeno circa cinque righe) e si ridimensiona trascinando l'angolo in basso a destra; il codice nelle risposte resta in Consolas. Con un carattere molto grande su una finestra stretta i pulsanti che non entrano finiscono nel menu «»» a fine barra.
- **Prompt:** **Invio va a capo**, **Maiusc+Invio** (o Ctrl+Invio) **invia**, come nella CLI dove Invio va a capo e Ctrl+Invio invia. Il prompt è bloccato mentre l'agente lavora; **Stop** interrompe.
- Il tema chiaro/scuro della pagina segue Windows; le barre native restano chiare (il tema scuro non è stato provato).
- Gli appunti e la sessione master: gli appunti ci sono (sotto), la sessione master arriva nella fase successiva (vedi ROADMAP).

**Vista Files.** I pulsanti **Chat / Files** della barra degli strumenti cambiano la vista della tab; il prompt e la barra di stato restano, quindi si può scrivere all'agente mentre si guardano i file.

- A sinistra la cartella della sessione (cartelle prima, poi file; `.git` e `.ralfai` nascosti). Un clic seleziona, un doppio clic entra in una cartella o apre un file; `..` risale. Non si esce mai dalla cartella della sessione.
- **New file / New folder** (nel posto in cui sei), **Rename**, **Copy to…**, **Move to…** (la barra degli strumenti apre sopra l'elenco una riga in cui si scrive il nome o la cartella di destinazione, vuota = la radice), **Delete** (chiede conferma e manda nel Cestino, quindi si può recuperare), **Import…** (sceglie file da qualsiasi parte del disco e li copia nella cartella). Se un nome è già preso, Copy e Import numerano il nuovo (`a (2).txt`); Rename e Move rifiutano.
- A destra l'editor **Monaco**, anche per file nuovi: colorazione per tipo di file, il JSON è validato. **Ctrl+S** o **Save** (barra degli strumenti) salva; il punto ● accanto al nome dice che ci sono modifiche non salvate. **Discard** rilegge il file; non si apre un altro file finché ci sono modifiche non salvate.
- Si aprono solo file di testo fino a 2 MB (binari e file grandi vengono rifiutati con un messaggio). Il BOM UTF-8 di un file che lo aveva resta; i file nuovi non lo hanno.
- Il file aperto e le modifiche non salvate restano con la sessione quando cambi tab.

**Allegati dagli appunti.** Il pulsante **Attach** della barra degli strumenti (o **Ctrl+V** nel prompt quando gli appunti contengono file o un'immagine) allega al **prossimo messaggio di quella sessione** ciò che hai negli appunti di Windows: file copiati in Esplora risorse, oppure un'immagine (per esempio uno screenshot). Il testo incollato resta un normale incolla.

- Gli allegati compaiono come etichette sopra il prompt, con una × per toglierli; restano con la sessione finché non mandi il messaggio. Nella conversazione il messaggio mostra il testo che hai scritto e sotto `📎 nome, nome`.
- Un file che è già nella cartella della sessione viene usato dov'è; ogni altro file (e un'immagine senza file) viene salvato in `.ralfai/attachments` della cartella, con un numero se il nome è già preso, così l'agente lo legge per percorso. Al modello arriva il testo più l'elenco dei percorsi; le immagini gli vengono anche mostrate (come con `@immagine.png`, che in Studio funziona ora come nella CLI).
- Limiti: 12 allegati per messaggio, 10 MB per file (le immagini oltre 20 MB sono rifiutate, quelle grandi vengono ridotte a 2048 px), niente cartelle (si importano in Files e si nominano nel messaggio). Un rifiuto compare come nota accanto alle etichette.
- Le copie in `.ralfai/attachments` restano finché non le togli tu (togliere l'etichetta non le cancella); quella cartella non appare in Files e `/undo` non la tocca.
- Monaco è incluso nell'app (`wwwroot\lib\monaco`, versione 0.52.2, licenza MIT): non serve la rete. Ci sono i linguaggi di base e il servizio del JSON; i servizi di TypeScript, CSS e HTML (circa 7 MB) non sono inclusi, quindi quei file hanno colorazione ma non suggerimenti.
- Ogni scrittura è annunciata a `FileChangeNotifier`: se l'agente sta lavorando, il suo `/undo` riporta indietro anche le modifiche fatte da qui durante quel turno. Fuori dai turni non si registra niente (una modifica a mano non è una modifica dell'agente).

Senza installare si lancia dalla build (`src\RalfAI.Studio\RalfAI.Studio\bin\Debug\net11.0-windows\RalfAI.Studio.exe`); anche così vale la finestra unica.

### Cronologia: scorrere indietro (`Ui:FullScreen`)

La conversazione resta nella cronologia del terminale: si scorre indietro con la rotella o con la barra di scorrimento.
Le finestre a tutto schermo (aiuto `F1`, menu dei contesti `F6`, scelta della cartella `F7`) si aprono sopra la
conversazione e, quando si chiudono, la lasciano com'era. `F5` (`/clear`) pulisce lo schermo di proposito.

Prima tutta la sessione girava nello "schermo alternativo" del terminale (come vim e less), che non ha cronologia. Si può
ancora scegliere con `"Ui": { "FullScreen": true }` o `--fullscreen`: all'uscita il terminale torna com'era, ma non si scorre
indietro.

### Vedere le immagini del progetto (`Image.View`)

Tutto il lavoro con le immagini (allegati, `Image.View`, generazione, modifiche, limiti) è spiegato in [IMAGES.md](IMAGES.md).

L'agente può guardare le immagini della cartella (PNG, JPEG, GIF, WebP), non solo leggerne il nome: lo strumento
`Image.View` riceve fino a 8 percorsi per chiamata e il modello vede le immagini subito dopo. Serve per descrivere uno
stile grafico, leggere uno screenshot, confrontare versioni di un disegno. Con `detail: low` le immagini sono ridotte a
512 px (costa poco, basta per stile e composizione); con `high` (predefinito) a 1536 px. Gli SVG sono testo e si leggono
con `ReadFile`.

- Le immagini sono allegate solo durante il turno che le ha chieste; nei turni dopo resta la descrizione fatta dal modello
  (non vengono rimandate a ogni richiesta). Per riguardarle l'agente richiama lo strumento.
- Per un modello che non accetta immagini: `"Images": { "View": false }`.
- Diverso dagli allegati (`@file.png` o `Ctrl+V` nel prompt), che scegli tu: con `Image.View` è l'agente a decidere quali
  guardare.

### Generare immagini da riferimenti (`Image.GenerateAI`)

Con un modello di immagini configurato (`AzureAIFoundry:ImageModelId` o `OpenAI:ImageModelId`), `Image.GenerateAI` crea
un'immagine dal testo. Con `referencePaths` riceve anche **immagini del progetto come riferimento**, fino a 16: il
generatore vede i pixel, non solo la descrizione, quindi mantiene l'identità di un personaggio, uno stile o una
composizione. Esempio da chiedere a Ralf: "genera `poses/marco/saluta.png` 1024×1024 usando `refs/marco1.png` come
riferimento, mentre saluta". Con riferimenti la richiesta va all'endpoint `images/edits`.

- WebP e GIF vengono convertiti in PNG (l'endpoint accetta solo PNG e JPEG); oltre 2048 px vengono ridotti.
- Le parti **trasparenti** diventano bianche, sia per i riferimenti sia per `Image.View` e per gli allegati: i modelli
  vedono la trasparenza come nero (un disegno su sfondo trasparente veniva descritto "su fondo nero" e il generatore lo
  ridisegnava su nero). Per un risultato con sfondo trasparente c'è `transparentBackground`.
- Dopo la generazione conviene far controllare il risultato a Ralf con `Image.View`.

### Progresso e costi

Lo spinner mostra preparazione, rate limit, attesa modello, tool, estrazione usage e salvataggio.
`F8` o `--debug` mantiene il log operativo a schermo. Non viene inventato o esposto il
chain-of-thought privato: sono mostrate solo operazioni osservabili ed eventuale reasoning
esplicitamente restituito dal provider.

### Streaming, ragionamento e velocità

Risposta e ragionamento arrivano a righe mentre il modello li produce, senza aspettare la fine:

- **Ragionamento**: sezione `✻ Thinking` in grigio corsivo. È il riassunto del ragionamento che il
  provider sceglie di esporre (API Responses di Foundry/OpenAI) oppure il testo tra `<think>…</think>`
  dei modelli che lo emettono inline. Non è la catena di pensiero nascosta del modello. Si disattiva
  con `"Reasoning": { "Summary": "off" }`; se il modello non lo supporta, RalfAI lo disabilita da solo
  per la sessione e riprova.
- **Risposta**: sezione `agent`; i testi prima e dopo una chiamata a tool restano separati da una riga vuota.
- **Velocità**: sulla riga dello spinner, mentre genera: `~42 tok/s · avg 38 · session 35 · ~1.240 out tok`
  seguita dalla coda della riga in scrittura. `tok/s` è la velocità istantanea (ultimi 2 secondi),
  `avg` la media del turno, `session` la media dei turni conclusi. Il `~` indica un valore stimato dal
  testo ricevuto (≈4 caratteri per token) finché il provider non comunica l'uso reale.
- A fine turno la riga finale riporta anche `N tok/s (session avg M)`; i token di ragionamento nascosti
  contano nel totale reale ma non scorrono a schermo, quindi la velocità istantanea è un minimo.

Dopo ogni risposta compaiono durata, token e costo stimato. Lo storico JSON Lines è:

```text
<progetto>/.ralfai/cost-history.jsonl
```

Configurare le tariffe USD per milione di token:

```json
"Pricing": {
  "openai": {
    "gpt-5.1": { "InputUsdPerMillionTokens": 1.25, "OutputUsdPerMillionTokens": 10.0 }
  }
}
```

## RalfAI Studio (Blazor Hybrid)

La finestra (barra degli strumenti e di stato native, tab per cartella, vista Files con Monaco, allegati dagli appunti) è descritta sopra, in "RalfAI Studio (finestra)". Richiede Windows, il .NET 11 Desktop Runtime e WebView2. Si installa come tool `ralfs` (sezione sotto); senza installare:

```bash
dotnet run --project src/RalfAI.Studio/RalfAI.Studio -- D:\progetto
```

## Client Decision (`IDecisionClient`)

Per classificare, instradare o dare un punteggio senza generare testo (modello `Microsoft-Decision-1` su
Foundry). Config (stesso file di Ralf, gruppo `AzureAIFoundry`): `Endpoint`, `ApiKey` e, opzionale,
`DecisionModelId` = nome del **deployment** (default `Decision-1`).

```csharp
using RalfAI.Decisions; using RalfAI.Providers;

IDecisionClient decision = DecisionClientFactory.CreateFromConfigFile(@"D:\Configurations\RalfAI\config.json");
var r = await decision.DecideAsync(new DecisionRequest("raccatta il computer dal tavolo",
    new Dictionary<string, DecisionQuestion>
    {
        ["verb"] = DecisionQuestion.Choice("Quale azione?", new Dictionary<string, string>
            { ["take"] = "prendere un oggetto", ["look"] = "guardarsi intorno", ["go"] = "spostarsi" })
    }));
Console.WriteLine($"{r["verb"].Choice} ({r["verb"].Confidence:P0})");   // take (99%)
```

Tipi di domanda: `Choice` (un'opzione + probabilità di ciascuna), `Noul` (probabilità sì/no), `Score` (livelli
ordinati, punteggio pesato). Più domande sullo stesso stato stanno in un'unica richiesta. Con la DI:
`services.AddRalfDecision()` (usa l'`IConfiguration` registrata). Soglie e opzione "non so" vanno scelte da chi
chiama: il modello non spiega la risposta.

## Installazione/aggiornamento dei tool (`ralf` e `ralfs`)

```powershell
.\ops\install-tool.ps1                  # ralf (CLI), globale
.\ops\install-tool.ps1 -Tool ralfs      # ralfs (finestra Studio)
.\ops\install-tool.ps1 -Tool all        # tutti e due
.\ops\install-tool.ps1 -Tool all -Local # manifest locale sotto src
.\ops\install-tool.ps1 -Tool all -DryRun   # mostra cosa farebbe, non cambia nulla
.\ops\install-tool.ps1 -Feed D:\Dev\NuGetLocalFeed   # feed esplicito
```

Lo script impacchetta ogni tool nel **feed locale**, cioè la sorgente `NuGetLocalFeed` di `%APPDATA%\NuGet\NuGet.Config`
(o `-Feed`): mai dentro il repository, e nessun feed viene creato. Poi installa o aggiorna e controlla che `ralf --version` / `ralfs --version` riportino
la versione installata. Per aggiornare basta alzare `<Version>` nel progetto del tool (`src/RalfAI/RalfAI.csproj` per `ralf`, pacchetto `RalfAI`;
`src/RalfAI.Studio.Tool/RalfAI.Studio.Tool/RalfAI.Studio.Tool.csproj` per `ralfs`, pacchetto `RalfAI.Studio`) e lanciarlo.

`ralfs` è un piccolo programma console che porta con sé la finestra pubblicata (cartella `studio` del pacchetto, 16 MB, solo `win-x64`) e la avvia: un tool non può essere esso stesso
un'app Windows Forms (`PackAsTool` rifiuta `net11.0-windows`). `ralfs` torna subito al terminale; la finestra si trova in `%USERPROFILE%\.dotnet\tools\.store\ralfai.studio`.

- **Stessa versione, contenuto nuovo**: NuGet tiene in cache una versione per numero, quindi installerebbe la copia vecchia. Se un file del
  tool, del motore, dei provider o dei contesti (`config/contexts`) è più recente del pacchetto già nel feed, lo script si ferma e chiede
  una versione nuova. Se la versione è già installata e nulla è cambiato, non fa niente.
- **Tool in esecuzione** (`ralf`, oppure `ralfs`/`RalfAI.Studio`): Windows non permette di sostituire un tool in uso; lo script elenca i processi (PID e ora di avvio), salta quel tool e fa comunque l'altro, poi termina con un errore che dice cosa manca. Non chiude mai un processo.
- Il pacchetto del tool non ha dipendenze NuGet (è un `DotnetTool` autosufficiente): `RalfAI.Core`, `Abstractions` e `Providers` come pacchetti
  separati, per altri host, si impacchettano a parte con `dotnet pack -o <feed>` e una versione nuova.

## Contesti (file YAML)

Un contesto dice a RalfAI come lavorare su un tipo di progetto: ruolo, strumenti, flusso, regole. I contesti sono
**file YAML**, uno per contesto; il nome del file è il nome da usare con `--context` e nel menu `F6`
(`/switch-context`). Nel codice ne resta uno solo, **`contexts`** (Context designer), che serve a crearli e modificarli.

```yaml
name: "Note di riunione"                 # nella testata e nel menu
description: "Scrive verbali in Markdown" # una riga
tools: [FileSystem, Web_FetchUrl]        # gruppi interi o singoli strumenti
prompt: |
  Sei un assistente che lavora in {{targetFolder}}. ...
```

**Dove stanno**, dal meno al più forte (a parità di nome vince l'ultimo):

1. la **cartella dei contesti**: `Contexts:Folder` se impostato; altrimenti `contexts\` accanto al file di
   configurazione esterno (`--config` o `RALFAI_CONFIG_PATH`, per esempio `D:\Configurations\RalfAI\contexts`;
   entrambi possono indicare il file oppure la cartella, nel qual caso si usa `config.json`, altrimenti `appsettings.json`);
   altrimenti `~/.ralfai/contexts`. Mai la cartella d'installazione del tool, che un aggiornamento sostituisce;
2. `<cartella target>/.ralfai/contexts/`, per i contesti di un solo progetto.

**Contesti forniti.** Stanno nel repo in [`config/contexts`](config/contexts), con un `index.yaml` che per ognuno dà
`version`, `updated` e l'impronta SHA-256 del file (più quelle delle versioni precedenti). Sono: `dotnet` (l'ultima
versione di .NET, oggi la 11), `dotnet10`, `dotnet11`, `rust`, `markdown`, `html`. Nei tre
contesti .NET un'applicazione web, se non chiedi altro, è **Blazor Server** (`dotnet new blazor --interactivity Server`)
con **Tailwind CSS** al posto di Bootstrap (Tailwind v4 caricato con lo script `@tailwindcss/browser`, senza Node.js;
la build CSS con la CLI standalone solo se la chiedi) e JavaScript solo dove Blazor non basta, come moduli ES con una
classe per comportamento importati con `IJSRuntime` (niente funzioni su `window`). Il contesto `markdown` (versione 2) tiene i file alla
radice, con una sola eccezione: un **corso** ha una cartella per lezione (indice, roadmap e rapporto di verifica restano alla radice) e gli
esempi eseguibili sono file sorgente separati (`.cs`, `.csproj`, `.ps1`…) nella cartella `samples` della lezione. Gli
stessi file sono inclusi nel tool, quindi ci sono anche offline. Nella cartella dei contesti:

- un contesto che la cartella non ha mai avuto viene **aggiunto**;
- una versione più nuova **sostituisce** il file solo se è ancora esattamente quello scritto da RalfAI;
- un file che hai **modificato non viene mai toccato**: RalfAI dice una volta che c'è una versione nuova;
- un contesto che hai **cancellato non torna**.

Cosa è stato scritto e quando è in `.state.json`, nella cartella dei contesti (per riavere un contesto cancellato o
modificato: cancella il file e la sua voce lì dentro).

**Controllo della sorgente.** All'avvio RalfAI può leggere i contesti da una sorgente, per prendere quelli nuovi e gli
aggiornamenti senza aspettare una versione del tool:

```json
"Contexts": {
  "Source": "https://github.com/marcoparenzan/RalfAI/config/contexts",
  "Check": true,
  "CheckEveryDays": 0
}
```

- `Source`: un indirizzo web o una cartella. Gli indirizzi di pagina GitHub (`github.com/<utente>/<repo>/<percorso>`,
  anche con `/tree/<ramo>/`) vengono letti dai file grezzi (`raw.githubusercontent.com`, ramo `main` se non indicato).
  Il valore indicato è quello predefinito. Per una volta sola: `ralf --contexts-source <cartella o indirizzo>`, che
  controlla sempre.
- `Check`: `true` (anche quando manca) controlla al prossimo avvio; dopo un controllo riuscito RalfAI lo **rimette a
  `false` nel file di configurazione**. Rimettilo a `true` per un altro controllo. Il file viene riscritto tenendo
  tutte le impostazioni (cambia solo l'indentazione); se contiene commenti non viene toccato, e il controllo resta una
  volta sola.
- `CheckEveryDays`: se maggiore di 0, controlla anche quando l'ultimo controllo è più vecchio di tanti giorni.
- Se la sorgente non risponde (offline, 404) RalfAI lo dice in una riga e riprova al prossimo avvio. Un contesto della
  sorgente non valido (campo sconosciuto, strumento inesistente, nome che non è un nome di file) viene scartato.
- La sorgente decide i prompt dei contesti che scarichi: usa solo sorgenti di cui ti fidi. Gli strumenti invece restano
  quelli di RalfAI.

**Pubblicare una versione nuova di un contesto** (nel repo): modifica il file in `config/contexts`, alza `version`,
aggiorna `updated`, sposta il vecchio `sha256` in `previous` e scrivi il nuovo. Un test controlla che le impronte
corrispondano ai file.

**Creare un contesto con Ralf.** `ralf --context contexts` (o `F6` → Context designer) e chiedi, per esempio, "crea
un contesto per script Python con pytest". Il designer elenca gli strumenti disponibili, parte dal contesto più
simile, scrive il YAML e lo salva dopo averlo controllato; il nuovo contesto è subito nel menu `F6`. Strumenti del
designer: `Contexts.ListContexts`, `ReadContext`, `ListTools`, `SaveContext` (ambito `user` o `project`) e
`DeleteContext`. Per provare un contesto mentre lo progetta può anche scrivere nel progetto quando glielo chiedi (file di
esempio, immagini generate con `Image.GenerateAI` e controllate con `Image.View`, un set pilota); `/undo` annulla il turno.

**Regole del file.**

- `{{targetFolder}}` nel prompt diventa il percorso assoluto della cartella target.
- `tools` nomina gruppi (`FileSystem`, `Web`, `DotNet`, `Rust`, `StaticServer`, `Contexts`) o singoli strumenti
  (`FileSystem_ReadFile`). Un nome sbagliato blocca il file con un messaggio che elenca quelli validi.
- Gli strumenti restano codice: un contesto sceglie quali usare, non ne definisce di nuovi.
- Un file non valido (campo sconosciuto, prompt mancante, strumento inesistente) viene saltato con un avviso su
  stderr che indica la riga, senza bloccare l'avvio.
- Se la cartella ricorda un contesto che non esiste più, RalfAI parte col Context designer.

**Riga di comando.** `ralf --list-contexts` mostra la cartella e i contesti; `ralf --export-context dotnet` stampa un
contesto come YAML, come punto di partenza.

I vecchi profili Markdown con frontmatter (`~/.ralfai/profiles/*.md`, `<target>/.ralfai/profiles/*.md`) vengono
ancora letti, con precedenza più bassa dei YAML.

## Editor: menzioni `@` e cronologia

- **`@`**: digita `@` seguito da parte di un nome (`@inpcol`) e compare un elenco dei file della
  cartella target (match sul nome, poi sul percorso, poi per caratteri in ordine; sono escluse
  `bin`, `obj`, `node_modules` e le cartelle che iniziano con `.`). `↑`/`↓` scelgono, `Tab` o
  `Enter` inseriscono `@percorso/relativo`, `Esc` chiude l'elenco. Il testo arriva all'agente così
  com'è: il percorso gli dice quale file leggere.
- **`↑` / `↓`** su un prompt vuoto richiamano i prompt precedenti; `↓` torna alla bozza. La
  cronologia è per cartella, in `.ralfai/history.jsonl` (ultimi 200, esclusi i comandi `/…`).
- **`/`** apre il menu dei comandi (`/switch-context`, `/switch-folder`, `/toggle-debug`,
  `/speak`, `/clear`) filtrato mentre digiti: `↑`/`↓` scelgono, `Tab` completa, `Enter` completa e,
  se il comando è già scritto per intero, lo esegue. Sono gli stessi comandi dei tasti `F5`–`F8`.
- **Scorciatoie readline**: `Ctrl+A`/`Ctrl+E` inizio/fine riga, `Ctrl+U`/`Ctrl+K` cancellano fino
  a inizio/fine riga, `Ctrl+W` cancella la parola precedente.
- **`Ctrl+Z`** annulla l'ultima modifica (la digitazione continua si annulla a blocchi, parola per
  parola; richiamo dalla cronologia e completamenti `@`/`/` si annullano in un colpo solo).
- **Paste lungo**: con `Ctrl+V` un incolla di 6+ righe o 600+ caratteri appare come
  `[Pasted #1: 42 lines]` nel prompt e viene espanso nel testo completo all'invio (e nella
  cronologia). Non vale per l'incolla "grezzo" del terminale, che arriva tasto per tasto.
- **Immagini**: un'immagine citata con `@` (`@screenshot.png`, anche con virgolette per i nomi con
  spazi: `@"mia foto.png"`) viene allegata al messaggio e vista dal modello. `Ctrl+V` con un'immagine
  nella clipboard (screenshot, "copia immagine" dal browser) la salva in `.ralfai/attachments/` e
  inserisce la menzione; se hai copiato dei file immagine da Esplora risorse, inserisce i loro percorsi.
  In Windows Terminal usa **`Alt+V`**: `Ctrl+V` e `Shift+Insert` li gestisce il terminale, che con
  solo un'immagine nella clipboard non manda nulla a RalfAI. `Alt+V` prende sempre e solo gli allegati;
  se la clipboard contiene anche del testo, `Ctrl+V` incolla il testo. Formati: PNG, JPEG, GIF, WebP;
  fino a 8 immagini e 20 MB ciascuna; PNG e JPEG oltre i 2048 px vengono ridotti prima dell'invio. Prima
  della risposta compare una riga `📎 nome · larghezza×altezza · KB`. Serve un modello con visione;
  l'immagine resta nella conversazione della sessione, quindi pesa sui token dei turni successivi.
  Su Linux la lettura dalla clipboard richiede `wl-paste` o `xclip`; su macOS usa `@file`.
- **Altri file dalla clipboard**: `Alt+V` (o `Ctrl+V`) dopo aver copiato dei file (di qualunque tipo) in Esplora risorse o nel file
  manager inserisce una menzione `@` per ognuno, fino a 20. I file fuori dalla cartella target vengono copiati in
  `.ralfai/attachments/` (gli strumenti dell'agente non escono dalla cartella); un file con lo stesso nome ma contenuto
  diverso prende un nome numerato (`note-1.txt`). Le immagini vengono allegate come sopra; gli altri file l'agente li
  legge con `ReadFile`, che accetta solo testo: per un file binario (PDF, Word, zip) risponde che non può leggerlo.
