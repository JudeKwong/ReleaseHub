using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace ReleaseDeck.Core;

public sealed class GitHubException : Exception
{
    public GitHubException(string message) : base(message) { }
}

public sealed record PlannedAsset(string LocalPath, string AssetName, long Size);

public sealed class AssetPlan
{
    public List<PlannedAsset> Assets { get; set; } = new();
    public List<string> MissingPatterns { get; set; } = new();
    public List<string> Collisions { get; set; } = new();
    public List<string> Errors { get; set; } = new();
    public bool IsValid => MissingPatterns.Count == 0 && Collisions.Count == 0 && Errors.Count == 0 && Assets.Count > 0;
}

public static class ReleaseAssetPlanner
{
    public static AssetPlan Plan(string releaseDirectory, IReadOnlyList<string> remotePatterns, ReleaseVersion version)
    {
        var plan = new AssetPlan();
        if (!Directory.Exists(releaseDirectory))
        {
            plan.Errors.Add($"版本目录不存在：{releaseDirectory}");
            return plan;
        }
        // Empty patterns mean "upload every product in releases/<version>/". This is the
        // recommended full-remote default; the final confirmation still shows every asset.
        var patterns = remotePatterns.Count == 0
            ? new List<string> { "**" }
            : GlobSet.ExpandVersion(remotePatterns, version);
        var allFiles = SafeFileWalker.EnumerateFiles(releaseDirectory, 64, new HashSet<string>(StringComparer.OrdinalIgnoreCase)).ToList();
        var matchedFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var pattern in patterns)
        {
            var matches = allFiles.Where(file => GlobSet.IsMatch(new[] { pattern }, PathUtil.RelativePath(releaseDirectory, file))).ToList();
            if (matches.Count == 0)
            {
                plan.MissingPatterns.Add(pattern);
                continue;
            }
            foreach (var file in matches)
                matchedFiles.Add(file);
        }
        foreach (var file in matchedFiles.OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
        {
            var name = Path.GetFileName(file);
            if (string.IsNullOrWhiteSpace(name) || name.Contains('/') || name.Contains('\\'))
            {
                plan.Errors.Add($"远端资产名非法：{name}");
                continue;
            }
            FileInfo info;
            try { info = new FileInfo(file); if (!info.Exists) continue; }
            catch (Exception ex) { plan.Errors.Add($"无法读取资产：{name}（{ex.Message}）"); continue; }
            if (plan.Assets.Any(a => a.AssetName.Equals(name, StringComparison.OrdinalIgnoreCase)))
            {
                plan.Collisions.Add($"远端资产名重复：{name}（GitHub Release 资产名必须唯一）");
                continue;
            }
            plan.Assets.Add(new PlannedAsset(file, name, info.Length));
        }
        if (plan.Assets.Count == 0 && plan.Errors.Count == 0)
            plan.Errors.Add("没有解析到任何远端资产。");
        return plan;
    }

    public static AssetComparison Compare(IReadOnlyList<PlannedAsset> expected, IReadOnlyList<RemoteReleaseAsset> remote)
    {
        var comparison = new AssetComparison();
        var expectedByName = new Dictionary<string, PlannedAsset>(StringComparer.OrdinalIgnoreCase);
        foreach (var asset in expected)
            expectedByName[asset.AssetName] = asset;
        var remoteByName = new Dictionary<string, RemoteReleaseAsset>(StringComparer.OrdinalIgnoreCase);
        foreach (var asset in remote)
            remoteByName[asset.Name] = asset;
        foreach (var pair in expectedByName)
        {
            if (!remoteByName.TryGetValue(pair.Key, out var actual))
                comparison.Missing.Add(pair.Key);
            else if (actual.Size != pair.Value.Size)
                comparison.SizeMismatches.Add($"{pair.Key}：期望 {pair.Value.Size} 字节，远端 {actual.Size} 字节");
        }
        foreach (var remoteAsset in remoteByName.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase))
        {
            if (!expectedByName.ContainsKey(remoteAsset))
                comparison.Extra.Add(remoteAsset);
        }
        return comparison;
    }
}

public sealed record GhCommandResult(int ExitCode, string StdOut, string StdErr, bool Started, string? StartError)
{
    public bool Success => Started && ExitCode == 0;
    public string ErrorText
    {
        get
        {
            var text = !string.IsNullOrWhiteSpace(StdErr) ? StdErr : StdOut;
            if (string.IsNullOrWhiteSpace(text)) text = StartError ?? "gh 命令失败";
            return text.Trim();
        }
    }
}

