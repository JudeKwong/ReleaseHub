using System.Globalization;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace ReleaseDeck.Core;

public enum VersionStage
{
    Beta = 0,
    Rc = 1,
    Stable = 2,
}

/// <summary>
/// Release numbering used by the shared rules: x.y.z, optionally followed by betaN or rcN.
/// Numeric core segments are never invented or modified by ReleaseDeck.
/// </summary>
public sealed record ReleaseVersion : IComparable<ReleaseVersion>, IComparable
{
    private static readonly Regex Pattern = new(
        @"^[vV]?(\d{1,5})\.(\d{1,5})\.(\d{1,5})(?:[\s._-]*(beta|rc)[\s._-]*(\d{1,5}))?$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    [JsonConstructor]
    public ReleaseVersion(int major, int minor, int patch, VersionStage stage = VersionStage.Stable, int? stageNumber = null)
    {
        if (major < 0 || minor < 0 || patch < 0)
            throw new ArgumentOutOfRangeException(nameof(major), "版本号不能为负数。");
        if (stage == VersionStage.Stable && stageNumber is not null && stageNumber != 0)
            throw new ArgumentException("正式版不能带阶段序号。", nameof(stageNumber));
        if (stage != VersionStage.Stable && stageNumber is null or < 1)
            throw new ArgumentException("beta / rc 版本必须带大于 0 的阶段序号。", nameof(stageNumber));
        Major = major;
        Minor = minor;
        Patch = patch;
        Stage = stage;
        StageNumber = stage == VersionStage.Stable ? null : stageNumber;
    }

    public int Major { get; init; }
    public int Minor { get; init; }
    public int Patch { get; init; }
    public VersionStage Stage { get; init; }
    public int? StageNumber { get; init; }

    [JsonIgnore]
    public bool IsPrerelease => Stage != VersionStage.Stable;

    [JsonIgnore]
    public string ChannelKey => Stage switch
    {
        VersionStage.Beta => "beta",
        VersionStage.Rc => "rc",
        _ => "stable",
    };

    [JsonIgnore]
    public string CoreText => string.Create(CultureInfo.InvariantCulture, $"{Major}.{Minor}.{Patch}");

    public static bool TryParse(string? raw, out ReleaseVersion version)
    {
        version = null!;
        if (string.IsNullOrWhiteSpace(raw))
            return false;

        var candidate = raw.Trim().Trim('`', '*', '"', '\'', '[', ']', '(', ')', '。', ',', ';', '，', '；');
        candidate = Regex.Replace(candidate, @"\s+", " ").Trim();
        var match = Pattern.Match(candidate);
        if (!match.Success)
            return false;
        if (!int.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var major) ||
            !int.TryParse(match.Groups[2].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var minor) ||
            !int.TryParse(match.Groups[3].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var patch))
            return false;

        var stage = VersionStage.Stable;
        int? stageNumber = null;
        if (match.Groups[4].Success)
        {
            stage = match.Groups[4].Value.Equals("rc", StringComparison.OrdinalIgnoreCase)
                ? VersionStage.Rc
                : VersionStage.Beta;
            if (!int.TryParse(match.Groups[5].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var number) || number < 1)
                return false;
            stageNumber = number;
        }

        version = new ReleaseVersion(major, minor, patch, stage, stageNumber);
        return true;
    }

