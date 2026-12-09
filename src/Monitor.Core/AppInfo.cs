using System.Reflection;

namespace PcHeatMonitor.Core;

/// <summary>
/// Product name, version and repository URL, read from assembly attributes that are generated from
/// Directory.Build.props (the single source of truth). Never hard-code these anywhere else.
/// </summary>
public static class AppInfo
{
    private static readonly Assembly Asm = typeof(AppInfo).Assembly;

    public static string Name { get; } =
        Asm.GetCustomAttribute<AssemblyProductAttribute>()?.Product ?? "PC Heat Monitor";

    /// <summary>Semantic version without the "+commit" build metadata.</summary>
    public static string Version { get; } =
        (Asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0")
        .Split('+')[0];

    public static string RepositoryUrl { get; } = Metadata("RepositoryUrl");

    /// <summary>The project website (help and FAQ). Opened only in the default browser, never fetched by the app.</summary>
    public static string WebsiteUrl { get; } = Metadata("WebsiteUrl");
    /// <summary>"Run a speed test" (task 11): a website opened in the browser, never called by the app.</summary>
    public static string SpeedTestUrl { get; } = Metadata("SpeedTestUrl");

    /// <summary>The pinned PawnIO driver installer: version, download URL and SHA-256 (Directory.Build.props).</summary>
    public static (string Version, string Url, string Sha256) PawnIO { get; } =
        (Metadata("PawnIOVersion"), Metadata("PawnIOUrl"), Metadata("PawnIOSha256"));

    private static string Metadata(string key) =>
        Asm.GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == key)?.Value ?? "";

    /// <summary>Folder name used under %LOCALAPPDATA%, %PROGRAMDATA% and %PROGRAMFILES%.</summary>
    public static string DataFolderName => "PcHeatMonitor";

    /// <summary>Windows service name (sc.exe / services.msc key). Display name is "{Name} sensor service".</summary>
    public static string ServiceName => "PcHeatMonitor";

    /// <summary>%ProgramData%\PcHeatMonitor: the service's history database and its admin-only config.</summary>
    public static string ServiceDataFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), DataFolderName);

    /// <summary>%LOCALAPPDATA%\PcHeatMonitor: the app's settings and logs (and the dev-mode service data).</summary>
    public static string UserDataFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), DataFolderName);
}
