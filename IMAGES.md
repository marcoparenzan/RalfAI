# Immagini in RalfAI

Come RalfAI lavora con le immagini: cosa vede il modello, come le crea e le modifica, cosa è supportato e cosa no.
Per le altre funzioni vedi [USAGE.md](USAGE.md); come funziona dentro, passo per passo, è raccontato in
[IMAGES-STORY.md](IMAGES-STORY.md).

## In breve

| Cosa vuoi fare | Come | Chi decide |
|---|---|---|
| Far vedere un'immagine al modello | `@percorso.png` nel prompt, oppure `Alt+V`/`Ctrl+V` | tu |
| Far guardare al modello le immagini del progetto | lo chiedi, lui usa `Image.View` | il modello |
| Creare un'immagine da una descrizione | lo chiedi, lui usa `Image.GenerateAI` | il modello |
| Creare un'immagine partendo da immagini esistenti (stesso personaggio, stesso stile) | lo chiedi, lui usa `Image.GenerateAI` con `referencePaths` | il modello |
| Ridimensionare, ritagliare, ruotare, convertire | lo chiedi, lui usa `Image.Resize`, `Image.Crop`… | il modello |
| Annullare le immagini create o modificate in un turno | `/undo` | tu |

Gli strumenti `Image.*` ci sono in **tutti i contesti** (sono del motore, non del contesto), Context designer compreso.

## 1. Allegare immagini al messaggio (tu scegli)

- **`@file`**: scrivi `@refs/marco1.png` (o `@"cartella con spazi/foto.jpg"`) nel prompt. Il menu `@` aiuta a trovare il
  file. Il nome resta nel testo, così il modello sa come si chiama l'immagine.
