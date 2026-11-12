using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace RalfAI.PortalApp.Services;
public sealed record PortalMessage(string Role, string Text, DateTimeOffset At, string? Metrics = null);
public sealed class Conversation
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Title { get; set; } = "Nuova conversazione";
    public DateTimeOffset Updated { get; set; } = DateTimeOffset.UtcNow;
    public List<PortalMessage> Messages { get; set; } = [];
}
public sealed class PortalStore(IConfiguration config)
{
    private readonly string root = Path.GetFullPath(config["Portal:DataPath"] ?? "../../../../ops/portal/data");
    private string UserRoot(string user) => Path.Combine(root, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(user))));
    public string Workspace(string user, Guid id)
    {
        if (!File.Exists(Metadata(user,id))) throw new FileNotFoundException("Conversazione non trovata.");
        var path=Path.Combine(UserRoot(user),id.ToString("N"),"workspace"); Directory.CreateDirectory(path); return path;
    }
    private string Metadata(string user, Guid id) => Path.Combine(UserRoot(user),id.ToString("N"),"conversation.json");
    public List<Conversation> List(string user) => Directory.Exists(UserRoot(user)) ? Directory.GetFiles(UserRoot(user),"conversation.json",SearchOption.AllDirectories).Select(f => JsonSerializer.Deserialize<Conversation>(File.ReadAllText(f))!).OrderByDescending(c=>c.Updated).ToList() : [];
    public Conversation? Get(string user, Guid id) => File.Exists(Metadata(user,id)) ? JsonSerializer.Deserialize<Conversation>(File.ReadAllText(Metadata(user,id))) : null;
    public const int MaxTitleLength = 80;
    /// <summary>Renames a conversation: trims the title, caps it at <see cref="MaxTitleLength"/>. Null when the conversation does not exist.</summary>
    public Conversation? Rename(string user, Guid id, string title)
    {
        title = title.Trim();
        if (title.Length == 0) throw new ArgumentException("Il nome non può essere vuoto.", nameof(title));
        var c = Get(user, id); if (c is null) return null;
        c.Title = title.Length > MaxTitleLength ? title[..MaxTitleLength] : title;
        Save(user, c); return c;
    }
    public Conversation Create(string user) { var c=new Conversation(); Save(user,c); return c; }
    public void Save(string user, Conversation c) { c.Updated=DateTimeOffset.UtcNow; var path=Metadata(user,c.Id); Directory.CreateDirectory(Path.GetDirectoryName(path)!); var temp=path+"."+Guid.NewGuid()+".tmp"; File.WriteAllText(temp,JsonSerializer.Serialize(c)); File.Move(temp,path,true); }
    public void Delete(string user, Guid id) { var path=Path.GetDirectoryName(Metadata(user,id))!; if(Directory.Exists(path)) Directory.Delete(path,true); }
    public string Resolve(string user, Guid id, string relative) => SafeFile.Resolve(Workspace(user,id), relative);
    public List<string> Files(string user, Guid id) => SafeFile.List(Workspace(user,id));
    public async Task<string> Upload(string user, Guid id, string filename, Stream source, CancellationToken ct=default)
    {
        var ext=Path.GetExtension(Path.GetFileName(filename));
        if(ext.Length>16 || ext.Any(c=>!char.IsLetterOrDigit(c)&&c!='.')) ext=".bin";
        var name=$"attachments/{Guid.NewGuid():N}{ext}";
        var path=Resolve(user,id,name); Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        try { await using var file=new FileStream(path,FileMode.CreateNew); var buffer=new byte[81920]; long total=0; int n; while((n=await source.ReadAsync(buffer,ct))>0) { total+=n; if(total>10*1024*1024) throw new IOException("Limite allegato: 10 MB."); await file.WriteAsync(buffer.AsMemory(0,n),ct); } }
        catch { File.Delete(path); throw; }
        return name;
    }
}
public static class SafeFile
{
    public static string Resolve(string root, string relative)
    {
        if(Path.IsPathRooted(relative) || relative.Split('/','\\').Any(x=>x==".."||x.StartsWith('.'))) throw new UnauthorizedAccessException("Percorso non consentito.");
        var full=Path.GetFullPath(Path.Combine(root,relative)); var prefix=Path.TrimEndingDirectorySeparator(Path.GetFullPath(root))+Path.DirectorySeparatorChar;
        if(!full.StartsWith(prefix,OperatingSystem.IsWindows()?StringComparison.OrdinalIgnoreCase:StringComparison.Ordinal)) throw new UnauthorizedAccessException();
        var current=Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        foreach(var part in Path.GetRelativePath(current,full).Split(Path.DirectorySeparatorChar)) { current=Path.Combine(current,part); if((File.Exists(current)||Directory.Exists(current))&&(File.GetAttributes(current)&FileAttributes.ReparsePoint)!=0) throw new UnauthorizedAccessException("Link non consentito."); }
        return full;
    }
    public static List<string> List(string root)
    {
        var results=new List<string>();
        void Walk(string dir) { foreach(var path in Directory.EnumerateFileSystemEntries(dir)) { if(Path.GetFileName(path).StartsWith('.') || (File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0) continue; if(Directory.Exists(path)) Walk(path); else results.Add(Path.GetRelativePath(root,path).Replace('\\','/')); } }
        Walk(root); return results;
    }
}
