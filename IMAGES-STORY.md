# La storia di un'immagine in RalfAI

Questo documento segue un'immagine dentro RalfAI: come entra, cosa le succede, come arriva al modello, come ne nascono
altre. Il codice citato è quello vero, in estratti accorciati. Per l'uso pratico vedi [IMAGES.md](IMAGES.md); la stessa
storia in 13 slide, con note per chi presenta, è [IMAGES-STORY.pptx](IMAGES-STORY.pptx).

Il filo conduttore è un caso reale: `refs/marco1.png`, un disegno in bianco e nero su sfondo trasparente, da cui si
vuole ottenere lo stesso personaggio in pose diverse.

---

## Capitolo 1 — Il problema: un nome non è un'immagine

All'inizio Ralf vedeva le immagini solo come nomi in un elenco. Alla domanda "puoi vedere le immagini?" rispondeva,
onestamente:

> Vedere i nomi dei file non equivale però a vedere le immagini: posso accedere all'elenco e leggere i file di testo,
> ma gli strumenti attualmente disponibili non mi mostrano visivamente le immagini locali.

Gli strumenti `Image.*` esistenti (ridimensionare, ritagliare, ruotare…) leggevano i pixel, ma restituivano al modello
solo testo (`1024x768 px, format: PNG`). L'unica strada perché il modello vedesse un'immagine era che **l'utente** la
allegasse al messaggio. Da qui le tre strade che oggi esistono:

1. l'utente allega (capitolo 2);
2. il modello chiede di guardare (capitolo 4);
3. il modello crea a partire da ciò che ha visto (capitolo 5).

Tutte passano da una stessa porta: `ImageAttachments.TryLoad` (capitolo 3).

---

## Capitolo 2 — L'utente allega

### Dalla clipboard

Con `Ctrl+V` l'editor chiede a `ClipboardReader` se negli appunti c'è un'immagine. Su Windows lo fa con un piccolo
script PowerShell. Uno screenshot diventa un PNG in `.ralfai/attachments/`, mentre dei file copiati da Esplora risorse
restano dove sono:

```csharp
// src/RalfAI/ClipboardReader.cs
var folder = Path.Combine(targetFolder, ".ralfai", "attachments");
var file = Path.Combine(folder, $"clip-{DateTime.Now:yyyyMMdd-HHmmss}.png");
...
if ([System.Windows.Forms.Clipboard]::ContainsImage()) {
    $image = [System.Windows.Forms.Clipboard]::GetImage()
    $image.Save('{{quoted}}', [System.Drawing.Imaging.ImageFormat]::Png)
} elseif ([System.Windows.Forms.Clipboard]::ContainsFileDropList()) {
    [System.Windows.Forms.Clipboard]::GetFileDropList() | ForEach-Object { $_ }
```

In entrambi i casi nel prompt compare una menzione `@percorso`. Allegare, per RalfAI, è sempre "menzionare un file".

### Dalle menzioni `@`

Al momento dell'invio, `ImageAttachments.Resolve` cerca nel testo le menzioni (`@file` o `@"file con spazi"`) che
puntano a immagini esistenti:

```csharp
// src/RalfAI.Core/ImageAttachments.cs
[GeneratedRegex("@(?:\"(?<quoted>[^\"]+)\"|(?<plain>[^\\s\"]+))")]
private static partial Regex MentionRegex();

foreach (Match match in MentionRegex().Matches(text))
{
    var raw = match.Groups["quoted"].Success ? match.Groups["quoted"].Value
                                             : match.Groups["plain"].Value.TrimEnd('.', ',', ';', ':', '!', '?', ')');
    if (!IsImagePath(raw)) continue;                       // .png .jpg .jpeg .gif .webp
    ...
    if (images.Count >= MaxImages) { warnings.Add(...); continue; }   // al massimo 8
    var (image, error) = TryLoad(full);
```

