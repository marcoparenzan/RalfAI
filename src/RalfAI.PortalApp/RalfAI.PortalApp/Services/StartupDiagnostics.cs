using System.Runtime.InteropServices;
namespace RalfAI.PortalApp.Services;

/// <summary>
/// What a failed deployment needs to be diagnosed from the log alone: runtime, ports, the home folder and what is in it.
/// Values are described (present / absent, length), never printed: no keys, no hashes, no passwords.
/// </summary>
public static class StartupDiagnostics
{
    /// <summary>The process and its environment. Written first, before anything that can fail.</summary>
    public static void Runtime(string environmentName, string contentRoot)
    {
        var version = typeof(StartupDiagnostics).Assembly.GetName().Version;
        StartupLog.Info($"RalfAI.PortalApp {version} | {RuntimeInformation.FrameworkDescription} | {RuntimeInformation.OSDescription} {RuntimeInformation.OSArchitecture} | pid {System.Environment.ProcessId}");
        StartupLog.Info($"Environment={environmentName} | ContentRoot={contentRoot} | cwd={Directory.GetCurrentDirectory()}");
        StartupLog.Info($"Urls: ASPNETCORE_URLS={Var("ASPNETCORE_URLS")} PORT={Var("PORT")} WEBSITES_PORT={Var("WEBSITES_PORT")} | App Service site={Var("WEBSITE_SITE_NAME")}");
        StartupLog.Info($"Portal__Home={Var("Portal__Home")} | Portal__LogPath={Var("Portal__LogPath")} | DOTNET_USE_POLLING_FILE_WATCHER={Var("DOTNET_USE_POLLING_FILE_WATCHER")}");
        StartupLog.Info("Log files: " + (StartupLog.Sinks.Count == 0 ? "(none writable)" : string.Join(", ", StartupLog.Sinks)));
    }

    /// <summary>The home folder and its contents, after the configuration has been loaded.</summary>
    public static void Home(IConfiguration config, string home)
    {
        StartupLog.Info($"Portal home: {home}");
        Describe(Path.Combine(home, PortalHome.ConfigFile), "config.json", "le richieste a Ralf falliranno finché non c'è la configurazione del provider");
        Describe(Path.Combine(home, PortalHome.UsersFile), "portal.users.json", "nessuno potrà accedere: esegui --init-passwords");

        CheckWritable("Data", config["Portal:DataPath"] ?? Path.Combine(home, PortalHome.DefaultDataFolder),
            "le conversazioni non potranno essere salvate: se la home è in sola lettura (mount Blob) imposta Portal:DataPath su una cartella scrivibile, es. %HOME%\\data");
        CheckWritable("Keys", config["Portal:KeysPath"] ?? Path.Combine(home, PortalHome.DefaultKeysFolder),
            "il login fallirà (le chiavi di cookie/antiforgery non si possono salvare): imposta Portal:KeysPath su una cartella scrivibile, es. %HOME%\\keys");

        if (string.Equals(config["Shell:Enabled"], "true", StringComparison.OrdinalIgnoreCase))
            StartupLog.Warn($"Shell: ABILITATA (disponibili: {RalfAI.Plugins.ShellPlugin.AvailableList()}). I comandi girano con l'identità del processo del portale; ognuno chiede conferma nella chat e l'ambiente passato non contiene chiavi, token o password.");
        else StartupLog.Info("Shell: disabilitata (si abilita con Portal:Shell:Enabled=true).");

        var key = config["Portal:PasswordKey"];
        StartupLog.Info("Portal:PasswordKey: " + (string.IsNullOrWhiteSpace(key) ? "assente (solo per --show-password; il login usa gli hash)" : $"presente ({key.Length} caratteri)"));
        var users = (config.GetSection("Portal:Users").Get<PortalUser[]>() ?? []).Select(u => u.Username).ToList();
        if (users.Count == 0) StartupLog.Warn("Utenti: nessuno configurato.");
        else StartupLog.Info($"Utenti ({users.Count}): {string.Join(", ", users)}");
        StartupLog.Info($"Provider: AIProvider={config["AIProvider"] ?? "(non impostato)"} | ApiKey: " +
            string.Join(", ", new[] { "AzureAIFoundry", "OpenAI", "Anthropic" }.Select(s => $"{s}={(string.IsNullOrWhiteSpace(config[s + ":ApiKey"]) ? "assente" : "presente")}")));
    }

    private static void CheckWritable(string label, string folder, string consequence)
    {
        try
        {
            Directory.CreateDirectory(folder);
            var probe = Path.Combine(folder, ".write-test-" + Guid.NewGuid().ToString("N"));
            File.WriteAllText(probe, "x"); File.Delete(probe);
            StartupLog.Info($"{label}: {folder} (scrivibile)");
        }
        catch (Exception ex) { StartupLog.Warn($"{label}: {folder} NON scrivibile ({ex.GetType().Name}: {ex.Message}): {consequence}."); }
    }

    private static void Describe(string file, string label, string consequence)
    {
        if (File.Exists(file)) StartupLog.Info($"{label}: trovato ({new FileInfo(file).Length} byte)");
        else StartupLog.Warn($"{label}: NON trovato in {Path.GetDirectoryName(file)}: {consequence}.");
    }

    private static string Var(string name) => System.Environment.GetEnvironmentVariable(name) is { Length: > 0 } v ? v : "(non impostata)";
}
