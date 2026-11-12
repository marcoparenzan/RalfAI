using Microsoft.AspNetCore.Identity;
namespace RalfAI.PortalApp.Services;
public sealed class PortalUser { public string Username {get;set;}=""; public string? Password {get;set;} public string? PasswordHash {get;set;} }
public sealed class PortalAuth(IConfiguration config)
{
    public string? Validate(string username,string password)
    {
        var users=config.GetSection("Portal:Users").Get<PortalUser[]>()??[];
        var user=users.FirstOrDefault(u=>string.Equals(u.Username,username,StringComparison.Ordinal));
        if(user is null || password.Length>1024) return null;
        if(!string.IsNullOrEmpty(user.PasswordHash)) { try { return new PasswordHasher<PortalUser>().VerifyHashedPassword(user,user.PasswordHash,password)!=PasswordVerificationResult.Failed?user.Username:null; } catch(FormatException){return null;} }
        if(user.Password is null) return null;
        var a=System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(user.Password)); var b=System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(password));
        return System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(a,b)?user.Username:null;
    }
}