La menzione resta nel testo, così il modello sa anche *come si chiama* l'immagine che sta guardando. La console mostra
una riga per allegato (`📎 marco1.png · 672×671 · 337 KB`).

### Dentro il messaggio

Il motore costruisce il messaggio utente con il testo e le immagini come `DataContent`, i contenuti binari di
Microsoft.Extensions.AI. Nel log di sessione finisce solo una nota testuale, non i pixel:

```csharp
// src/RalfAI.Core/AgentEngine.cs
var attachedNote = images.Count == 0 ? "" : "\n\n" + string.Join("\n", images.Select(i => $"[image attached: {i.FileName}]"));
_logger.LogUser(userText + attachedNote);
var userMessage = images.Count == 0
    ? new ChatMessage(ChatRole.User, userText)
    : new ChatMessage(ChatRole.User, [new TextContent(userText), .. images.Select(i => (AIContent)new DataContent(i.Content.ToMemory(), i.MediaType))]);
```

---

## Capitolo 3 — La porta comune: `TryLoad`

Ogni immagine diretta a un modello passa da qui: allegati, `Image.View` e riferimenti per la generazione. Qui si
decidono tre cose.

**I limiti.** Un file oltre 20 MB viene rifiutato con un messaggio che spiega il motivo.

**La dimensione.** Oltre `maxSide` pixel l'immagine viene ridotta. Un'immagine grande costa molti token e non aggiunge
niente. Il limite dipende da chi chiama: 2048 per gli allegati e i riferimenti, 1536 o 512 per `Image.View`.

**La trasparenza.** I modelli vedono le parti trasparenti come nere. Lo abbiamo scoperto con `marco1.png` (capitolo 6).
Le parti trasparenti vengono appoggiate su bianco, come le mostra qualunque visualizzatore:

```csharp
var tooBig = Math.Max(width, height) > maxSide;
// Models see transparent pixels as black: a drawing on a transparent background became "on a black background"
// when described, and the image generator kept the black. Put it on white, as image viewers show it.
using var source = mediaType == "image/jpeg" ? null : Raster.Decode(bytes);   // JPEG has no transparency
var transparent = source is not null && Raster.HasTransparency(source);
if (tooBig || transparent)
{
    ...
    if (tooBig) image = scaled = Raster.Resize(image, w, h);        // fit within maxSide x maxSide
    if (transparent) image = flattened = Raster.Flatten(image);     // on white
    if (mediaType is not "image/jpeg") mediaType = "image/png";
    ...
}
```

Un dettaglio: sapere che un PNG *può* avere trasparenza (il tipo di colore dice solo "ha un canale alfa") non vuol dire
che l'abbia davvero: un PNG con canale alfa può essere tutto opaco. Per questo `HasTransparency` guarda i pixel:

```csharp
var pixels = bitmap.GetPixelSpan();                 // RGBA, un byte per canale
for (var i = 3; i < pixels.Length; i += 4)
    if (pixels[i] < 255) return true;
return false;
```

(La libreria di immagini è cambiata dopo questo capitolo: da ImageSharp a SkiaSharp, vedi `ROADMAP.md`. Il comportamento
è lo stesso; è cambiato il codice sotto `Raster`.)

Il file su disco non viene mai toccato: cambia solo la copia in memoria che parte verso il modello.

---

## Capitolo 4 — Il modello chiede di guardare: `Image.View`

### Perché non basta restituire l'immagine dallo strumento

La soluzione ovvia sarebbe che lo strumento restituisca l'immagine come risultato. Non tutte le API però accettano
immagini dentro il risultato di uno strumento. Le immagini sono invece sempre accettate in un **messaggio utente**.
Per questo `Image.View` lavora in due tempi.

### Primo tempo: lo strumento controlla e lascia un segno

`ImageViewPlugin.View` non manda pixel. Controlla i file (cartella del progetto, formato, esistenza, al massimo 8) e
risponde con una riga per immagine in un formato preciso, il **marcatore**:

