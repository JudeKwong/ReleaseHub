using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ReleaseDeck.Core;

public enum RunOutcome
{
    InProgress,
    Succeeded,
    Warning,
    Failed,
    Cancelled,
    CleanupPending,
}

public enum PublishStepKind
{
    Preflight,
    Build,
    Package,
    Changelog,
    GitHubRelease,
    VerifyRemote,
    Cleanup,
    PrepareArtifacts,
}

public enum PublishStepStatus
{
    Pending,
    Running,
    Done,
    Skipped,
    Failed,
    Cancelled,
    Blocked,
}

public sealed class RunStep
{
    public PublishStepKind Kind { get; set; }
    public string Title { get; set; } = "";
    public PublishStepStatus Status { get; set; } = PublishStepStatus.Pending;
    public string Summary { get; set; } = "等待";
    public DateTimeOffset? StartedAtUtc { get; set; }
    public DateTimeOffset? FinishedAtUtc { get; set; }
}

public sealed class RunAssetRecord
{
    public string AssetName { get; set; } = "";
    public string LocalPath { get; set; } = "";
    public long Size { get; set; }
}

public sealed class RunRecord
{
    public string Id { get; set; } = "";
    public string ProjectId { get; set; } = "";
    public string ProjectName { get; set; } = "";
    public string ProjectRoot { get; set; } = "";
    public string Version { get; set; } = "";
    public bool IsPrerelease { get; set; }
    public string? Repo { get; set; }
    public string? Tag { get; set; }
    public string? ReleaseUrl { get; set; }
    public DateTimeOffset StartedAtUtc { get; set; }
    public DateTimeOffset? FinishedAtUtc { get; set; }
    public RunOutcome Outcome { get; set; } = RunOutcome.InProgress;
    public string Summary { get; set; } = "";
    public string? Error { get; set; }
    public List<RunStep> Steps { get; set; } = new();
    public string LogFileName { get; set; } = "run.log";
    public string NotesFileName { get; set; } = "release-notes.md";
    public string RunFileName { get; set; } = "run.json";
    public List<RunAssetRecord> Assets { get; set; } = new();

    public RunStep Step(PublishStepKind kind) => Steps.First(s => s.Kind == kind);
}

public sealed class RunStore
{
    private static readonly Regex SafeRunId = new(@"^[A-Za-z0-9._-]+$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public RunStore(string runsDirectory)
    {
        RunsDirectory = Path.GetFullPath(runsDirectory);
    }

    public string RunsDirectory { get; }

    public RunRecord Create(ProjectRecord project, ReleaseVersion version, string? repo, string? tag)
    {
        Directory.CreateDirectory(RunsDirectory);
        var now = DateTime.Now;
        var slug = Regex.Replace(project.Name, "[^A-Za-z0-9]+", "-").Trim('-');
        if (slug.Length == 0) slug = project.Id.Length > 0 ? "project-" + project.Id[..Math.Min(8, project.Id.Length)] : "project";
        if (slug.Length > 24) slug = slug[..24];
        if (slug.Length == 0) slug = "project";
        var id = $"{now:yyyyMMdd-HHmmss}-{slug}-{version.ToString().Replace('.', '-')}";
        var unique = id;
        var suffix = 2;
        while (Directory.Exists(Path.Combine(RunsDirectory, unique)))
            unique = id + "-" + suffix++;
        id = unique;
        var record = new RunRecord
        {
            Id = id,
            ProjectId = project.Id,
            ProjectName = project.Name,
            ProjectRoot = project.ProjectRoot,
            Version = version.ToString(),
            IsPrerelease = version.IsPrerelease,
            Repo = repo,
            Tag = tag,
            StartedAtUtc = DateTimeOffset.UtcNow,
            Outcome = RunOutcome.InProgress,
            Summary = "发布运行已创建",
            Steps = CreateDefaultSteps(),
        };
        Directory.CreateDirectory(GetRunDirectory(id));
        Save(record);
        return record;
    }

    public static List<RunStep> CreateDefaultSteps() => new()
    {
        new RunStep { Kind = PublishStepKind.Preflight, Title = "预检" },
        new RunStep { Kind = PublishStepKind.PrepareArtifacts, Title = "检查现有产物" },
        new RunStep { Kind = PublishStepKind.Changelog, Title = "更新日志" },
        new RunStep { Kind = PublishStepKind.GitHubRelease, Title = "GitHub Release" },
        new RunStep { Kind = PublishStepKind.VerifyRemote, Title = "核对远端资产" },
    };

    public string GetRunDirectory(string runId)
    {
        if (!SafeRunId.IsMatch(runId))
            throw new InvalidOperationException("非法的运行编号。");
        return Path.Combine(RunsDirectory, runId);
    }

    public string GetLogPath(RunRecord record) => Path.Combine(GetRunDirectory(record.Id), record.LogFileName);
    public string GetNotesPath(RunRecord record) => Path.Combine(GetRunDirectory(record.Id), record.NotesFileName);
    public string GetRunFilePath(string runId) => Path.Combine(GetRunDirectory(runId), "run.json");

    public void Save(RunRecord record)
    {
        var directory = GetRunDirectory(record.Id);
        Directory.CreateDirectory(directory);
        AtomicFile.WriteAllText(Path.Combine(directory, "run.json"), JsonSerializer.Serialize(record, JsonDefaults.Options), new UTF8Encoding(false));
    }

    public RunRecord? Load(string runId)
    {
        try
        {
            var path = GetRunFilePath(runId);
            if (!File.Exists(path)) return null;
            return JsonSerializer.Deserialize<RunRecord>(File.ReadAllText(path, Encoding.UTF8), JsonDefaults.Options);
        }
        catch
        {
            return null;
        }
    }

    public List<RunRecord> LoadAll()
    {
        var result = new List<RunRecord>();
        if (!Directory.Exists(RunsDirectory)) return result;
        foreach (var dir in Directory.EnumerateDirectories(RunsDirectory))
        {
            var id = Path.GetFileName(dir);
            if (!SafeRunId.IsMatch(id)) continue;
            var record = Load(id);
            if (record is not null) result.Add(record);
        }
        return result.OrderByDescending(r => r.StartedAtUtc).ToList();
    }

    public string ReadLog(RunRecord record)
    {
        try
        {
            var path = GetLogPath(record);
            return File.Exists(path) ? File.ReadAllText(path, Encoding.UTF8) : "";
        }
        catch
        {
            return "";
        }
    }
}
