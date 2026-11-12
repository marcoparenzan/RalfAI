using System.Security.Claims;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.RateLimiting;
using RalfAI.PortalApp.Components;
using RalfAI.PortalApp.Services;

// Administration (no web server):
//   RalfAI.PortalApp --init-passwords [--new-key] [--home <folder>]   create/keep the shared key, write the 4 users, print their passwords
//   RalfAI.PortalApp --show-password <user> [--home <folder>]         recreate one user's password from the key
// --home defaults to the Portal__Home variable.
if(args is ["--init-passwords",..] or ["--show-password",..])
{
    string? Opt(string name)=>args.SkipWhile(a=>a!=name).Skip(1).FirstOrDefault();
    var adminHome=PortalHome.Resolve(Opt("--home")??Environment.GetEnvironmentVariable("Portal__Home"),Directory.GetCurrentDirectory());
    if(args[0]=="--show-password")
    {
        if(args.Length<2||args[1].StartsWith("--")){Console.Error.WriteLine("Uso: --show-password <utente>. Utenti: "+string.Join(", ",PortalPasswords.Users));return;}
        Console.WriteLine(PortalAdmin.ShowPassword(adminHome,args[1]));return;
    }
    var created=PortalAdmin.InitPasswords(adminHome,args.Contains("--new-key"));
    Console.WriteLine("Cartella: "+adminHome);
    foreach(var (name,password) in created)Console.WriteLine($"{name,-10} {password}");
    return;
}
// From here on everything is logged to the console AND to files (see StartupLog), so a deployment that does not start
// leaves a trace: also the exceptions that kill the process before the host exists.
StartupLog.Init();
AppDomain.CurrentDomain.UnhandledException+=(_,e)=>StartupLog.Fatal("Il portale si è fermato per un'eccezione non gestita.",e.ExceptionObject as Exception);
var builder=WebApplication.CreateBuilder(args);
StartupDiagnostics.Runtime(builder.Environment.EnvironmentName,builder.Environment.ContentRootPath);
// Everything that is not code lives in one home folder (Portal:Home; on Azure App Service the app setting Portal__Home
// pointing at the mounted path). Order, last wins: appsettings < home/config.json < home/portal.users.json < environment < command line.
var home=PortalHome.Resolve(builder.Configuration["Portal:Home"],builder.Environment.ContentRootPath);
if(!Directory.Exists(home)) throw new DirectoryNotFoundException($"La cartella Portal:Home non esiste: {home}. Verifica che il mount di Azure Files sia configurato e che Portal__Home punti a quel percorso.");
StartupLog.AddSink(Path.Combine(home,"logs"));
var configFile=Path.Combine(home,PortalHome.ConfigFile); var usersFile=Path.Combine(home,PortalHome.UsersFile);
builder.Configuration.AddJsonFile(configFile,optional:true,reloadOnChange:false).AddJsonFile(usersFile,optional:true,reloadOnChange:true).AddEnvironmentVariables().AddCommandLine(args);
builder.Configuration["Portal:Home"]=home;
builder.Configuration["Portal:DataPath"]=PortalHome.DataPath(home,builder.Configuration["Portal:DataPath"]);
builder.Configuration["Portal:KeysPath"]=PortalHome.KeysPath(home,builder.Configuration["Portal:KeysPath"]);
// Browser users never receive command execution or child agents. This overrides imported CLI configuration.
builder.Configuration["SubAgents:Enabled"]="false";
builder.Configuration["Speech:Enabled"]="false";
// A shell runs commands with the identity of the server process. It is off unless the owner turns it on (Portal:Shell:Enabled),
// every command is approved by the user in the chat (whatever Permissions:Mode the shared config.json says), and the child
// process does not inherit keys, tokens or passwords from the server's environment.
builder.Configuration["Shell:Enabled"]=string.Equals(builder.Configuration["Portal:Shell:Enabled"],"true",StringComparison.OrdinalIgnoreCase)?"true":"false";
builder.Configuration["Shell:ScrubEnvironment"]="true";
builder.Configuration["Permissions:Mode"]="ask";
StartupDiagnostics.Home(builder.Configuration,home);
builder.Logging.AddProvider(new StartupLogProvider());
builder.Services.AddRazorComponents().AddInteractiveServerComponents(o=>o.DetailedErrors=builder.Environment.IsDevelopment());
// Cookie and antiforgery keys live in the home folder: they survive restarts, slot swaps and more than one instance
// (without this every restart invalidates the login cookie and the login form of anyone with the page open).
builder.Services.AddDataProtection().SetApplicationName("RalfAI.PortalApp").PersistKeysToFileSystem(new DirectoryInfo(builder.Configuration["Portal:KeysPath"]!));
builder.Services.AddCascadingAuthenticationState();
builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme).AddCookie(o=> {o.LoginPath="/login"; o.Cookie.Name="RalfAI.Portal"; o.Cookie.HttpOnly=true; o.Cookie.SameSite=SameSiteMode.Strict; o.ExpireTimeSpan=TimeSpan.FromHours(8);});
builder.Services.AddAuthorization();
builder.Services.AddRateLimiter(o=>o.AddPolicy("login",context=>RateLimitPartition.GetFixedWindowLimiter(context.Connection.RemoteIpAddress?.ToString()??"unknown",_=>new FixedWindowRateLimiterOptions{PermitLimit=5,Window=TimeSpan.FromMinutes(1),QueueLimit=0})).RejectionStatusCode=429);
builder.Services.AddSingleton<PortalAuth>(); builder.Services.AddSingleton<PortalStore>(); builder.Services.AddSingleton<RichMarkdown>(); builder.Services.AddSingleton<ChatRunner>();
var app=builder.Build();
app.Lifetime.ApplicationStarted.Register(()=>StartupLog.Info("Portale avviato: in ascolto su "+string.Join(", ",app.Urls.DefaultIfEmpty("(indirizzi non ancora noti)"))));
app.Lifetime.ApplicationStopping.Register(()=>StartupLog.Info("Arresto del portale richiesto."));
if(!app.Environment.IsDevelopment()){app.UseExceptionHandler("/Error");app.UseHsts();}
app.UseHttpsRedirection(); app.UseAuthentication(); app.UseAuthorization(); app.UseRateLimiter(); app.UseAntiforgery();
// Anonymous liveness/diagnosis probe (App Service "Health check"): booleans only, no paths, no values.
app.MapGet("/healthz",(IConfiguration config)=>Results.Json(new{status="ok",config=File.Exists(configFile),users=File.Exists(usersFile),data=Directory.Exists(config["Portal:DataPath"])}));
// The user name comes from the browser: strip control characters and cap it before it reaches a log line.
static string Clean(string s)=>new string(s.Where(c=>!char.IsControl(c)).Take(64).ToArray());
app.MapPost("/auth/login",async(HttpContext ctx, IAntiforgery anti,PortalAuth auth,ILogger<Program> log)=>{
    var ip=ctx.Connection.RemoteIpAddress?.ToString()??"?";
    try { await anti.ValidateRequestAsync(ctx); } catch(AntiforgeryValidationException ex){log.LogWarning("Login rifiutato: token antiforgery non valido da {Ip} ({Reason}). Se succede dopo un riavvio, le chiavi di protezione dati non sono persistenti.",ip,ex.Message);return Results.BadRequest();}
    var form=await ctx.Request.ReadFormAsync(); var user=Clean(form["username"].ToString()); var name=auth.Validate(form["username"].ToString(),form["password"].ToString());
    if(name is null){log.LogWarning("Login fallito per '{User}' da {Ip}",user,ip);return Results.Redirect("/login?failed=1");}
    await ctx.SignInAsync(new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name,name)],CookieAuthenticationDefaults.AuthenticationScheme)));
    log.LogInformation("Login riuscito per '{User}' da {Ip}",name,ip);
    return Results.Redirect("/");
}).RequireRateLimiting("login");
app.MapPost("/auth/logout",async(HttpContext ctx,IAntiforgery anti)=>{await anti.ValidateRequestAsync(ctx);await ctx.SignOutAsync();return Results.Redirect("/login");}).RequireAuthorization();
// Raster images may be shown inline (chat messages); SVG is deliberately excluded: opened directly it could run script.
var inlineImages=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase){[".png"]="image/png",[".jpg"]="image/jpeg",[".jpeg"]="image/jpeg",[".gif"]="image/gif",[".webp"]="image/webp"};
app.MapGet("/download/{id:guid}",(Guid id,string path,bool? inline,HttpContext ctx,PortalStore store)=>{
    try {
        var file=store.Resolve(ctx.User.Identity!.Name!,id,path); if(!File.Exists(file)) return Results.NotFound();
        ctx.Response.Headers.XContentTypeOptions="nosniff";
        if(inline==true && inlineImages.TryGetValue(Path.GetExtension(file),out var type)) return Results.File(file,type,enableRangeProcessing:true);
        return Results.File(file,"application/octet-stream",Path.GetFileName(file),enableRangeProcessing:true); }
    catch(Exception ex) when(ex is UnauthorizedAccessException or FileNotFoundException or ArgumentException) {return Results.NotFound();}
}).RequireAuthorization();
app.MapStaticAssets(); app.MapRazorComponents<App>().AddInteractiveServerRenderMode(); app.Run();
public partial class Program { }
