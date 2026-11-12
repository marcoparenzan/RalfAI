using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Identity;
namespace RalfAI.PortalApp.Services;

/// <summary>Command-line administration of the home folder (see <see cref="PortalPasswords"/>).</summary>
public static class PortalAdmin
{
    private static readonly JsonSerializerOptions Pretty = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>
    /// Makes sure <c>Portal:PasswordKey</c> exists in config.json (kept unless <paramref name="newKey"/>; the rest of the file is
    /// preserved) and rewrites portal.users.json with exactly the portal users and the hashes of their derived passwords.
    /// Returns the passwords, to show them once.
    /// </summary>
    public static IReadOnlyDictionary<string, string> InitPasswords(string home, bool newKey = false)
    {
        Directory.CreateDirectory(home);
        var configPath = Path.Combine(home, PortalHome.ConfigFile);
        var config = File.Exists(configPath) ? JsonNode.Parse(File.ReadAllText(configPath))!.AsObject() : new JsonObject();
        config["Portal"] ??= new JsonObject();
        var portal = config["Portal"]!.AsObject();
        var key = portal["PasswordKey"]?.GetValue<string>();
        if (newKey || string.IsNullOrWhiteSpace(key))
        {
            key = PortalPasswords.GenerateKey();
            portal["PasswordKey"] = key;
            WriteAtomic(configPath, config);
        }

        var hasher = new PasswordHasher<PortalUser>();
        var users = new JsonArray();
        var passwords = new Dictionary<string, string>();
        foreach (var name in PortalPasswords.Users)
        {
            var password = PortalPasswords.Derive(key!, name);
            passwords[name] = password;
            users.Add(new JsonObject { ["Username"] = name, ["PasswordHash"] = hasher.HashPassword(new PortalUser { Username = name }, password) });
        }
        WriteAtomic(Path.Combine(home, PortalHome.UsersFile), new JsonObject { ["Portal"] = new JsonObject { ["Users"] = users } });
        return passwords;
    }

    /// <summary>Recreates the password of one user from the key in config.json.</summary>
    public static string ShowPassword(string home, string username)
    {
        var configPath = Path.Combine(home, PortalHome.ConfigFile);
        if (!File.Exists(configPath)) throw new FileNotFoundException($"config.json non trovato in {home}.");
        var key = JsonNode.Parse(File.ReadAllText(configPath))?["Portal"]?["PasswordKey"]?.GetValue<string>();
        if (string.IsNullOrWhiteSpace(key)) throw new InvalidOperationException("Portal:PasswordKey non presente in config.json: esegui --init-passwords.");
        return PortalPasswords.Derive(key, username);
    }

    private static void WriteAtomic(string path, JsonNode node)
    {
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        File.WriteAllText(temp, node.ToJsonString(Pretty));
        File.Move(temp, path, true);
    }
}
