# Architettura

- `src/RalfAI`: frontend CLI Spectre.Console e pacchetto `dotnet tool`.
- `src/RalfAI.Core`: Agent Framework, provider, strumenti, metriche e storico costi.
- `src/RalfAI.Studio`: finestra WinForms con `BlazorWebView` sopra lo stesso `AgentEngine` della CLI (riusa `ContextRegistry`, `RalfAIConfig` e la memoria dell'ultima cartella
  dal progetto `RalfAI`). La grafica è a tre righe di una griglia CSS (header e footer fissi, in mezzo l'unica parte che scorre). `SessionHost` è una sessione (una cartella, un motore,
  la conversazione, un task per richiesta, la domanda di permesso in attesa) e non conosce la finestra: la finestra legge l'oggetto e ne ascolta `Changed`. `SessionManager` elenca le
  sessioni aperte (una tab ciascuna), quale si vede, e salva l'elenco a ogni cambiamento tramite `ISessionList` (`JsonSessionList`, in `%LOCALAPPDATA%\RalfAI`) per riaprirle all'avvio senza argomenti;
  `IDialogs` (scelta cartella e file, conferma) isola le finestre di Windows. Test in `src/RalfAI.Studio.Tests` (sessione con un modello finto, componenti con bUnit).
  La vista Files sta in tre strati: `ProjectFiles` (elenco, lettura, scrittura, crea, rinomina, sposta, copia, elimina, importa: tutto confinato nella cartella della sessione, ogni modifica annunciata a
  `FileChangeNotifier` prima di farla, così il giornale di `/undo` salva il vecchio contenuto durante un turno; l'eliminazione va nel Cestino), `FileWorkspace` (cartella sfogliata, selezione, file aperto e testo
  non salvato; sta sul `SessionHost`, quindi sopravvive al cambio di tab; gli errori diventano un messaggio) e `FilesView.razor` (UI). Monaco è in `wwwroot/lib/monaco` (0.52.2, MIT, solo i file necessari) e
  `wwwroot/editor.js` lo carica alla prima apertura, riferisce le modifiche (con ritardo di 250 ms) e Ctrl+S, e mostra il testo che il workspace gli dà (`Revision` cambia solo quando un file viene aperto o riletto, non mentre si scrive).
  La finestra è nativa intorno alla pagina: `MainForm` ha una `ToolStrip` (in alto) e una `StatusStrip` (in basso) piatte e la pagina Blazor in mezzo (tab, conversazione o file, prompt). Non decidono niente: `StudioCommands` dice per ogni comando (`Cmd`)
  se è abilitato e premuto per la sessione attiva, lo esegue (`RunAsync`) e compone lo `StatusInfo` della barra di stato; avvisa con `Changed` (da qualunque thread: la finestra rimanda sul thread dell'interfaccia). Perché i pulsanti seguano ciò che cambia, `SessionHost` ripete anche i
  cambiamenti del suo `FileWorkspace` e della bozza (solo quando passa da vuota a piena). La riga che chiede un nome o una cartella (new, rename, copy, move) è stato del `FileWorkspace` (`Prompt`/`PromptText`), la pagina la disegna soltanto. Invio/Maiusc+Invio e l'incolla
  di file sono gestiti da `ralfPrompt` (script della pagina) che chiama `SendFromKey`/`PasteAttachments` di `SessionView`.
  Finestra unica: `SingleInstance` (prima di creare qualunque finestra) prende un mutex con nome; chi lo trova preso manda la cartella per una named pipe (solo utente corrente) alla finestra aperta ed esce; la finestra la riceve su un thread del pool e apre la tab sul thread dell'interfaccia.
  Modello per tab: `Connections` (Studio) elenca dalla configurazione le connessioni usabili (provider + modello, `foundry`/`openai`/`anthropic` e i `Models` di ciascuno) e produce una configurazione di sola sovrapposizione (`AIProvider`, modello del provider, `ContextModels` per foundry) senza toccare quella dell'utente, così `ChatClientFactory`, prezzi e limiti restano invariati. `SessionHost.SwitchConnectionAsync` (solo da inattiva) crea un nuovo `AgentEngine` sulla stessa cartella e contesto, che riprende la conversazione dal log, ricollega gli eventi e salva la scelta in `.ralfai/config.yaml` (`FolderConfigStore.SaveConnection`); se la creazione fallisce la tab tiene il motore che aveva. `StudioCommands` espone elenco, scelta corrente e `SelectConnectionAsync`; la `MainForm` li disegna come menu a tendina nella barra degli strumenti.
  Sessioni che ne guidano altre: `AgentEngine.CreateAsync` accetta `extraTools` (aggiunti agli strumenti dell'agente principale e quindi soggetti agli stessi limiti, permessi e log). Studio vi passa `SessionTools` (`Session_List/Send/Read`), uno per sessione, legato al suo `SessionHost` dopo la creazione del motore (`Bind`) e passato di nuovo quando il modello viene cambiato. `Session_Send` chiama `SessionHost.Send(testo, driver)` sulla tab di destinazione e attende `Running`: la tab guidata resta una sessione normale (voce «from X» nella conversazione, proprio motore, proprio `AskAsync` per i permessi, che quindi arrivano all'utente nella sua tab). Difese: `DrivenBy` impedisce che una tab guidata ne guidi un'altra; una tab non inattiva è rifiutata; `StartTurn` (alla richiesta dell'utente, non a quelle guidate) azzera il contatore `MaxSendsPerTurn`; un `CancellationToken` annullato sul master chiama `Cancel` sulla tab guidata; l'attesa ha un timeout e la risposta un tetto di caratteri.
  Aspetto: `StudioLayout` (famiglia e dimensione in punti) è tenuto da `LayoutService` (salva in `studio-layout.json` sotto `%LOCALAPPDATA%\RalfAI`, normalizza i valori, annuncia il cambio). La pagina lo riceve da `App.razor` come variabili CSS `--font`/`--size` (`ralfLayout.apply`, che aggiorna anche la dimensione degli editor Monaco); la `MainForm` lo applica ai `Font` di `ToolStrip` e `StatusStrip`. Il comando `Cmd.Font` apre `IDialogs.PickFont` (la `FontDialog` di Windows).
  Installazione: `ralfs` (`src/RalfAI.Studio.Tool`) è un lanciatore console `net11.0` (`PackAsTool` non ammette `net11.0-windows`) il cui pacchetto contiene la pubblicazione di Studio (`MSBuild Publish` prima del pack, senza i runtime nativi delle altre piattaforme) e che la avvia.
  Gli allegati dagli appunti: `IClipboardSource` (file e immagine PNG; `FormsClipboard` legge gli appunti di Windows sul thread della finestra, dove serve un apartment single-thread) e `ClipboardAttachments` (puro e testato:
  usa il file dov'è se è nella cartella, altrimenti lo copia in `.ralfai/attachments`; un'immagine senza file diventa un PNG lì). `SessionHost` tiene gli allegati in attesa, li prende con il messaggio e li passa al motore: il testo per il modello
  porta l'elenco dei percorsi, le immagini vanno come `ImageAttachment` (allegate più quelle citate con `@`), la conversazione mostra solo ciò che l'utente ha scritto più i nomi.
