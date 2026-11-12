using System.Reflection;

namespace RalfAI;

public static class AppVersion
{
    public static string Current => typeof(AppVersion).Assembly?.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?
        .InformationalVersion.Split('+')[0] ?? typeof(AppVersion).Assembly?.GetName().Version?.ToString(3) ?? "unknown";
}
