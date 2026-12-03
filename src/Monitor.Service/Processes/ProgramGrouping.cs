namespace PcHeatMonitor.Service.Processes;

/// <summary>
/// Groups processes under the program that started them ("Claude Code" = node.exe + the dotnet/MSBuild/ffmpeg it
/// launched). Walk up the parent chain until a launcher boundary (Explorer, services, a terminal host); from the
/// top of that chain, the first process that isn't a shell is the program. Pure: tested without real processes.
/// </summary>
public static class ProgramGrouping
{
    /// <summary>Above these we never go: they launch everything (desktop, services, terminal windows).</summary>
    private static readonly HashSet<string> Boundaries = new(StringComparer.OrdinalIgnoreCase)
    {
        "explorer.exe", "services.exe", "svchost.exe", "wininit.exe", "winlogon.exe", "smss.exe", "csrss.exe",
        "System", "Idle", "Registry", "userinit.exe", "sihost.exe", "taskhostw.exe", "RuntimeBroker.exe", "dllhost.exe",
        "WindowsTerminal.exe", "OpenConsole.exe", "conhost.exe", "ShellExperienceHost.exe", "StartMenuExperienceHost.exe",
        "SearchHost.exe", "ApplicationFrameHost.exe", "wslhost.exe", "taskmgr.exe",
    };

    /// <summary>Shells and launchers that run other programs: never the "program" unless nothing else is there.</summary>
    private static readonly HashSet<string> Shells = new(StringComparer.OrdinalIgnoreCase)
    {
        "cmd.exe", "powershell.exe", "pwsh.exe", "bash.exe", "wsl.exe", "sh.exe", "git-bash.exe", "mintty.exe", "wt.exe",
        "nu.exe", "fish.exe", "zsh.exe", "py.exe",
    };

    /// <summary>Friendly names for common programs (exe → label). Unknown ones use the exe name without ".exe".</summary>
    private static readonly Dictionary<string, string> Labels = new(StringComparer.OrdinalIgnoreCase)
    {
        ["claude.exe"] = "Claude Code", ["Code.exe"] = "VS Code", ["Cursor.exe"] = "Cursor", ["devenv.exe"] = "Visual Studio",
        ["rider64.exe"] = "Rider", ["idea64.exe"] = "IntelliJ IDEA", ["chrome.exe"] = "Chrome", ["msedge.exe"] = "Edge",
        ["firefox.exe"] = "Firefox", ["brave.exe"] = "Brave", ["ollama.exe"] = "Ollama", ["ollama app.exe"] = "Ollama",
        ["ollama_llama_server.exe"] = "Ollama", ["LM Studio.exe"] = "LM Studio", ["blender.exe"] = "Blender",
        ["steam.exe"] = "Steam", ["steamwebhelper.exe"] = "Steam", ["EpicGamesLauncher.exe"] = "Epic Games",
        ["Discord.exe"] = "Discord", ["obs64.exe"] = "OBS", ["Resolve.exe"] = "DaVinci Resolve", ["Premiere Pro.exe"] = "Premiere Pro",
        ["Photoshop.exe"] = "Photoshop", ["MsMpEng.exe"] = "Microsoft Defender", ["TiWorker.exe"] = "Windows Update",
        ["SearchIndexer.exe"] = "Windows Search", ["vmmem"] = "WSL / virtual machine", ["vmmemWSL"] = "WSL",
        ["Spotify.exe"] = "Spotify", ["Teams.exe"] = "Teams", ["ms-teams.exe"] = "Teams", ["ffmpeg.exe"] = "ffmpeg",
        ["python.exe"] = "Python", ["pythonw.exe"] = "Python", ["node.exe"] = "Node.js", ["dotnet.exe"] = ".NET",
    };

    /// <summary>
    /// Finds the program a process belongs to. <paramref name="label"/> may refine a root's label using its command
    /// line (e.g. node.exe running Claude Code); it receives the root pid and exe name and returns null to keep the default.
    /// </summary>
    public static (int RootPid, string Label) RootOf(int pid, IReadOnlyDictionary<int, ProcessInfo> byPid, Func<int, string, string?>? label = null)
    {
        if (!byPid.TryGetValue(pid, out var cur)) return (pid, "?");

        // chain = the process, its parent, grandparent… up to (not including) a launcher boundary.
        var chain = new List<ProcessInfo>();
        var seen = new HashSet<int>();
        while (!Boundaries.Contains(cur.Name) && seen.Add(cur.Pid))
        {
            chain.Add(cur);
            // A "parent" that started after its child is a reused pid: the real parent is gone.
            if (!byPid.TryGetValue(cur.ParentPid, out var parent) || parent.CreateTime > cur.CreateTime || cur.ParentPid == cur.Pid) break;
            cur = parent;
        }
        if (chain.Count == 0) return (pid, Friendly(byPid[pid].Name));   // the process is itself a boundary (e.g. Explorer)

        // From the top of the chain down, the first process that isn't a shell is the program
        // (user's pwsh → node "Claude Code" → pwsh → dotnet: the program is node).
        var top = Enumerable.Reverse(chain).ToList();
        var root = top.FirstOrDefault(p => !Shells.Contains(p.Name), top[0]);
        return (root.Pid, label?.Invoke(root.Pid, root.Name) ?? Friendly(root.Name));
    }

    public static string Friendly(string exe) =>
        Labels.TryGetValue(exe, out var l) ? l : exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? exe[..^4] : exe;

    /// <summary>Processes that are just "the computer being idle" and never count as a program.</summary>
    public static bool IsIdle(ProcessInfo p) => p.Pid == 0 || p.Name is "Idle";
}