```csharp
// src/RalfAI.Core/Plugins/ImageViewPlugin.cs
var (image, error) = ImageAttachments.TryLoad(full, side == "low" ? LowSide : HighSide);   // 512 o 1536
if (image is null) { problems.Add($"{path}: {error}"); continue; }
lines.Add(Marker(path.Replace('\\', '/'), image.Width, image.Height, side));

internal static string Marker(string path, int width, int height, string detail) => $"[image: {path} | {width}x{height} | {detail}]";
```

Il modello riceve per esempio:

```
Showing 1 image(s); they are attached right after this result, in this order:
[image: refs/marco1.png | 672x671 | high]
```

### Secondo tempo: un client intermedio allega i pixel

Fra l'agente e il provider c'è una catena di `IChatClient`, ognuno dei quali può ritoccare i messaggi prima che
partano. `ImageViewingChatClient` cerca i marcatori nei risultati degli strumenti **del turno in corso**. Per ognuno
inserisce, subito dopo, un messaggio utente con le immagini:

```csharp
// src/RalfAI.Core/Plugins/ImageViewPlugin.cs — ImageViewingChatClient.Attach
// il turno comincia all'ultimo messaggio utente "vero" (non un risultato di strumento)
for (var i = list.Count - 1; i >= 0; i--)
    if (list[i].Role == ChatRole.User && !list[i].Contents.Any(c => c is FunctionResultContent)) { turnStart = i; break; }

for (var i = 0; i < list.Count; i++)
{
    ...
    if (i <= turnStart || message.Role != ChatRole.Tool) continue;
    foreach (Match match in ImageViewPlugin.MarkerRegex().Matches(text))
        if (Load(path, detail) is { } image) { images.Add(new TextContent($"Image: {path}")); images.Add(image); }
    ...
    result.Add(new ChatMessage(ChatRole.User, [new TextContent("[Images requested with Image.View]"), .. images]));
}
```

Tre scelte da notare:

- **Solo il turno in corso.** Nei turni successivi i pixel non vengono più inviati e resta la descrizione che il modello
  ne ha fatto. Altrimenti ogni immagine guardata verrebbe rimandata, e pagata, a ogni richiesta della conversazione.
- **Niente nella sessione.** Il messaggio con le immagini esiste solo nella richiesta che parte. La conversazione
  salvata contiene il marcatore, cioè testo.
- **Una cache** per percorso, data di modifica e dettaglio: nello stesso turno la stessa immagine non viene ricaricata
  a ogni giro.

Anche il marcatore è controllato: un percorso che esce dalla cartella del progetto (`../`) viene ignorato da `SafePath`.

### Il posto nella catena

L'ordine dei client conta:

```csharp
// src/RalfAI.Core/AgentEngine.cs
// Image.View pictures are attached below the compactor, so they are never counted or stubbed as old images.
IChatClient viewingClient = imageView ? new ImageViewingChatClient(chatClient, targetFolder) : chatClient;
var agentClient = new CompactingChatClient(viewingClient, CompactionOptions.FromConfig(config), ...);
```

Dall'esterno verso il provider: l'agente con l'invocazione degli strumenti, poi la **compattazione**, poi
**`Image.View`**, poi il provider. La compattazione vede i marcatori (poche decine di caratteri) e non le immagini, quindi
non le conta e non le sostituisce. Le immagini vengono aggiunte dopo di lei, all'ultimo momento.

---

## Capitolo 5 — Dal guardare al creare: `Image.GenerateAI` con riferimenti

### La proposta che venne da Ralf

Dopo aver visto `marco1.png`, Ralf disse cosa gli mancava per generare le pose:

> In breve: non serve un prompt più lungo; serve far arrivare i pixel di Marco al generatore.

Il servizio di generazione sapeva già farlo, ma nessuno usava quella funzione. `ImageGenerationService` aveva un
`GenerateAsync` con riferimenti, che va all'endpoint `images/edits`. Bastava esporlo nello strumento:

