namespace RalfAI.PortalApp.Services;

/// <summary>
/// The portal's home folder: the one place holding everything that is not code - provider settings and keys
/// (<c>config.json</c>), the users (<c>portal.users.json</c>) and the conversations (<c>data/</c>).
/// Deployed to Azure App Service, only this folder (a mounted path) has to be configured, via the app setting
/// <c>Portal__Home</c>.
/// </summary>
public static class PortalHome
{
    public const string ConfigFile = "config.json";
    public const string UsersFile = "portal.users.json";
    public const string DefaultDataFolder = "data";

    /// <summary>The absolute home folder. A relative <paramref name="configured"/> value is resolved against <paramref name="baseFolder"/>.</summary>
    public static string Resolve(string? configured, string baseFolder)
    {
        if (string.IsNullOrWhiteSpace(configured))
            throw new InvalidOperationException(
                "Portal:Home non impostato. Indica la cartella che contiene config.json, portal.users.json e data " +
                "(app setting / variabile d'ambiente Portal__Home).");
        return Path.GetFullPath(Path.Combine(baseFolder, Environment.ExpandEnvironmentVariables(configured.Trim().Trim('"'))));
    }

    public const string DefaultKeysFolder = "keys";

    /// <summary>
    /// The conversations folder: <c>Portal:DataPath</c> when set, otherwise <c>data</c> inside the home. Relative values are
    /// relative to the home; absolute ones and environment variables (<c>%HOME%\data</c>) are allowed, so that the writable
    /// data can live elsewhere than the home (e.g. when the home is a read-only mount).
    /// </summary>
    public static string DataPath(string home, string? configured) => Folder(home, configured, DefaultDataFolder);

    /// <summary>The folder of the cookie/antiforgery keys: <c>Portal:KeysPath</c> when set (same rules as <see cref="DataPath"/>), otherwise <c>keys</c> inside the home.</summary>
    public static string KeysPath(string home, string? configured) => Folder(home, configured, DefaultKeysFolder);

    private static string Folder(string home, string? configured, string fallback)
        => Path.GetFullPath(Path.Combine(home, string.IsNullOrWhiteSpace(configured) ? fallback : Environment.ExpandEnvironmentVariables(configured.Trim().Trim('"'))));
}
