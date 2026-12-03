using System.Diagnostics;
using System.Security.AccessControl;
using System.Security.Principal;
using PcHeatMonitor.Core;

namespace PcHeatMonitor.Service.Setup;

/// <summary>
/// Install-time commands of the service exe, called by the installer (Inno Setup) so the logic lives in C# and is
/// testable. Exit code 0 = success.
///   --write-user-sid &lt;file&gt;      (run as the ORIGINAL, non-elevated user) writes that user's SID
///   --install-service &lt;sidfile&gt;   (admin) data folder + ACL, service.json for that user, registers and starts the service
///   --uninstall-service            (admin) stops and removes the service
///   --set-retention-days &lt;n&gt;      (admin) history retention 1–365 days, restarts the service
/// </summary>
public static class InstallCommands
{
    public static string DisplayName => $"{AppInfo.Name} sensor service";

    /// <summary>Returns an exit code when <paramref name="args"/> is an install command, else null (normal service start).</summary>
    public static int? TryRun(string[] args)
    {
        try
        {
            switch (args.FirstOrDefault())
            {
                case "--write-user-sid" when args.Length >= 2:
                    using (var me = WindowsIdentity.GetCurrent())
                        File.WriteAllText(args[1], me.User!.Value);
                    return 0;
                case "--install-service" when args.Length >= 2:
                    return Install(args[1]);
                case "--uninstall-service":
                    return Uninstall();
                case "--set-retention-days" when args.Length >= 2 && int.TryParse(args[1], out var days):
                    return SetRetention(days);
                default:
                    return null;
            }
        }
        catch (Exception ex)
        {
            Log($"{args.FirstOrDefault()} failed: {ex}");
            return 1;
        }
    }

    private static int Install(string sidFile)
    {
        RequireAdmin();
        var sidText = File.ReadAllText(sidFile).Trim();
        var sid = new SecurityIdentifier(sidText);
        // Only a real user account (S-1-5-21-…), never a group such as Everyone or Users.
        if (!sid.IsAccountSid()) throw new InvalidOperationException($"Not a user account SID: {sidText}");
        if (!SidFileOwnerAcceptable(new FileInfo(sidFile).GetAccessControl().GetOwner(typeof(SecurityIdentifier)) as SecurityIdentifier, sid, out var owner))
            throw new InvalidOperationException($"SID file owner {owner} does not match {sidText}");

        PrepareDataFolder();
        var config = ServiceConfig.Load(ServiceConfig.DefaultPath);
        var allowed = config.AllowedUserSids.Contains(sid.Value) ? config.AllowedUserSids : [.. config.AllowedUserSids, sid.Value];
        (config with { AllowedUserSids = allowed }).Save(ServiceConfig.DefaultPath);

        // The SID hand-over folder was writable by users only for this moment: remove it.
        var dir = Path.GetDirectoryName(Path.GetFullPath(sidFile));
        File.Delete(sidFile);
        if (dir is not null && dir.StartsWith(AppInfo.ServiceDataFolder, StringComparison.OrdinalIgnoreCase) && Directory.Exists(dir))
            Directory.Delete(dir, recursive: true);

        var exe = Environment.ProcessPath!;
        Sc("stop", AppInfo.ServiceName);
        Sc("delete", AppInfo.ServiceName);
        WaitUntilGone();
        Sc($"create {AppInfo.ServiceName} binPath= \"\\\"{exe}\\\"\" start= auto obj= LocalSystem DisplayName= \"{DisplayName}\"", check: true);
        Sc($"description {AppInfo.ServiceName} \"Reads hardware temperature sensors (read-only) for {AppInfo.Name}. No network access.\"");
        Sc($"failure {AppInfo.ServiceName} reset= 86400 actions= restart/5000/restart/30000/none/0");
        Sc($"start {AppInfo.ServiceName}");
        Log($"Installed service for {sid.Value} from {exe}");
        return 0;
    }

