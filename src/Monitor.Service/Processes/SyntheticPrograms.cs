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
        ProgramTick T(string name, string[] procs, double cpuPct, double? gpuPct) =>
            new(name, procs, cpuPct / 100 * intervalSeconds * cores, cpuPct, gpuPct);
        IReadOnlyList<ProgramTick> programs = scenario switch
        {
            SyntheticScenario.AiJob or SyntheticScenario.ThrottlingGpu =>
            [
                T("Ollama", ["ollama_llama_server.exe", "ollama.exe"], 18, 96),
                T("Claude Code", ["node.exe", "dotnet.exe"], 6, 0),
                T("Chrome", ["chrome.exe"], 2, 1),
            ],
            SyntheticScenario.CpuBoundGame =>
            [
                T("Steam", ["game.exe", "steamwebhelper.exe"], 31, 55),
                T("Discord", ["Discord.exe"], 2, 1),
            ],
            SyntheticScenario.HotIdle =>
            [
                T("Windows Update", ["TiWorker.exe", "TrustedInstaller.exe"], 6, 0),
                T("Microsoft Defender", ["MsMpEng.exe"], 1, 0),
            ],
            SyntheticScenario.HotNvme =>
            [
                T("Python", ["python.exe"], 9, 2),
                T("Explorer", ["explorer.exe"], 1, 0),
            ],
            _ =>
            [
                T("Claude Code", ["node.exe", "dotnet.exe", "MSBuild.exe"], 1, 0),
            ],
        };
        return new ProgramSample(now, intervalSeconds, programs);
    }
}
