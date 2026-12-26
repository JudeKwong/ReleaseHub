using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace ReleaseDeck.Core;

public sealed class ProjectScanner
{
    private static readonly HashSet<string> NestedRepoSkipped = new(SafeFileWalker.DefaultSkippedDirectories, StringComparer.OrdinalIgnoreCase)
    {
        "releases", "archive", "backups", "promo", "store-assets", "docs", "website", "plugins", "node_modules",
    };

    public async Task<ProjectCatalog> ScanAsync(AppConfig config, RemoteCache? remoteCache = null, CancellationToken cancellationToken = default)
    {
        var catalog = new ProjectCatalog
        {
            ScannedAtUtc = DateTimeOffset.UtcNow,
            ScanRoots = config.ScanRoots.ToList(),
            FromCache = false,
        };
        var discovered = new Dictionary<string, Candidate>(StringComparer.OrdinalIgnoreCase);

        foreach (var rawRoot in config.ScanRoots)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var root = PathUtil.NormalizeDirectory(rawRoot);
            if (!Directory.Exists(root))
            {
                catalog.Warnings.Add($"扫描根目录不存在：{root}");
                continue;
            }
            string[] children;
            try { children = Directory.GetDirectories(root); }
            catch (Exception ex)
            {
                catalog.Warnings.Add($"无法枚举扫描根目录 {root}：{ex.Message}");
                continue;
            }
            foreach (var child in children)
            {
                var directory = PathUtil.NormalizeDirectory(child);
                if (config.IsIgnored(directory)) continue;
                try
                {
                    var info = new DirectoryInfo(directory);
                    if (!info.Exists || (info.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                    if (info.Name.StartsWith(".", StringComparison.Ordinal)) continue;
                    if (File.Exists(Path.Combine(directory, ".releasedeck-app"))) continue; // ReleaseDeck's own workspace
                    if (!LooksLikeProject(directory)) continue;
                }
                catch { continue; }
                discovered[directory] = new Candidate(directory, false);
            }
        }

        foreach (var rawPath in config.ExtraProjectPaths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var directory = PathUtil.NormalizeDirectory(rawPath);
            if (config.IsIgnored(directory)) continue;
            if (!Directory.Exists(directory))
            {
                catalog.Warnings.Add($"手动登记的项目目录不存在：{directory}");
                continue;
            }
            if (File.Exists(Path.Combine(directory, ".releasedeck-app"))) continue;
            if (discovered.TryGetValue(directory, out var existing))
                existing.IsExplicit = true;
            else
                discovered[directory] = new Candidate(directory, true);
        }

        foreach (var candidate in discovered.Values.OrderBy(c => c.Directory, StringComparer.OrdinalIgnoreCase))
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var record = await ScanOneAsync(candidate, config, catalog.Warnings, cancellationToken).ConfigureAwait(false);
                if (remoteCache is not null)
                    RemoteCacheProjector.Apply(record, remoteCache, config.FindPolicy(candidate.Directory).TagTemplate);
                catalog.Projects.Add(record);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                catalog.Warnings.Add($"{Path.GetFileName(candidate.Directory)} 扫描失败：{ex.Message}");
            }
        }

