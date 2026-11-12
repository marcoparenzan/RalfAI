# Architettura

- `src/RalfAI`: frontend CLI Spectre.Console e pacchetto `dotnet tool`.
- `src/RalfAI.Core`: Agent Framework, provider, strumenti, metriche e storico costi.
- `src/RalfAI.Studio`: host WinForms + BlazorWebView (Blazor Hybrid), file tree, Monaco e preview.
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
