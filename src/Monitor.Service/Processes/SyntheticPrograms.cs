using PcHeatMonitor.Core.Providers;

namespace PcHeatMonitor.Service.Processes;

/// <summary>
/// Made-up program usage that fits each synthetic scenario. Used whenever the sensors are synthetic, so
/// screenshots and demos never show the real programs running on the developer's PC.
/// </summary>
public static class SyntheticPrograms
{
    public static ProgramSample Sample(SyntheticScenario scenario, DateTimeOffset now, double intervalSeconds = 2)
    {
        var cores = Environment.ProcessorCount;
        // A small deterministic wobble (±10 %) so smoothing and the calm ordering have something to do in demos.
        var wobble = 1 + 0.1 * Math.Sin(now.ToUnixTimeSeconds() / 7.0);
        ProgramTick T(string name, string[] procs, double cpuPct, double? gpuPct, double memoryMb) =>
            new(name, procs, cpuPct * wobble / 100 * intervalSeconds * cores, cpuPct * wobble, gpuPct, memoryMb);
        IReadOnlyList<ProgramTick> programs = scenario switch
        {
            SyntheticScenario.AiJob or SyntheticScenario.ThrottlingGpu =>
            [
                T("Ollama", ["ollama_llama_server.exe", "ollama.exe"], 18, 96, 5200),
                T("Claude Code", ["node.exe", "dotnet.exe", "MSBuild.exe", "VBCSCompiler.exe"], 38, 0, 2100),
                T("Chrome", ["chrome.exe"], 4, 2, 1450),
                T("VS Code", ["Code.exe"], 2, 1, 900),
                T("Spotify", ["Spotify.exe"], 1, 0, 310),
            ],
            SyntheticScenario.CpuBoundGame =>
            [
                T("Steam", ["game.exe", "steamwebhelper.exe"], 31, 55, 6100),
                T("Discord", ["Discord.exe"], 2, 1, 420),
                T("Chrome", ["chrome.exe"], 1, 0, 980),
            ],
            SyntheticScenario.HotIdle =>
            [
                T("Windows Update", ["TiWorker.exe", "TrustedInstaller.exe"], 6, 0, 260),
                T("Microsoft Defender", ["MsMpEng.exe"], 1, 0, 180),
            ],
            SyntheticScenario.HotNvme =>
            [
                T("Python", ["python.exe"], 9, 2, 3300),
                T("Explorer", ["explorer.exe"], 1, 0, 140),
            ],
            _ =>
            [
                T("Chrome", ["chrome.exe"], 3.2, 1, 1450),
                T("Claude Code", ["node.exe", "dotnet.exe"], 1.6, 0, 820),
                T("VS Code", ["Code.exe"], 1.1, 0.5, 900),
                T("Spotify", ["Spotify.exe"], 0.8, 0, 310),
                T("Discord", ["Discord.exe"], 0.6, 0.3, 420),
            ],
        };
        return new ProgramSample(now, intervalSeconds, programs);
    }
}