public sealed class GitHubService
{
    private readonly string _executable;
    private readonly CommandRunner _runner;

    public GitHubService(string executable = "gh", CommandRunner? runner = null)
    {
        _executable = executable;
        _runner = runner ?? new CommandRunner();
    }

    public string Executable => _executable;

    public async Task<GhCommandResult> InvokeCaptureAsync(IEnumerable<string> arguments, CancellationToken cancellationToken = default)
        => await GhInvoker.RunAsync(_executable, arguments.ToList(), null, cancellationToken).ConfigureAwait(false);

    public async Task<(bool LoggedIn, string Message)> GetAuthStatusAsync(LogSanitizer sanitizer, CancellationToken cancellationToken = default)
    {
        var result = await InvokeCaptureAsync(new[] { "auth", "status" }, cancellationToken).ConfigureAwait(false);
        var raw = result.Success ? (string.IsNullOrWhiteSpace(result.StdOut) ? result.StdErr : result.StdOut) : result.ErrorText;
        var message = sanitizer.Sanitize(raw).Replace("\r", "").Trim();
        if (message.Length > 500) message = message[..500];
        return (result.Success, message);
    }

    public async Task<List<GitHubRelease>> ListReleasesAsync(string repo, CancellationToken cancellationToken = default)
    {
        RequireRepo(repo);
        var result = await InvokeCaptureAsync(new[]
        {
            "api", "-H", "Accept: application/vnd.github+json", "-H", "X-GitHub-Api-Version: 2022-11-28",
            $"repos/{repo}/releases?per_page=100",
        }, cancellationToken).ConfigureAwait(false);
        if (!result.Success)
            throw new GitHubException(Summarize(result));
        try
        {
            return JsonSerializer.Deserialize<List<GitHubRelease>>(result.StdOut, JsonDefaults.Compact) ?? new List<GitHubRelease>();
        }
        catch (JsonException ex)
        {
            throw new GitHubException("GitHub 返回的 Release 列表无法解析：" + ex.Message);
        }
    }

    public async Task<RemoteRepoSnapshot> FetchSnapshotAsync(string repo, CancellationToken cancellationToken = default)
    {
        var releases = await ListReleasesAsync(repo, cancellationToken).ConfigureAwait(false);
        return new RemoteRepoSnapshot
        {
            Repo = repo,
            FetchedAtUtc = DateTimeOffset.UtcNow,
            Releases = releases.Select(r => new RemoteReleaseSummary
            {
                TagName = r.TagName,
                Draft = r.Draft,
                Prerelease = r.Prerelease,
                PublishedAtUtc = r.PublishedAt,
                HtmlUrl = r.HtmlUrl,
            }).ToList(),
        };
    }

    public async Task<GitHubRelease?> GetReleaseByTagAsync(string repo, string tag, CancellationToken cancellationToken = default)
    {
        RequireRepo(repo);
        var result = await InvokeCaptureAsync(new[]
        {
            "api", "-H", "Accept: application/vnd.github+json", "-H", "X-GitHub-Api-Version: 2022-11-28",
            $"repos/{repo}/releases/tags/{Uri.EscapeDataString(tag)}",
        }, cancellationToken).ConfigureAwait(false);
        if (!result.Success)
        {
            if (IsNotFound(result)) return null;
            throw new GitHubException(Summarize(result));
        }
        try
        {
            return JsonSerializer.Deserialize<GitHubRelease>(result.StdOut, JsonDefaults.Compact);
        }
        catch (JsonException ex)
        {
            throw new GitHubException("GitHub 返回的 Release 无法解析：" + ex.Message);
        }
    }

    public async Task<bool> TagExistsAsync(string repo, string tag, CancellationToken cancellationToken = default)
    {
        RequireRepo(repo);
        var result = await InvokeCaptureAsync(new[]
        {
            "api", "-H", "Accept: application/vnd.github+json",
            $"repos/{repo}/git/ref/tags/{Uri.EscapeDataString(tag)}",
        }, cancellationToken).ConfigureAwait(false);
        if (result.Success) return true;
        if (IsNotFound(result)) return false;
        throw new GitHubException(Summarize(result));
    }

