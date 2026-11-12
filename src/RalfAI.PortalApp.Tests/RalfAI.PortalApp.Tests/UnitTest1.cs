using Bunit;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using RalfAI.PortalApp.Services;
using RalfAI.PortalApp.Components;
namespace RalfAI.PortalApp.Tests;
public sealed class PortalTests : IDisposable
{
    private readonly string temp=Path.Combine(Path.GetTempPath(),"ralf-portal-test-"+Guid.NewGuid());
    private PortalStore Store()=>new(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>{{"Portal:DataPath",temp}}).Build());
    [Fact] public void UsersAreIsolatedAndConversationPersists(){var s=Store();var c=s.Create("alice");c.Messages.Add(new("user","Ciao",DateTimeOffset.UtcNow));s.Save("alice",c);Assert.Single(s.List("alice"));Assert.Empty(s.List("bob"));Assert.Null(s.Get("bob",c.Id));Assert.Throws<FileNotFoundException>(()=>s.Workspace("bob",c.Id));Assert.Equal("Ciao",s.Get("alice",c.Id)!.Messages[0].Text);s.Delete("alice",c.Id);Assert.Empty(s.List("alice"));}
    [Fact] public void RenameTrimsCapsAndIsPerUser(){var s=Store();var c=s.Create("alice");var r=s.Rename("alice",c.Id,"  Bilancio 2026  ");Assert.Equal("Bilancio 2026",r!.Title);Assert.Equal("Bilancio 2026",s.Get("alice",c.Id)!.Title);Assert.Equal(PortalStore.MaxTitleLength,s.Rename("alice",c.Id,new string('x',500))!.Title.Length);Assert.Throws<ArgumentException>(()=>s.Rename("alice",c.Id,"   "));Assert.Null(s.Rename("bob",c.Id,"hack"));Assert.NotEqual("hack",s.Get("alice",c.Id)!.Title);}
    [Theory][InlineData("../secret")][InlineData(".ralfai/history.jsonl")][InlineData("/etc/passwd")][InlineData("folder/../../secret")]
    public void TraversalBlocked(string path){var s=Store();var c=s.Create("alice");Assert.Throws<UnauthorizedAccessException>(()=>s.Resolve("alice",c.Id,path));}
    [Fact] public async Task UploadHasGeneratedNameAndIsDownloadable(){var s=Store();var c=s.Create("alice");await using var source=new MemoryStream("hello"u8.ToArray());var path=await s.Upload("alice",c.Id,"../../evil.txt",source);Assert.StartsWith("attachments/",path);Assert.Equal("hello",File.ReadAllText(s.Resolve("alice",c.Id,path)));Assert.Single(s.Files("alice",c.Id));}
    [Fact] public async Task OversizedUploadRemoved(){var s=Store();var c=s.Create("alice");await using var source=new MemoryStream(new byte[10*1024*1024+1]);await Assert.ThrowsAsync<IOException>(()=>s.Upload("alice",c.Id,"x.txt",source));Assert.Empty(s.Files("alice",c.Id));}
    [Fact] public void PasswordHashValidated(){var u=new PortalUser{Username="alice"};var hash=new PasswordHasher<PortalUser>().HashPassword(u,"secret password");var config=new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>{{"Portal:Users:0:Username","alice"},{"Portal:Users:0:PasswordHash",hash}}).Build();var auth=new PortalAuth(config);Assert.Equal("alice",auth.Validate("alice","secret password"));Assert.Null(auth.Validate("alice","wrong"));Assert.Null(auth.Validate("bob","secret password"));}
    [Fact] public void MarkdownIsRichAndSafe(){var html=new RichMarkdown().Render("# Title\n\n**bold**\n\n<script>alert(1)</script>\n\n[x](javascript:alert(1))");Assert.Contains("<h1",html);Assert.Contains("<strong>bold</strong>",html);Assert.DoesNotContain("<script",html);Assert.DoesNotContain("href=\"javascript",html);}
    [Theory][InlineData("![x](picard.png)","picard.png")][InlineData("![x](./images/a%20b.png)","images%2Fa%20b.png")]
    public void RelativeImagesPointToWorkspace(string md,string expected){var id=Guid.NewGuid();var html=new RichMarkdown().Render(md,id);Assert.Contains($"src=\"/download/{id}?path={expected}&amp;inline=true\"",html);}
    [Theory][InlineData("![x](https://example.com/a.png)")][InlineData("![x](/etc/a.png)")][InlineData("![x](data:image/png;base64,AAAA)")]
    public void AbsoluteImagesAreLeftAlone(string md){var html=new RichMarkdown().Render(md,Guid.NewGuid());Assert.DoesNotContain("/download/",html);}
    [Fact] public void HomeResolvesRelativeAgainstBaseAndKeepsAbsolute(){var b=Path.Combine(temp,"app");Assert.Equal(Path.GetFullPath(Path.Combine(temp,"portal")),PortalHome.Resolve("../portal",b));var abs=Path.GetFullPath(Path.Combine(temp,"mnt"));Assert.Equal(abs,PortalHome.Resolve(abs,b));Assert.Equal(abs,PortalHome.Resolve("\""+abs+"\"",b));}
    [Theory][InlineData(null)][InlineData("")][InlineData("   ")] public void HomeIsRequired(string? value)=>Assert.Throws<InvalidOperationException>(()=>PortalHome.Resolve(value,temp));
    [Fact] public void DataAndKeysPathsDefaultInsideHomeAndCanLiveElsewhere()
    {
        var home=Path.Combine(temp,"h");Assert.Equal(Path.Combine(home,"data"),PortalHome.DataPath(home,null));Assert.Equal(Path.Combine(home,"chats"),PortalHome.DataPath(home,"chats"));
        Assert.Equal(Path.Combine(home,"keys"),PortalHome.KeysPath(home,""));
        var elsewhere=Path.GetFullPath(Path.Combine(temp,"writable"));Assert.Equal(elsewhere,PortalHome.DataPath(home,elsewhere));Assert.Equal(elsewhere,PortalHome.KeysPath(home,elsewhere));
        Environment.SetEnvironmentVariable("PORTAL_TEST_HOME",temp);try{Assert.Equal(Path.GetFullPath(Path.Combine(temp,"keys2")),PortalHome.KeysPath(home,"%PORTAL_TEST_HOME%"+Path.DirectorySeparatorChar+"keys2"));}finally{Environment.SetEnvironmentVariable("PORTAL_TEST_HOME",null);}
    }
    private const string TestKey="0123456789abcdef0123456789abcdef-TEST";
    [Fact] public void DerivedPasswordsAreStableDistinctAndWellFormed(){var all=PortalPasswords.Users.Select(u=>PortalPasswords.Derive(TestKey,u)).ToList();Assert.Equal(all,PortalPasswords.Users.Select(u=>PortalPasswords.Derive(TestKey,u)).ToList());Assert.Equal(4,all.Distinct().Count());Assert.All(all,p=>Assert.Matches("^([A-HJ-NP-Z2-9]{5}-){3}[A-HJ-NP-Z2-9]{5}$",p));Assert.NotEqual(all[0],PortalPasswords.Derive(TestKey+"x",PortalPasswords.Users[0]));}
    [Fact] public void OnlyTheFourUsersAndALongKeyAreAccepted(){Assert.Equal(["marco","paola","matteo","francesca"],PortalPasswords.Users);Assert.Throws<ArgumentException>(()=>PortalPasswords.Derive(TestKey,"mallory"));Assert.Throws<ArgumentException>(()=>PortalPasswords.Derive(TestKey,"Marco"));Assert.Throws<ArgumentException>(()=>PortalPasswords.Derive("short","marco"));Assert.True(PortalPasswords.GenerateKey().Length>=PortalPasswords.MinKeyLength);}
    [Fact] public void InitPasswordsKeepsConfigWritesUsersAndLoginWorks()
    {
        var home=Path.Combine(temp,"home");Directory.CreateDirectory(home);File.WriteAllText(Path.Combine(home,"config.json"),"{\"AIProvider\":\"foundry\",\"AzureAIFoundry\":{\"ApiKey\":\"k+/=\",\"Endpoint\":\"https://x.example/api\"}}");
        var first=PortalAdmin.InitPasswords(home);Assert.Equal(PortalPasswords.Users,first.Keys.ToList());
        var config=System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Path.Combine(home,"config.json")))!;
        Assert.Equal("foundry",(string?)config["AIProvider"]);Assert.Equal("k+/=",(string?)config["AzureAIFoundry"]!["ApiKey"]);Assert.Equal("https://x.example/api",(string?)config["AzureAIFoundry"]!["Endpoint"]);Assert.False(string.IsNullOrEmpty((string?)config["Portal"]!["PasswordKey"]));
        var auth=new PortalAuth(new ConfigurationBuilder().AddJsonFile(Path.Combine(home,"portal.users.json")).Build());
        foreach(var (name,password) in first){Assert.Equal(name,auth.Validate(name,password));Assert.Equal(password,PortalAdmin.ShowPassword(home,name));}
        Assert.Null(auth.Validate("marco",first["paola"]));
        Assert.Equal(first,PortalAdmin.InitPasswords(home));                                   // key kept: same passwords
        Assert.NotEqual(first["marco"],PortalAdmin.InitPasswords(home,newKey:true)["marco"]);   // new key: new passwords
    }
    [Fact] public void StartupLogWritesToSinksAndNeverBreaksOnABadOne()
    {
        var folder=Path.Combine(temp,"logs");Assert.True(StartupLog.AddSink(folder));Assert.False(StartupLog.AddSink(null));Assert.False(StartupLog.AddSink("   "));
        StartupLog.Info("riga di prova");StartupLog.Fatal("boom",new InvalidOperationException("dettaglio"));
        var text=File.ReadAllText(Path.Combine(folder,StartupLog.FileName));Assert.Contains("[INF] riga di prova",text);Assert.Contains("[FTL] boom",text);Assert.Contains("InvalidOperationException: dettaglio",text);
        Assert.False(StartupLog.AddSink(Path.Combine(folder,StartupLog.FileName,"sotto")));   // a path under a file: ignored, no exception
    }
    [Fact] public void DiagnosticsDescribeTheHomeWithoutLeakingSecrets()
    {
        var home=Path.Combine(temp,"diag");Directory.CreateDirectory(home);var logs=Path.Combine(temp,"diag-logs");StartupLog.AddSink(logs);
        File.WriteAllText(Path.Combine(home,"config.json"),"{}");
        var config=new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>{{"Portal:PasswordKey","SECRET-KEY-0123456789-0123456789-0123"},{"AzureAIFoundry:ApiKey","SECRET-API-KEY"},{"Portal:Users:0:Username","alice"},{"Portal:Users:0:PasswordHash","SECRET-HASH"},{"Portal:DataPath",Path.Combine(home,"data")}}).Build();
        StartupDiagnostics.Runtime("Production",temp);StartupDiagnostics.Home(config,home);
        var text=File.ReadAllText(Path.Combine(logs,StartupLog.FileName));
        Assert.DoesNotContain("SECRET",text);
        Assert.Contains("config.json: trovato",text);Assert.Contains("portal.users.json: NON trovato",text);Assert.Contains("(scrivibile)",text);Assert.Contains("presente (",text);Assert.Contains("Utenti (1): alice",text);Assert.Contains("AzureAIFoundry=presente",text);Assert.Contains("OpenAI=assente",text);
    }
    [Fact] public void MarkdownComponentUpdatesPreview(){using var ctx=new TestContext();ctx.Services.AddSingleton<RichMarkdown>();var cut=ctx.RenderComponent<MarkdownView>(p=>p.Add(c=>c.Text,"**first**"));Assert.Contains("<strong>first</strong>",cut.Markup);cut.SetParametersAndRender(p=>p.Add(c=>c.Text,"# Second"));Assert.Contains("Second",cut.Find("h1").TextContent);}
    public void Dispose(){if(Directory.Exists(temp))Directory.Delete(temp,true);}
}