- `src/RalfAI.Contexts.*`: strumenti specifici per tecnologia (`DotNet`, `Rust`, `StaticServer`, immagini).
- Contesti: file YAML (`ContextStore`, in `src/RalfAI/Profiles`) nella cartella dei contesti e in `<target>/.ralfai/contexts`;
  quelli forniti stanno in `config/contexts` (con `index.yaml`), inclusi nel tool e offerti anche online; `ContextSync`
  li porta nella cartella senza toccare i file modificati dall'utente.
  `ContextRegistry` li elenca a ogni richiesta; l'unico contesto nel codice è `ContextDesignerContext` (`contexts`), che
  crea e modifica gli altri con `ContextsPlugin`. `ToolCatalog` collega i nomi in `tools` agli strumenti.
- `src/RalfAI.Tests`: test xUnit di editor, metriche, strumenti sui file, `/undo`, limiti e del ciclo del turno (vedi sotto).
- `ops/install-tool.ps1`: impacchetta il tool nel feed locale (mai nel repo) e lo installa o aggiorna, globale o locale; si ferma se la stessa versione avrebbe contenuto nuovo o se `ralf` è in esecuzione, e verifica `ralf --version` (`-DryRun` per vedere il piano).

`AgentEngine` espone eventi `Progress`, `ToolCallStarted`, `ToolCallCompleted` e `Notice`: i
frontend mostrano attività osservabile senza ricostruire ragionamenti privati. `TurnMetrics`
legge l'usage propagato dagli SDK e calcola una stima dalle tariffe configurate;
`CostHistoryStore` accoda ogni turno a `.ralfai/cost-history.jsonl`.

La CLI usa `PromptBuffer`, separato e testabile, per modifica multi-riga e navigazione. Studio
usa Blazor dentro un `BlazorWebView`; `WorkspaceService` confina letture/scritture alla root e
Monaco comunica con Razor via JS interop. Markdig genera la preview Markdown.

`DirectoryListing` (elenco/formattazione directory) e `FileViewer` (viewer di file scorrevole,
paginato, con numeri di riga) sono condivisi tra `FileBrowser` (picker a singolo pannello per la
cartella target; il file manager a doppio pannello `NortonCommander` è stato rimosso in favore
delle menzioni `@` nel prompt) — nessuna dipendenza da `IConfiguration`:
il comando dell'editor esterno (chiave `Editor`) e il template `FolderCommand` (`F5`, con
`$currentFolder`) vengono risolti dai chiamanti e passati come stringhe.