        catalog.Projects = catalog.Projects.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToList();
        return catalog;
    }

    public async Task<ProjectRecord> ScanProjectAsync(
        string projectRoot,
        AppConfig config,
        RemoteCache? remoteCache = null,
        CancellationToken cancellationToken = default)
    {
        var warnings = new List<string>();
        var record = await ScanOneAsync(new Candidate(PathUtil.NormalizeDirectory(projectRoot), false), config, warnings, cancellationToken).ConfigureAwait(false);
        if (remoteCache is not null)
            RemoteCacheProjector.Apply(record, remoteCache, config.FindPolicy(projectRoot).TagTemplate);
        return record;
    }

    private static async Task<ProjectRecord> ScanOneAsync(
        Candidate candidate,
        AppConfig config,
        List<string> catalogWarnings,
        CancellationToken cancellationToken)
    {
        var root = candidate.Directory;
        var directoryName = Path.GetFileName(root);
        var policyFound = config.TryFindPolicy(root, out var policy);
        var repoRoot = FindRepositoryRoot(root, catalogWarnings);
        var inspector = new ProjectInspector();
        var inspection = inspector.Inspect(root, repoRoot, directoryName, policy);

        var record = new ProjectRecord
        {
            Id = StableId(root),
            Name = string.IsNullOrWhiteSpace(policy.DisplayName) ? inspection.BrandName : policy.DisplayName!.Trim(),
            ProjectRoot = root,
            RepositoryRoot = repoRoot,
            GitHubRepositoryOverride = string.IsNullOrWhiteSpace(policy.Repository) ? null : policy.Repository!.Trim(),
            Technologies = inspection.Technologies,
            TechnologyEvidence = inspection.TechnologyEvidence,
            Version = inspection.Version,
            LocalReleaseVersions = inspection.LocalReleaseVersions,
            LatestLocalRelease = inspection.LatestLocalRelease,
            LatestLocalStable = inspection.LatestLocalStable,
            LatestLocalReleaseTimeUtc = inspection.LatestLocalReleaseTimeUtc,
            IsHidden = config.IsRemoved(root),
            HiddenReason = config.IsRemoved(root) ? "已从看板移除" : null,
            IsExplicitlyAdded = candidate.IsExplicit,
            ReleaseFolder = string.IsNullOrWhiteSpace(policy.ReleaseFolder) ? "releases" : policy.ReleaseFolder,
            WorkingDirectory = string.IsNullOrWhiteSpace(policy.WorkingDirectory) ? null : policy.WorkingDirectory,
            HasPolicy = policyFound,
            ScannedAtUtc = DateTimeOffset.UtcNow,
            Notices = inspection.Notices,
        };

        if (repoRoot is not null)
        {
            var git = await ReadOnlyGit.ProbeAsync(repoRoot, cancellationToken).ConfigureAwait(false);
            record.GitDirty = git.StatusAvailable ? git.Dirty : null;
            record.GitChangedCount = git.ChangedCount;
            record.GitBranch = git.Branch;
            record.GitHeadCommit = git.HeadCommit;
            record.LastCommitTimeUtc = git.LastCommitUtc;
            record.GitOriginSanitized = git.SanitizedOrigin;
            record.DetectedGitHubRepository = git.GitHubRepository;
            record.GitError = git.StatusAvailable ? null : PathUtil.Shorten(git.Error ?? "git 查询失败", 220);
        }
        else
        {
            record.GitDirty = null;
            record.GitError = null;
            record.Notices.Add("未发现 Git 仓库：dirty 与最近提交显示为“无 Git 数据”。");
        }

        record.GitHubRepository = !string.IsNullOrWhiteSpace(record.GitHubRepositoryOverride)
            ? record.GitHubRepositoryOverride
            : record.DetectedGitHubRepository;
        if (record.GitHubRepository is not null && !GitHubSlug.IsValid(record.GitHubRepository))
        {
            record.Notices.Add($"仓库标识“{record.GitHubRepository}”不是 owner/name 格式，远端功能会保持禁用。");
            record.GitHubRepository = null;
        }
        return record;
    }

    private static string? FindRepositoryRoot(string projectRoot, List<string> warnings)
    {
        if (Directory.Exists(Path.Combine(projectRoot, ".git")) || File.Exists(Path.Combine(projectRoot, ".git")))
            return projectRoot;

        var nested = SafeFileWalker.EnumerateDirectories(projectRoot, 2, NestedRepoSkipped)
            .Where(dir => Directory.Exists(Path.Combine(dir, ".git")) || File.Exists(Path.Combine(dir, ".git")))
            .Select(PathUtil.NormalizeDirectory)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (nested.Count == 1) return nested[0];
        if (nested.Count > 1)
        {
            warnings.Add($"{Path.GetFileName(projectRoot)} 下有多个嵌套 Git 仓库，无法确定主仓库；dirty 与最近提交留空（未猜测）。");
            return null;
        }
        return null;
    }

    public static bool LooksLikeProject(string directory)
    {
        try
        {
            if (File.Exists(Path.Combine(directory, "README.md")) ||
                Directory.Exists(Path.Combine(directory, "releases")) ||
                Directory.Exists(Path.Combine(directory, ".git")) ||
                File.Exists(Path.Combine(directory, ".git")))
                return true;

            foreach (var file in Directory.EnumerateFiles(directory))
            {
                var name = Path.GetFileName(file);
                var ext = Path.GetExtension(file);
                if (name.Equals("package.json", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("CHANGELOG.md", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("AndroidManifest.xml", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("manifest.json", StringComparison.OrdinalIgnoreCase) ||
                    ext.Equals(".sln", StringComparison.OrdinalIgnoreCase) ||
                    ext.Equals(".slnx", StringComparison.OrdinalIgnoreCase) ||
                    ext.Equals(".csproj", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("build.gradle", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("build.gradle.kts", StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            foreach (var file in SafeFileWalker.EnumerateFiles(directory, 3))
            {
                var name = Path.GetFileName(file);
                var ext = Path.GetExtension(file);
                if (name.Equals("package.json", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("AndroidManifest.xml", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("manifest.json", StringComparison.OrdinalIgnoreCase) ||
                    ext.Equals(".sln", StringComparison.OrdinalIgnoreCase) ||
                    ext.Equals(".slnx", StringComparison.OrdinalIgnoreCase) ||
                    ext.Equals(".csproj", StringComparison.OrdinalIgnoreCase))
                    return true;
            }
        }
        catch { }
        return false;
    }

    private static string StableId(string path)
    {
        var normalized = PathUtil.NormalizeDirectory(path).ToLowerInvariant();
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalized)))[..16].ToLowerInvariant();
    }

    private sealed class Candidate
    {
        public Candidate(string directory, bool isExplicit)
        {
            Directory = directory;
            IsExplicit = isExplicit;
        }

        public string Directory { get; }
        public bool IsExplicit { get; set; }
    }
}

public static class GitHubSlug
{
    public static bool IsValid(string? slug)
    {
        if (string.IsNullOrWhiteSpace(slug)) return false;
        return Regex.IsMatch(slug.Trim(), @"^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$");
    }
}

public static class RemoteCacheProjector
{
    public static void Apply(ProjectRecord record, RemoteCache cache, string tagTemplate)
    {
        record.RemoteFetchedAtUtc = null;
        record.RemoteLatestStable = null;
        record.RemoteLatestPublishedAtUtc = null;
        record.RemotePublishedVersion = null;
        record.RemoteCurrentPublishedAtUtc = null;
        record.RemoteLatestTag = null;
        if (record.GitHubRepository is null) return;
        var snapshot = cache.Repos.FirstOrDefault(pair => pair.Key.Equals(record.GitHubRepository, StringComparison.OrdinalIgnoreCase)).Value;
        if (snapshot is null) return;

        record.RemoteFetchedAtUtc = snapshot.FetchedAtUtc;
        var published = snapshot.Releases.Where(r => !r.Draft && r.PublishedAtUtc is not null).ToList();
        record.RemoteLatestPublishedAtUtc = published.OrderByDescending(r => r.PublishedAtUtc).FirstOrDefault()?.PublishedAtUtc;
        var stable = new List<(ReleaseVersion Version, RemoteReleaseSummary Release)>();
        foreach (var release in published)
        {
            if (release.Prerelease) continue;
            if (!ReleaseVersion.TryParseTag(release.TagName, tagTemplate, out var version) || version.IsPrerelease)
                continue;
            stable.Add((version, release));
        }
        var best = stable.OrderByDescending(item => item.Version).FirstOrDefault();
        record.RemoteLatestStable = best.Version;
        record.RemoteLatestTag = best.Release?.TagName;
        if (record.Version.Adopted is not null)
        {
            var current = published.FirstOrDefault(r => ReleaseVersion.TryParseTag(r.TagName, tagTemplate, out var v) && v.Equals(record.Version.Adopted));
            if (current is not null)
            {
                record.RemotePublishedVersion = record.Version.Adopted;
                record.RemoteCurrentPublishedAtUtc = current.PublishedAtUtc;
            }
        }
    }
}

public sealed class GitProbeResult
{
    public bool StatusAvailable { get; init; }
    public bool Dirty { get; init; }
    public int ChangedCount { get; init; }
    public string? Branch { get; init; }
    public string? HeadCommit { get; init; }
    public DateTimeOffset? LastCommitUtc { get; init; }
    public string? GitHubRepository { get; init; }
    public string? SanitizedOrigin { get; init; }
    public string? Error { get; init; }
}

public static class ReadOnlyGit
{
    public static async Task<GitProbeResult> ProbeAsync(string repoRoot, CancellationToken cancellationToken = default)
    {
        var status = await RunAsync(repoRoot, new[] { "status", "--porcelain=v2", "--branch", "--untracked-files=normal" }, cancellationToken).ConfigureAwait(false);
        if (status.ExitCode != 0 || !status.Started)
        {
            var error = string.IsNullOrWhiteSpace(status.StdErr) ? status.StartError ?? "git status 失败" : status.StdErr.Trim();
            return new GitProbeResult { StatusAvailable = false, Error = error };
        }

        var changed = 0;
        string? branch = null;
        foreach (var line in status.StdOut.Split('\n'))
        {
            var text = line.TrimEnd('\r');
            if (text.StartsWith("# branch.head ", StringComparison.Ordinal))
            {
                var head = text["# branch.head ".Length..].Trim();
                branch = head.Equals("(detached)", StringComparison.Ordinal) ? "detached" : head;
            }
            else if (text.StartsWith("1 ", StringComparison.Ordinal) || text.StartsWith("2 ", StringComparison.Ordinal) ||
                     text.StartsWith("u ", StringComparison.Ordinal) || text.StartsWith("? ", StringComparison.Ordinal))
            {
                changed++;
            }
        }

        string? headCommit = null;
        DateTimeOffset? lastCommit = null;
        var log = await RunAsync(repoRoot, new[] { "log", "-1", "--format=%cI%x09%H%x09%s" }, cancellationToken).ConfigureAwait(false);
        if (log.ExitCode == 0)
        {
            var parts = log.StdOut.Trim().Split('\t', 3);
            if (parts.Length >= 2 && DateTimeOffset.TryParse(parts[0], CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var time))
            {
                lastCommit = time.ToUniversalTime();
                headCommit = parts[1].Trim();
            }
        }

        string? githubRepo = null;
        string? sanitizedOrigin = null;
        var remote = await RunAsync(repoRoot, new[] { "remote", "get-url", "origin" }, cancellationToken).ConfigureAwait(false);
        if (remote.ExitCode == 0 && !string.IsNullOrWhiteSpace(remote.StdOut))
            ParseGitHubRemote(remote.StdOut.Trim(), out githubRepo, out sanitizedOrigin);

        return new GitProbeResult
        {
            StatusAvailable = true,
            Dirty = changed > 0,
            ChangedCount = changed,
            Branch = branch,
            HeadCommit = headCommit,
            LastCommitUtc = lastCommit,
            GitHubRepository = githubRepo,
            SanitizedOrigin = sanitizedOrigin,
        };
    }

    public static async Task<string[]> GetRecentCommitSubjectsAsync(string repoRoot, string? range, int max, CancellationToken cancellationToken = default)
    {
        var args = new List<string> { "log", "--no-merges", "-n", max.ToString(CultureInfo.InvariantCulture), "--format=%h\t%s" };
        if (!string.IsNullOrWhiteSpace(range)) args.Add(range);
        var result = await RunAsync(repoRoot, args.ToArray(), cancellationToken).ConfigureAwait(false);
        if (result.ExitCode != 0) return Array.Empty<string>();
        return result.StdOut.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.TrimEnd('\r'))
            .Where(l => l.Length > 0)
            .ToArray();
    }

    public static async Task<bool> HasTagAsync(string repoRoot, string tag, CancellationToken cancellationToken = default)
    {
        var result = await RunAsync(repoRoot, new[] { "rev-parse", "--verify", "--quiet", "refs/tags/" + tag }, cancellationToken).ConfigureAwait(false);
        return result.ExitCode == 0;
    }

    public static async Task<GitCommandResult> RunAsync(string repoRoot, IReadOnlyList<string> args, CancellationToken cancellationToken = default)
    {
        var psi = new ProcessStartInfo
        {
            FileName = "git",
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        psi.Environment["GIT_OPTIONAL_LOCKS"] = "0";
        psi.Environment["GIT_TERMINAL_PROMPT"] = "0";
        psi.ArgumentList.Add("--no-optional-locks");
        psi.ArgumentList.Add("-C");
        psi.ArgumentList.Add(repoRoot);
        psi.ArgumentList.Add("-c");
        psi.ArgumentList.Add("core.fsmonitor=false");
        psi.ArgumentList.Add("-c");
        psi.ArgumentList.Add("core.untrackedCache=false");
        foreach (var arg in args) psi.ArgumentList.Add(arg);

        using var process = new Process { StartInfo = psi };
        try
        {
            if (!process.Start())
                return new GitCommandResult(-1, "", "无法启动 git", false, "无法启动 git");
        }
        catch (Exception ex)
        {
            return new GitCommandResult(-1, "", ex.Message, false, ex.Message);
        }
        var stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);
        try
        {
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            return new GitCommandResult(process.ExitCode, await stdoutTask.ConfigureAwait(false), await stderrTask.ConfigureAwait(false), true, null);
        }
        catch (OperationCanceledException)
        {
            // Never terminate the child process. The caller stops waiting and abandons the read-only query.
            _ = stdoutTask.ContinueWith(_ => { }, TaskScheduler.Default);
            _ = stderrTask.ContinueWith(_ => { }, TaskScheduler.Default);
            throw;
        }
    }

    private static void ParseGitHubRemote(string remote, out string? repo, out string? sanitized)
    {
        repo = null;
        sanitized = null;
        var text = remote.Trim();
        var match = Regex.Match(text, @"github\.com[/:](?<owner>[^/\s]+)/(?<name>[^/\s]+?)(?:\.git)?/?$", RegexOptions.IgnoreCase);
        if (!match.Success)
        {
            try
            {
                if (Uri.TryCreate(text, UriKind.Absolute, out var uri))
                    sanitized = uri.Scheme + "://" + uri.Host + uri.AbsolutePath.TrimEnd('/');
            }
            catch { }
            return;
        }
        repo = match.Groups["owner"].Value + "/" + match.Groups["name"].Value;
        sanitized = "https://github.com/" + repo;
    }
}

public sealed record GitCommandResult(int ExitCode, string StdOut, string StdErr, bool Started, string? StartError);
