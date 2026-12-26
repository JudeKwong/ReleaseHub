using System.IO;

namespace ReleaseDeck.App;

public sealed class StartupOptions
{
    public string DataDirectory { get; init; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ReleaseDeck");

    public bool GlassDisabled { get; set; }
    public string? RootOverride { get; init; }
    public string? SnapshotDirectory { get; init; }
    public string? SnapshotProject { get; init; }
    public int AutoExitSeconds { get; init; }
    public string? NotifyProbeResultPath { get; init; }
    public string? UiPipelineResultPath { get; init; }
    public string? UiPipelineProject { get; init; }
    public string? GhExecutableOverride { get; init; }
    public string? UiCleanTestUntrackedPath { get; init; }

    public static StartupOptions Parse(string[] args)
    {
        var dataDirectory = Environment.GetEnvironmentVariable("RELEASEDECK_DATA_DIR");
        if (string.IsNullOrWhiteSpace(dataDirectory))
            dataDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ReleaseDeck");
        string? root = null;
        string? snapshot = null;
        string? snapshotProject = null;
        var autoExitSeconds = 0;
        string? notifyProbe = null;
        string? pipelineResult = null;
        string? pipelineProject = null;
        string? ghExecutable = null;
        string? cleanUntracked = null;
        var noGlass = false;
        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--data-dir" when i + 1 < args.Length:
                    dataDirectory = args[++i];
                    break;
                case "--root" when i + 1 < args.Length:
                    root = args[++i];
                    break;
                case "--no-glass":
                    noGlass = true;
                    break;
                case "--snapshot" when i + 1 < args.Length:
                    snapshot = args[++i];
                    break;
                case "--snapshot-project" when i + 1 < args.Length:
                    snapshotProject = args[++i];
                    break;
                case "--auto-exit" when i + 1 < args.Length && int.TryParse(args[i + 1], out var seconds):
                    autoExitSeconds = Math.Clamp(seconds, 1, 300);
                    i++;
                    break;
                case "--ui-pipeline-test" when i + 1 < args.Length:
                    pipelineResult = args[++i];
                    break;
                case "--ui-pipeline-project" when i + 1 < args.Length:
                    pipelineProject = args[++i];
                    break;
                case "--gh-exe" when i + 1 < args.Length:
                    ghExecutable = args[++i];
                    break;
                case "--notify-probe" when i + 1 < args.Length:
                    notifyProbe = args[++i];
                    break;
                case "--ui-clean-test-untracked" when i + 1 < args.Length:
                    cleanUntracked = args[++i];
                    break;
            }
        }
        return new StartupOptions
        {
            DataDirectory = Path.GetFullPath(dataDirectory),
            GlassDisabled = noGlass,
            RootOverride = string.IsNullOrWhiteSpace(root) ? null : Path.GetFullPath(root),
            SnapshotDirectory = string.IsNullOrWhiteSpace(snapshot) ? null : Path.GetFullPath(snapshot),
            SnapshotProject = snapshotProject,
            AutoExitSeconds = autoExitSeconds,
            NotifyProbeResultPath = string.IsNullOrWhiteSpace(notifyProbe) ? null : Path.GetFullPath(notifyProbe),
            UiPipelineResultPath = string.IsNullOrWhiteSpace(pipelineResult) ? null : Path.GetFullPath(pipelineResult),
            UiPipelineProject = pipelineProject,
            GhExecutableOverride = string.IsNullOrWhiteSpace(ghExecutable) ? null : Path.GetFullPath(ghExecutable),
            UiCleanTestUntrackedPath = string.IsNullOrWhiteSpace(cleanUntracked) ? null : Path.GetFullPath(cleanUntracked),
        };
    }
}