```csharp
// src/RalfAI.Core/ImageGeneration/ImageGenerationService.cs
if (references.Count == 0) return await GenerateAsync(prompt, size, transparentBackground, ct);   // images/generations
if (references.Count > 16) return (null, "A maximum of 16 reference images is supported.");
return await EditViaRestAsync(prompt, size, transparentBackground, references, ct);               // images/edits
```

### Preparare i riferimenti

`ImageGenerationPlugin.LoadReferences` porta le immagini del progetto nella forma che l'endpoint accetta. Ripassa da
`TryLoad` (fino a 2048 px, trasparenza su bianco) e converte in PNG ciò che non è PNG o JPEG:

```csharp
// src/RalfAI.Core/Plugins/ImageGenerationPlugin.cs
var (loaded, error) = ImageAttachments.TryLoad(full, MaxReferenceSide);
var (content, mediaType) = (loaded.Content, loaded.MediaType);
if (mediaType is not "image/png" and not "image/jpeg")          // WebP, GIF
{
    using var image = Image.Load(content.ToArray());
    image.Save(png, new PngEncoder());
    (content, mediaType) = (BinaryData.FromBytes(png.ToArray()), "image/png");
}
references.Add(new ImageReference(content, fileName, mediaType));
```

Se un riferimento non va (manca, è fuori dalla cartella, non è un'immagine) non parte nessuna richiesta: il modello
riceve l'errore prima di spendere qualcosa.

### La richiesta multipart

Con i riferimenti la richiesta è un `multipart/form-data` con un campo `image[]` per ogni immagine, più i parametri:

```csharp
form.Add(new StringContent(ModelId), "model");
form.Add(new StringContent(prompt), "prompt");
form.Add(new StringContent(size), "size");
form.Add(new StringContent("high"), "quality");
if (SupportsInputFidelity(ModelId))          // gpt-image-2.5-flare rifiuta input_fidelity invece di ignorarlo
    form.Add(new StringContent("high"), "input_fidelity");
form.Add(new StringContent(transparentBackground ? "transparent" : "opaque"), "background");
foreach (var reference in references)
    form.Add(image, "image[]", Path.GetFileName(reference.FileName));
```

La risposta contiene l'immagine in base64. Lo strumento la salva nel formato chiesto (PNG o JPEG). Prima di scrivere
avvisa il registro delle modifiche, così l'immagine compare nel riepilogo del turno e `/undo` la può togliere:

```csharp
FileChangeNotifier.BeforeChange(rootFolder, fullPath);
await image.SaveAsync(fullPath, encoder);
return $"OK — generated and written {outputPath} ({image.Width}x{image.Height} px, model: {imageGen.ModelId}{from})";
```

### Il cerchio si chiude

La descrizione dello strumento chiede al modello di guardare il risultato con `Image.View` prima di fidarsene. Così il modello
genera, guarda ciò che ha generato e giudica se identità e stile sono rimasti. È lo stesso ciclo "scrivi, compila,
correggi" del codice, applicato alle immagini.

---

## Capitolo 6 — Lo sfondo nero

La prima prova con `gpt-image-2.5-flare` funzionò: stessi capelli, occhiali, barba, dolcevita e retini, con la mano
alzata in segno di saluto. Ma su **sfondo nero**, mentre l'originale appare bianco.

Un indizio c'era già. Nella prova di `Image.View`, Ralf aveva descritto `marco1.png` come "personaggio ... su fondo nero".
Leggendo l'intestazione dei due PNG:

```
marco1.png  672x671   colortype 6 (RGBA: con trasparenza)
saluta.png  1024x1024 colortype 2 (RGB: opaco)
```

Lo sfondo di `marco1.png` non è bianco: è **trasparente**. Un visualizzatore lo mostra bianco. I modelli invece lo
vedevano nero, sia quello che descrive sia quello che genera, e il generatore aveva ricostruito fedelmente il nero
che vedeva.

La correzione sta nella porta comune del capitolo 3 (trasparenza su bianco), quindi vale per tutte e tre le strade.
Un test lo blocca:

```csharp
// src/RalfAI.Tests/RalfAI.Tests/ImageGenerationTests.cs
using (var drawing = new Image<Rgba32>(10, 10, new Rgba32(0, 0, 0, 0)))   // trasparente, come marco1.png
{
    drawing[5, 5] = new Rgba32(0, 0, 0, 255);                               // un punto d'inchiostro
    ...
}
Assert.Equal(new Rgba32(255, 255, 255, 255), image[0, 0]);                 // lo sfondo arriva bianco
Assert.Equal(new Rgba32(0, 0, 0, 255), image[5, 5]);                       // l'inchiostro resta nero
```

Rifatta la prova, Ralf ha detto "lo sfondo di refs/marco1.png è bianco" e la nuova immagine era su bianco.

---

## Capitolo 7 — Quando le immagini invecchiano

Una conversazione lunga accumula immagini, e ogni richiesta al modello rimanda tutta la conversazione. Due meccanismi
evitano di pagarle all'infinito:

- **Allegati**: la compattazione (`ContextCompactor`) lascia le immagini solo nei 2 messaggi utente più recenti che ne
  contengono (`Context:KeepImages`). Nei più vecchi l'immagine diventa una riga di testo:

  ```csharp
  case DataContent image when IsImage(image) && m < imageKeepFrom:
      replacement = new TextContent($"[image omitted to save context: {image.MediaType}, {(image.Data.Length / 1024).ToString("N0", Invariant)} KB]");
  ```

- **`Image.View`**: come visto nel capitolo 4, i pixel vivono solo nel turno che li ha chiesti.

In entrambi i casi la conversazione salvata (`session.jsonl`) contiene testo, non immagini. Riprendendo una sessione,
il modello sa quali immagini c'erano e cosa ne aveva detto, e le riguarda se serve.

---

## Capitolo 8 — Gli strumenti locali, senza AI

Accanto a tutto questo restano gli strumenti di `ImagePlugin`: `GetInfo`, `Resize`, `Crop`, `Rotate` (angolo qualsiasi),
`Flip`, `Grayscale`, `ConvertFormat`. Lavorano con SkiaSharp sui file JPG e PNG del progetto, sono immediati e non
costano niente. Anche loro avvisano il registro delle modifiche prima di scrivere, quindi `/undo` vale anche qui.

---

## Riepilogo: il viaggio di un'immagine

```
            ┌────────────── utente ──────────────┐            ┌────────── modello ──────────┐
 Ctrl+V ──► clipboard → .ralfai/attachments/x.png │            │ Image.View(["refs/a.png"])  │
 @file  ──► menzione @refs/a.png ─────────────────┤            │   → controlla, marcatore    │
                                                  ▼            ▼                             │
                                 ImageAttachments.TryLoad  ◄───┘  (riduzione, trasparenza   │
                                                  │                 su bianco, max 8)        │
              messaggio utente con DataContent ◄──┤                                          │
                                                  │  ImageViewingChatClient: messaggio utente│
                                                  │  con le immagini dopo il risultato       │
                                                  ▼                                          │
            agente → compattazione → Image.View → provider (OpenAI / Foundry / Anthropic)    │
                                                                                             │
 Image.GenerateAI(prompt, referencePaths) → LoadReferences → TryLoad → images/edits ─► PNG/JPG
                                            (WebP/GIF → PNG)          (o generations)  nel progetto
                                                                                       │
                                                               FileChangeNotifier ─► /undo
```

I test che tengono in piedi tutto questo sono in `ImageAttachmentsTests`, `ImageViewTests`, `ImageGenerationTests` e
`ContextCompactorTests`.