- **`Alt+V`** (o `Ctrl+V`): incolla un'immagine dalla clipboard (uno screenshot, un'immagine copiata) o dei file immagine copiati da
  Esplora risorse. Uno screenshot viene salvato come PNG in `.ralfai/attachments/` e allegato. I file copiati da fuori
  della cartella target vengono copiati anche loro lì; i file che non sono immagini restano menzioni `@` da leggere
  (vedi [USAGE.md](USAGE.md#editor-menzioni--e-cronologia)). In Windows Terminal serve `Alt+V`: `Ctrl+V` lo intercetta
  il terminale, che senza testo nella clipboard non manda nulla all'app.
- Formati: **PNG, JPEG, GIF, WebP**. Al massimo **8 immagini** per messaggio e **20 MB** per file. Oltre 2048 px per lato
  vengono ridotte (costerebbero molti token senza vantaggio).
- Le immagini viaggiano **dentro il tuo messaggio**, insieme al testo.

## 2. Il modello guarda le immagini del progetto (`Image.View`)

Il modello vede i nomi dei file con `ListFiles`, ma un nome non dice com'è fatta un'immagine. Con `Image.View` la guarda
davvero: serve per descrivere uno stile grafico, leggere uno screenshot, confrontare due versioni di un disegno,
controllare un'immagine appena generata.

Come funziona:

1. Il modello chiama `Image.View` con fino a **8 percorsi** e un livello di dettaglio.
2. Lo strumento controlla i file (esistono, sono immagini, stanno nella cartella del progetto) e risponde con una riga per
   immagine.
3. RalfAI **allega le immagini subito dopo quella risposta**, come se le avessi incollate tu. Si fa così perché non tutte
   le API accettano immagini dentro la risposta di uno strumento: in questo modo funziona con ogni provider.

Dettagli:

- **`detail`**: `low` riduce a 512 px per lato (costa poco, basta per stile e composizione); `high` (predefinito) a 1536 px
  (per testo piccolo e dettagli fini).
- Le immagini restano visibili al modello **solo nel turno in cui le ha chieste**. Nei turni dopo resta la descrizione che
  ne ha fatto; se gli servono di nuovo, le richiama. Così non vengono rimandate (e pagate) a ogni richiesta.
- Gli **SVG** sono testo: il modello li legge con `ReadFile`, non li vede come immagine.
- Per un modello che non accetta immagini: `"Images": { "View": false }` in configurazione.

## 3. Creare immagini (`Image.GenerateAI`)

Serve un modello di immagini configurato:

- Azure AI Foundry: `AzureAIFoundry:ImageModelId` (es. `gpt-image-2.5-flare`), con `Endpoint` e `ApiKey` della stessa
  sezione;
- OpenAI: `OpenAI:ImageModelId` e `OpenAI:ApiKey`;
- con `AIProvider: anthropic` la generazione **non è disponibile** (lo strumento non compare).

### Da una descrizione

Il modello scrive un prompt e il nome del file da creare (`.png` o `.jpg`), con una dimensione:

- modelli `gpt-image`: `1024x1024` (predefinito), `1536x1024`, `1024x1536`;
- DALL·E 3: anche `1792x1024` e `1024x1792`.

### Da immagini di riferimento

Con **`referencePaths`** (fino a **16** immagini del progetto) il generatore riceve **i pixel**, non solo una descrizione.
È il modo per mantenere un personaggio, uno stile o una composizione. Per esempio:

> genera `poses/marco/saluta.png` 1024×1024 usando `refs/marco1.png` come riferimento, mentre saluta con la mano

Conviene dare un'immagine per l'identità (il personaggio) ed eventualmente una per la posa, e dire nel prompt cosa
prendere da ciascuna. Con i riferimenti la richiesta va all'endpoint `images/edits` del provider.

Dettagli:

- WebP e GIF vengono convertiti in PNG, perché l'endpoint accetta solo PNG e JPEG. Oltre 2048 px vengono ridotti.
- **`transparentBackground`**: `true` per un risultato con sfondo trasparente (va salvato come `.png`).
- Una generazione può richiedere da qualche secondo a qualche minuto (limite: 10 minuti). **Ogni immagine generata ha un
  costo**: meglio provarne una o due prima di chiederne una serie.
- Dopo la generazione conviene far controllare il risultato al modello con `Image.View`.
- Per `gpt-image-2.5-flare` RalfAI non invia il parametro `input_fidelity`, che quel modello rifiuta.

## 4. Modificare immagini senza AI (`Image.*`)

Operazioni locali, veloci e gratuite, fatte con SkiaSharp sui file del progetto:

| Strumento | Cosa fa |
|---|---|
| `Image.GetInfo` | larghezza, altezza, formato, dimensione del file |
| `Image.Resize` | ridimensiona, mantenendo le proporzioni o no |
| `Image.Crop` | ritaglia un rettangolo |
| `Image.Rotate` | ruota di un angolo qualsiasi, in gradi, in senso orario |
| `Image.Flip` | specchia in orizzontale o in verticale |
| `Image.Grayscale` | converte in scala di grigi |
| `Image.ConvertFormat` | converte tra JPG e PNG |

Il risultato va in un file nuovo o sovrascrive l'originale. Queste operazioni lavorano **solo su JPG e PNG** (non WebP né
GIF).

## Trasparenza

I modelli vedono le parti **trasparenti come nere**. Un disegno su sfondo trasparente veniva descritto "su fondo nero", e
il generatore lo ridisegnava su nero. Per questo RalfAI appoggia le parti trasparenti **su bianco**, come le mostrano i
visualizzatori, in tutto ciò che manda a un modello: allegati, `Image.View` e riferimenti. **I tuoi file non vengono
toccati**: cambia solo la copia inviata.

## Contesto e costi

- Le immagini allegate restano nei **2 messaggi più recenti che ne contengono** (`Context:KeepImages`, predefinito 2);
  in quelli più vecchi diventano una riga di testo (`[image omitted to save context: image/png, 340 KB]`), per non
  rimandarle a ogni richiesta. Le immagini di `Image.View` restano solo nel turno in cui sono state chieste (vedi sopra).
- Nel log di sessione e nella cronologia per riprendere la conversazione resta il testo, non le immagini.

## Sicurezza e annullamento

- Tutti i percorsi sono **relativi alla cartella del progetto**: nessuno strumento legge o scrive immagini fuori da lì
  (`../` viene rifiutato). Gli allegati `@` possono puntare anche a un percorso assoluto, perché li scegli tu.
- Le immagini **create o sovrascritte** in un turno da `Image.GenerateAI` e dagli strumenti `Image.*` sono nel riepilogo
  delle modifiche, e `/undo` le annulla.

## Cosa non è supportato (oggi)

- **SVG come immagine**: si legge solo come testo; non viene convertito in immagine.
- **Inpainting con maschera** (rifare solo una zona indicata): l'endpoint lo permette, lo strumento non lo espone.
- **Più varianti in una volta**: si genera un'immagine per chiamata.
- **GIF animate**: non vengono trattate come animazione (i provider accettano di solito solo GIF statiche).
- **Generazione con Anthropic** come provider.
- **WebP e GIF negli strumenti `Image.*`** di modifica (solo JPG e PNG); `Image.View` e i riferimenti invece li accettano.
- **Allegati in Studio e nel kernel Jupyter**: `@file` e `Ctrl+V` sono della console. Gli strumenti `Image.*` sono del
  motore e funzionano anche lì, ma è provata solo la console; l'interfaccia per gli allegati è nella roadmap ("Studio e
  kernel Jupyter alla pari della console").