    /// <summary>
    /// The SID hand-over file must have been created by that same user (step 1 of the installer runs as them) or by
    /// an administrator: when setup starts from an already-elevated context, Windows makes new files owned by the
    /// Administrators group (found by the installed-app test). A non-admin user can't create a file owned by
    /// Administrators, so they still can't plant someone else's SID; at most their own (documented residual risk).
    /// </summary>
    public static bool SidFileOwnerAcceptable(SecurityIdentifier? owner, SecurityIdentifier sid, out SecurityIdentifier? ownerOut)
    {
        ownerOut = owner;
        var admins = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
        return owner is not null && (owner == sid || owner == admins);
    }

    private static int Uninstall()
    {
        RequireAdmin();
        Sc($"stop {AppInfo.ServiceName}");
        Sc($"delete {AppInfo.ServiceName}");
        WaitUntilGone();
        Log("Service removed");
        return 0;
    }

    private static int SetRetention(int days)
    {
        RequireAdmin();
        if (days is < 1 or > 365) throw new ArgumentOutOfRangeException(nameof(days), "1–365");
        var config = ServiceConfig.Load(ServiceConfig.DefaultPath);
        (config with { HistoryRetentionDays = days }).Save(ServiceConfig.DefaultPath);
        Sc($"stop {AppInfo.ServiceName}");
        WaitForState("STOPPED");
        Sc($"start {AppInfo.ServiceName}");
        Log($"History retention set to {days} days");
        return 0;
    }

    /// <summary>
    /// %ProgramData%\PcHeatMonitor: Administrators + SYSTEM full control, nobody else (history and config are the
    /// service's); logs\ additionally readable by Users so "Open logs folder" works. Inheritance from ProgramData
    /// (which lets Users create files) is removed.
    /// </summary>
    public static void PrepareDataFolder()
    {
        var root = Directory.CreateDirectory(AppInfo.ServiceDataFolder);
        var admins = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
        var system = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
        var users = new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null);
        const InheritanceFlags inherit = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;

        var sec = new DirectorySecurity();
        sec.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        sec.AddAccessRule(new FileSystemAccessRule(admins, FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
        sec.AddAccessRule(new FileSystemAccessRule(system, FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
        root.SetAccessControl(sec);

        var logs = Directory.CreateDirectory(Path.Combine(root.FullName, "logs"));
        var logSec = logs.GetAccessControl();
        logSec.AddAccessRule(new FileSystemAccessRule(users, FileSystemRights.ReadAndExecute, inherit, PropagationFlags.None, AccessControlType.Allow));
        logs.SetAccessControl(logSec);
    }

    private static void RequireAdmin()
    {
        using var id = WindowsIdentity.GetCurrent();
        if (!new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator))
            throw new UnauthorizedAccessException("This command needs administrator rights.");
    }

    private static int Sc(string arguments, bool check = false)
    {
        using var p = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "sc.exe"), arguments)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
        })!;
        var output = p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        if (check && p.ExitCode != 0) throw new InvalidOperationException($"sc {arguments} failed ({p.ExitCode}): {output.Trim()}");
        return p.ExitCode;
    }

    private static void Sc(string verb, string name) => Sc($"{verb} {name}");

    /// <summary>"sc delete" marks the service for deletion; wait until Windows has really removed it.</summary>
    private static void WaitUntilGone()
    {
        for (var i = 0; i < 40 && Sc($"query {AppInfo.ServiceName}") != 1060; i++) Thread.Sleep(250);   // 1060 = does not exist
    }

    private static void WaitForState(string state)
    {
        for (var i = 0; i < 40; i++)
        {
            using var p = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "sc.exe"), $"query {AppInfo.ServiceName}")
            { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true })!;
            var output = p.StandardOutput.ReadToEnd();
            p.WaitForExit();
            if (output.Contains(state, StringComparison.OrdinalIgnoreCase)) return;
            Thread.Sleep(250);
        }
    }

    private static void Log(string message)
    {
        try
        {
            var dir = Path.Combine(AppInfo.ServiceDataFolder, "logs");
            Directory.CreateDirectory(dir);
            File.AppendAllText(Path.Combine(dir, "setup.log"), $"{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss} {message}{Environment.NewLine}");
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