    public static bool TryParseTag(string? tag, string template, out ReleaseVersion version)
    {
        version = null!;
        if (string.IsNullOrWhiteSpace(tag))
            return false;

        var value = tag.Trim();
        if (TryParse(value, out version))
            return true;

        var marker = template.IndexOf("{version}", StringComparison.OrdinalIgnoreCase);
        if (marker < 0)
            return false;
        var prefix = template[..marker];
        var suffix = template[(marker + "{version}".Length)..];
        if (prefix.Length > 0 && value.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            value = value[prefix.Length..];
        if (suffix.Length > 0 && value.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            value = value[..^suffix.Length];
        return TryParse(value, out version);
    }

    public int CompareTo(ReleaseVersion? other)
    {
        if (other is null)
            return 1;
        var core = Major.CompareTo(other.Major);
        if (core != 0) return core;
        core = Minor.CompareTo(other.Minor);
        if (core != 0) return core;
        core = Patch.CompareTo(other.Patch);
        if (core != 0) return core;
        core = Stage.CompareTo(other.Stage);
        if (core != 0) return core;
        if (Stage == VersionStage.Stable)
            return 0;
        return (StageNumber ?? 0).CompareTo(other.StageNumber ?? 0);
    }

    public int CompareTo(object? obj) => obj switch
    {
        null => 1,
        ReleaseVersion other => CompareTo(other),
        _ => throw new ArgumentException("只能比较 ReleaseVersion。", nameof(obj)),
    };

    public override string ToString()
    {
        var core = string.Create(CultureInfo.InvariantCulture, $"{Major}.{Minor}.{Patch}");
        return Stage switch
        {
            VersionStage.Beta => core + "beta" + StageNumber?.ToString(CultureInfo.InvariantCulture),
            VersionStage.Rc => core + "rc" + StageNumber?.ToString(CultureInfo.InvariantCulture),
            _ => core,
        };
    }
}

public enum VersionConfidence
{
    Undetermined,
    Low,
    Medium,
    High,
}

public enum EvidenceKind
{
    BuildMetadata,
    Changelog,
    ReleaseDirectory,
    Readme,
    RemoteRelease,
}

public sealed class VersionEvidence
{
    public EvidenceKind Kind { get; set; }
    public string Label { get; set; } = "";
    public string? FilePath { get; set; }
    public int? Line { get; set; }
    public string? RawVersion { get; set; }
    public ReleaseVersion? Version { get; set; }
    public string? Detail { get; set; }
    public bool IsPrimary { get; set; } = true;
    public bool AgreesWithAdopted { get; set; }
}

public sealed class VersionDecision
{
    public ReleaseVersion? Adopted { get; set; }
    public VersionConfidence Confidence { get; set; }
    public string Summary { get; set; } = "";
    public List<VersionEvidence> Evidence { get; set; } = new();
    public List<string> Notes { get; set; } = new();

    [JsonIgnore]
    public bool IsDetermined => Adopted is not null;
}

public sealed class ProjectRecord
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string ProjectRoot { get; set; } = "";
    public string? RepositoryRoot { get; set; }
    public string? GitHubRepositoryOverride { get; set; }
    public List<string> Technologies { get; set; } = new();
    public List<string> TechnologyEvidence { get; set; } = new();
    public VersionDecision Version { get; set; } = new();
    public List<ReleaseVersion> LocalReleaseVersions { get; set; } = new();
    public ReleaseVersion? LatestLocalRelease { get; set; }
    public ReleaseVersion? LatestLocalStable { get; set; }
    public DateTimeOffset? LatestLocalReleaseTimeUtc { get; set; }
    public bool? GitDirty { get; set; }
    public int GitChangedCount { get; set; }
    public string? GitBranch { get; set; }
    public string? GitHeadCommit { get; set; }
    public DateTimeOffset? LastCommitTimeUtc { get; set; }
    public string? GitOriginSanitized { get; set; }
    public string? DetectedGitHubRepository { get; set; }
    public string? GitHubRepository { get; set; }
    public bool IsHidden { get; set; }
    public string? HiddenReason { get; set; }
    public bool IsExplicitlyAdded { get; set; }
    public string ReleaseFolder { get; set; } = "releases";
    public string? WorkingDirectory { get; set; }
    public bool HasPolicy { get; set; }
    public string? GitError { get; set; }
    public List<string> Notices { get; set; } = new();
    public string? RemoteFetchedAtUtcLabel { get; set; }
    public DateTimeOffset? RemoteFetchedAtUtc { get; set; }
    public ReleaseVersion? RemoteLatestStable { get; set; }
    public DateTimeOffset? RemoteLatestPublishedAtUtc { get; set; }
    public ReleaseVersion? RemotePublishedVersion { get; set; }
    public DateTimeOffset? RemoteCurrentPublishedAtUtc { get; set; }
    public string? RemoteLatestTag { get; set; }
    public DateTimeOffset ScannedAtUtc { get; set; }

    [JsonIgnore]
    public bool IsDirty => GitDirty == true;

    [JsonIgnore]
    public ReleaseVersion? LatestStableAny
    {
        get
        {
            if (LatestLocalStable is null) return RemoteLatestStable;
            if (RemoteLatestStable is null) return LatestLocalStable;
            return LatestLocalStable.CompareTo(RemoteLatestStable) >= 0 ? LatestLocalStable : RemoteLatestStable;
        }
    }
}

public sealed class ProjectCatalog
{
    public DateTimeOffset ScannedAtUtc { get; set; }
    public List<string> ScanRoots { get; set; } = new();
    public List<ProjectRecord> Projects { get; set; } = new();
    public List<string> Warnings { get; set; } = new();
    public bool FromCache { get; set; }
}

public sealed class RemoteReleaseAsset
{
    [JsonPropertyName("name")]
    public string Name { get; set; } = "";

    [JsonPropertyName("size")]
    public long Size { get; set; }

    [JsonPropertyName("digest")]
    public string? Digest { get; set; }

    [JsonPropertyName("state")]
    public string? State { get; set; }
}

public sealed class GitHubRelease
{
    [JsonPropertyName("id")]
    public long Id { get; set; }

    [JsonPropertyName("html_url")]
    public string? HtmlUrl { get; set; }

    [JsonPropertyName("tag_name")]
    public string TagName { get; set; } = "";

    [JsonPropertyName("name")]
    public string? Name { get; set; }

    [JsonPropertyName("draft")]
    public bool Draft { get; set; }

    [JsonPropertyName("prerelease")]
    public bool Prerelease { get; set; }

    [JsonPropertyName("created_at")]
    public DateTimeOffset? CreatedAt { get; set; }

    [JsonPropertyName("published_at")]
    public DateTimeOffset? PublishedAt { get; set; }

    [JsonPropertyName("assets")]
    public List<RemoteReleaseAsset> Assets { get; set; } = new();
}

public sealed class RemoteReleaseSummary
{
    public string TagName { get; set; } = "";
    public bool Draft { get; set; }
    public bool Prerelease { get; set; }
    public DateTimeOffset? PublishedAtUtc { get; set; }
    public string? HtmlUrl { get; set; }
}

public sealed class RemoteRepoSnapshot
{
    public string Repo { get; set; } = "";
    public DateTimeOffset FetchedAtUtc { get; set; }
    public List<RemoteReleaseSummary> Releases { get; set; } = new();
}

public sealed class RemoteCache
{
    public int SchemaVersion { get; set; } = 1;
    public Dictionary<string, RemoteRepoSnapshot> Repos { get; set; } = new();
}

public sealed class AssetComparison
{
    public List<string> Missing { get; set; } = new();
    public List<string> Extra { get; set; } = new();
    public List<string> SizeMismatches { get; set; } = new();

    [JsonIgnore]
    public bool IsPerfect => Missing.Count == 0 && Extra.Count == 0 && SizeMismatches.Count == 0;
}
