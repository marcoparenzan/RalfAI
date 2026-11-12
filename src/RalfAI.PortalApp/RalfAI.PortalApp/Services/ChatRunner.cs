using System.Collections.Concurrent;
using RalfAI.Contexts;
namespace RalfAI.PortalApp.Services;
public sealed class ChatRunner(IConfiguration config,PortalStore store)
{
    private readonly ConcurrentDictionary<string,SemaphoreSlim> locks=new();
    // "Always allow" answers, per conversation, kept until the app restarts: the engine of a turn is new for every message.
    private readonly ConcurrentDictionary<string,List<PermissionRequest>> grants=new();

    /// <summary>Creates the engine of a turn (workspace folder, context). Tests replace it with an engine over a fake model.</summary>
    public Func<string,IAgentContext,CancellationToken,Task<AgentEngine>> CreateEngine{get;set;}=(folder,context,ct)=>AgentEngine.CreateAsync(config,folder,"portal",context,ct);

    private bool ShellEnabled=>string.Equals(config["Shell:Enabled"],"true",StringComparison.OrdinalIgnoreCase);

    /// <param name="permission">Asks the user to approve a command (shown in the chat). Null: nobody can be asked, so commands that need approval are refused.</param>
    public async Task<Conversation> Send(string user,Guid id,string text,Action<string> progress,Action<string> stream,Func<PermissionRequest,CancellationToken,Task<PermissionAnswer>>? permission,CancellationToken ct)
    {
        var key=user+id;
        var gate=locks.GetOrAdd(key,_=>new SemaphoreSlim(1,1)); await gate.WaitAsync(ct);
        try
        {
            var c=store.Get(user,id)??throw new FileNotFoundException("Conversazione non trovata.");
            c.Messages.Add(new("user",text,DateTimeOffset.UtcNow)); if(c.Messages.Count==1)c.Title=text[..Math.Min(text.Length,60)]; store.Save(user,c);
            try {
                progress("Preparazione del motore Ralf…");
                var engine=await CreateEngine(store.Workspace(user,id),new PortalContext(ShellEnabled),ct);
                engine.Progress+=p=>progress(p.Message); engine.ToolCallStarted+=t=>progress("Strumento: "+t.Name);
                engine.Streamed+=chunk=> {if(chunk.Kind==StreamKind.Answer)stream(chunk.Text);};
                if(permission is not null)
                {
                    lock(grants.GetOrAdd(key,_=>[])) foreach(var granted in grants[key]) engine.Permissions.Grant(granted);
                    engine.Permission=async(request,token)=>
                    {
                        progress("In attesa della tua conferma: "+request.Command);
                        var answer=await permission(request,token);
                        if(answer==PermissionAnswer.AllowAlways) lock(grants[key]) grants[key].Add(request);
                        return answer;
                    };
                }
                var result=await engine.SendAsync(text,[],ct);
                var usage=result.Usage;
                var metrics=$"{result.Duration?.TotalSeconds:F1}s · input {usage?.InputTokens?.ToString()??"n/d"} · output {usage?.OutputTokens?.ToString()??"n/d"} token · costo stimato USD {usage?.EstimatedCostUsd?.ToString("F6",System.Globalization.CultureInfo.InvariantCulture)??"n/d (configurare Pricing)"}";
                c.Messages.Add(new("assistant",result.Error is not null?"Errore: "+result.Error:result.FinalText??"Nessuna risposta.",DateTimeOffset.UtcNow,metrics));
            } catch(OperationCanceledException) {c.Messages.Add(new("assistant","Richiesta interrotta.",DateTimeOffset.UtcNow));}
              catch(Exception ex) {progress("Errore del provider o della configurazione."); c.Messages.Add(new("assistant","Impossibile completare la richiesta. Verifica configurazione e log del server.",DateTimeOffset.UtcNow)); System.Diagnostics.Trace.TraceError(ex.ToString());}
            store.Save(user,c); return c;
        }
        finally {gate.Release();}
    }
}