## Shell

`ShellPlugin` (strumento `Shell_Run`) esegue un comando in PowerShell, cmd, bash o WSL. `BuildTools` lo aggiunge solo per l'agente principale
quando `Shell:Enabled` non è `false`; `InvokeTool` lo manda come ogni altro processo da `PermissionPolicy`: `Describe` ne fa la riga
`<shell> <comando>` (gli a capo diventano `⏎`), `Evaluate(…, shell: true)` applica le regole più strette delle shell (nessun elenco
predefinito, `Allow` solo per comandi semplici, `Deny` anche sui pezzi di una concatenazione, "sempre" = comando esatto via `Grant`).
Il plugin risolve la shell (`Locate`: `bash` su Windows è quello di Git, non lo stub di WSL), confina la cartella di lavoro con `SafePath`,
passa PowerShell in `-EncodedCommand`, unisce stdout e stderr, limita l'output (inizio e fine) e uccide l'albero dei processi alla scadenza o
all'interruzione. Il portale web lo abilita con `Portal:Shell:Enabled` e risponde alle richieste di permesso con un riquadro nella chat
(`ChatRunner` ricorda i "sempre" per conversazione, `PermissionCard` li mostra). La risposta `AllowRestOfTurn` ("procedi fino alla fine") spegne le domande fino a `EndTurn`, che il motore chiama alla fine di ogni richiesta; `Deny` e rifiuti restano più forti.

## Sub-agenti

`AgentPlugin` (strumenti `Agent_Run`/`Apply`/`Results`/`Discard`, solo per l'agente principale) lancia più agenti insieme. L'esecuzione di
un agente è un delegato (`ChildRunner`), così il plugin si prova senza modello; `AgentEngine` lo realizza con `RunSubAgent`: un nuovo agente
con lo stesso modello e contesto, il prompt da sub-agente e `BuildTools(root, child: true)`, cioè gli stessi strumenti radicati nella copia di
lavoro (niente voce, immagini generate né `Agent_*`). `InvokeTool` è il middleware unico di tutte le chiamate ai tool: il sub-agente ha un suo
`TurnLimits` (tetto di chiamate) e un prefisso `[nome]` per progresso e log; le domande di permesso passano da un semaforo, una alla volta.

`SubAgentWorkspace` copia il progetto in `.ralfai/agents/<id>/work` e salva in `snapshot.json` l'hash di ogni file. `Changes()` confronta la
copia con lo snapshot; `Apply()` porta i file nel progetto solo se non sono cambiati nel frattempo (hash del progetto = hash dello snapshot),
rifiuta i `readOnly` e annuncia ogni file a `FileChangeNotifier` prima di scriverlo, così `UndoJournal` del progetto li ripristina (la
copia ha un'altra radice, quindi non finisce nel registro). `SubAgentResult` salva `result.json`/`result.md` comunque finisca l'esecuzione
(completato, fallito, scaduto, al tetto, annullato). I costi si accodano a `CostHistoryStore` con `recordSubAgentCost`.

## Client Decision

`RalfAI.Abstractions` definisce `IDecisionClient` e i record `DecisionRequest`/`DecisionQuestion`/
`DecisionResult`/`DecisionAnswer` (namespace `RalfAI.Decisions`); `RalfAI.Providers` li implementa con
`FoundryDecisionClient` (HttpClient, `POST {risorsa}/providers/microsoft/v1/systemone`, header `api-key`).
Un endpoint di progetto Foundry (`…/api/projects/<nome>`) viene ridotto all'host della risorsa. Gli errori
riportano lo stato HTTP e il messaggio del servizio (`DecisionException`), mai la chiave né la richiesta.
`DecisionClientFactory` legge `AzureAIFoundry:Endpoint`/`ApiKey`/`DecisionModelId` dalla stessa
`IConfiguration` di `ChatClientFactory` (`AddRalfDecision` per la DI, `CreateFromConfigFile` con percorso
esplicito). Non dipende da `RalfAI.Core`: la CLI e Studio non lo usano.

## Test del motore

`AgentEngine.CreateAsync(config, cartella, chiave, context, chatClient)` accetta un `IChatClient` al posto del provider
configurato. I test (`AgentEngineTests`) usano `ScriptedChatClient`, un client finto che risponde da un copione: per ogni
chiamata si decide quali aggiornamenti tornano (testo, ragionamento, chiamate a tool, uso dei token) e si può ispezionare
cosa il motore ha inviato. Così streaming, tetti per turno, `/undo`, `PROMPTS.md`, allegati, annullamento e ripresa della
sessione si verificano in pochi secondi, senza rete né costi. `EngineHarness` crea l'engine su una cartella temporanea
senza pausa tra i turni (`RequestsPerMinute: 0`).
