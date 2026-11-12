using System.Security.Cryptography;
using System.Text;
namespace RalfAI.PortalApp.Services;

/// <summary>
/// The portal has a fixed set of users and no stored passwords to remember: each password is derived with
/// HMAC-SHA256 from one shared key (<c>Portal:PasswordKey</c> in <c>config.json</c>) and the user name, so it can be
/// recreated at any time from the key alone. <c>portal.users.json</c> only holds the hashes for the login check.
/// Whoever holds the key can derive every password: guard <c>config.json</c> like the provider keys in it, and
/// change the key (<c>--init-passwords --new-key</c>) to change all passwords at once.
/// </summary>
public static class PortalPasswords
{
    /// <summary>The only users of the portal.</summary>
    public static readonly IReadOnlyList<string> Users = ["marco", "paola", "matteo", "francesca"];

    public const int MinKeyLength = 32;
    // 32 symbols, no I/O/0/1 to avoid ambiguity; 32 divides 256, so taking the low 5 bits of a byte is unbiased.
    private const string Alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
    private const int Length = 20, Group = 5;

    /// <summary>A new random key (256 bits, base64url).</summary>
    public static string GenerateKey() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    /// <summary>The password of <paramref name="username"/>: 20 symbols (100 bits) in groups of 5, e.g. <c>K7QMD-4XW2R-NHT9P-ZC3FA</c>.</summary>
    public static string Derive(string key, string username)
    {
        if (string.IsNullOrWhiteSpace(key) || key.Length < MinKeyLength)
            throw new ArgumentException($"La chiave condivisa (Portal:PasswordKey) deve avere almeno {MinKeyLength} caratteri.", nameof(key));
        if (!Users.Contains(username, StringComparer.Ordinal))
            throw new ArgumentException($"Utente sconosciuto: {username}. Utenti ammessi: {string.Join(", ", Users)}.", nameof(username));
        var mac = HMACSHA256.HashData(Encoding.UTF8.GetBytes(key), Encoding.UTF8.GetBytes("ralfai-portal-password/v1/" + username));
        var sb = new StringBuilder();
        for (var i = 0; i < Length; i++)
        {
            if (i > 0 && i % Group == 0) sb.Append('-');
            sb.Append(Alphabet[mac[i] & 31]);
        }
        return sb.ToString();
    }
}
