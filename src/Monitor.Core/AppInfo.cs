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

    public static string RepositoryUrl { get; } =
        Asm.GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == "RepositoryUrl")?.Value ?? "";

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