    public async Task<CommandExecution> CreateDraftReleaseAsync(
        string repo,
        string tag,
        string title,
        string notesFile,
        IReadOnlyList<PlannedAsset> assets,
        LogSanitizer sanitizer,
        Action<LogLine>? onLine = null)
    {
        RequireRepo(repo);
        if (!File.Exists(notesFile))
            throw new GitHubException("Release notes 文件不存在。");
        var arguments = new List<string>
        {
            "release", "create",
            "--repo", repo,
            "--draft",
            "--verify-tag",
            "--title", title,
            "--notes-file", notesFile,
            tag,
        };
        arguments.AddRange(assets.Select(a => a.LocalPath));
        var spec = new CommandSpec
        {
            File = _executable,
            Arguments = arguments,
            WorkingDirectory = Environment.CurrentDirectory,
            Display = "gh " + WindowsArgumentSplitter.Quote("release") + " create" + (assets.Count > 0 ? $" … ({assets.Count} 个资产)" : ""),
            Kind = "github-draft",
        };
        return await _runner.RunAsync(spec, sanitizer, onLine).ConfigureAwait(false);
    }

    public async Task<CommandExecution> PublishDraftReleaseAsync(
        string repo,
        long releaseId,
        LogSanitizer sanitizer,
        Action<LogLine>? onLine = null)
    {
        RequireRepo(repo);
        var spec = new CommandSpec
        {
            File = _executable,
            Arguments = new List<string>
            {
                "api", "--method", "PATCH",
                "-H", "Accept: application/vnd.github+json", "-H", "X-GitHub-Api-Version: 2022-11-28",
                "-F", "draft=false",
                $"repos/{repo}/releases/{releaseId.ToString(CultureInfo.InvariantCulture)}",
            },
            WorkingDirectory = Environment.CurrentDirectory,
            Display = $"gh api --method PATCH repos/{repo}/releases/{releaseId} -F draft=false",
            Kind = "github-publish",
        };
        return await _runner.RunAsync(spec, sanitizer, onLine).ConfigureAwait(false);
    }

    public static string ValidateStableRelease(ReleaseVersion version)
    {
        if (version.IsPrerelease)
            throw new GitHubException($"Beta / RC 版本（{version}）按规则只保留本地，禁止上传到 GitHub Release。");
        return version.ToString();
    }

    private static void RequireRepo(string repo)
    {
        if (!GitHubSlug.IsValid(repo))
            throw new GitHubException($"GitHub 仓库“{repo}”不是有效的 owner/name。");
    }

    private static string Summarize(GhCommandResult result) => PathUtil.Shorten(result.ErrorText.Replace("\r", "").Replace("\n", " "), 500);

    private static bool IsNotFound(GhCommandResult result)
    {
        var text = (result.StdOut + "\n" + result.StdErr + "\n" + result.StartError).ToLowerInvariant();
        return text.Contains("404") || text.Contains("not found");
    }
}

public static class GhInvoker
{
    public static async Task<GhCommandResult> RunAsync(
        string executable,
        IReadOnlyList<string> arguments,
        string? workingDirectory,
        CancellationToken cancellationToken = default)
    {
        var psi = new ProcessStartInfo
        {
            FileName = executable,
            WorkingDirectory = string.IsNullOrWhiteSpace(workingDirectory) ? Environment.CurrentDirectory : workingDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var arg in arguments) psi.ArgumentList.Add(arg);
        psi.Environment["GH_PROMPT_DISABLED"] = "1";
        psi.Environment["GH_PAGER"] = "cat";
        psi.Environment["NO_COLOR"] = "1";
        using var process = new Process { StartInfo = psi };
        try
        {
            if (!process.Start())
                return new GhCommandResult(-1, "", "", false, $"无法启动 {executable}");
        }
        catch (Exception ex)
        {
            return new GhCommandResult(-1, "", "", false, ex.Message);
        }
        var outputTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var errorTask = process.StandardError.ReadToEndAsync(cancellationToken);
        try
        {
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            return new GhCommandResult(process.ExitCode, await outputTask.ConfigureAwait(false), await errorTask.ConfigureAwait(false), true, null);
        }
        catch (OperationCanceledException)
        {
            // Do not terminate gh. Abandon the wait; the user can retry when the command ends.
            _ = outputTask.ContinueWith(_ => { }, TaskScheduler.Default);
            _ = errorTask.ContinueWith(_ => { }, TaskScheduler.Default);
            throw;
        }
    }
}
