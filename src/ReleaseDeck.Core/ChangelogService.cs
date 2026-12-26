using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace ReleaseDeck.Core;

public sealed class ChangelogDraft
{
    public string TargetPath { get; set; } = "";
    public bool FileExists { get; set; }
    public bool HasBom { get; set; }
    public bool AlreadyHasVersion { get; set; }
    public string OriginalContent { get; set; } = "";
    public string NewSection { get; set; } = "";
    public string ProposedContent { get; set; } = "";
    public string Newline { get; set; } = "\r\n";
    public string? PreviousTag { get; set; }
    public List<string> ReferenceCommits { get; set; } = new();
    public string? ExistingVersionSection { get; set; }
}

public sealed class ChangelogService
{
    private static readonly Regex VersionToken = new(
        @"[vV]?\d+\.\d+\.\d+(?:[\s._-]*(?:beta|rc)[\s._-]*\d+)?",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    public async Task<ChangelogDraft> PrepareAsync(ProjectRecord project, ProjectPolicy policy, ReleaseVersion version, CancellationToken cancellationToken = default)
    {
        var target = ResolveTargetPath(project, policy);
        if (target is null)
            throw new InvalidOperationException("未配置 CHANGELOG 路径，且项目根/仓库根下没有 CHANGELOG.md；请在发布策略中明确指定。");

        var exists = File.Exists(target);
        var bom = false;
        var original = "";
        if (exists)
        {
            var first = new byte[3];
            await using var stream = new FileStream(target, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var read = await stream.ReadAsync(first.AsMemory(0, 3), cancellationToken).ConfigureAwait(false);
            bom = read == 3 && first[0] == 0xEF && first[1] == 0xBB && first[2] == 0xBF;
            var bytes = await File.ReadAllBytesAsync(target, cancellationToken).ConfigureAwait(false);
            try
            {
                original = new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes, bom ? 3 : 0, bytes.Length - (bom ? 3 : 0));
            }
            catch (DecoderFallbackException)
            {
                throw new InvalidOperationException("目标 CHANGELOG 不是有效的 UTF-8，ReleaseDeck 不会改写它。请先转为 UTF-8 再重试。");
            }
        }
        var newline = original.Contains("\r\n", StringComparison.Ordinal) || !exists ? "\r\n" : "\n";
        var draft = new ChangelogDraft
        {
            TargetPath = target,
            FileExists = exists,
            HasBom = bom,
            OriginalContent = original,
            Newline = newline,
        };

        var existingSection = ExtractVersionSection(original, version);
        if (existingSection is not null)
        {
            draft.AlreadyHasVersion = true;
            draft.ExistingVersionSection = existingSection;
            draft.NewSection = existingSection;
            draft.ProposedContent = original;
            return draft;
        }

        var heading = BuildHeading(policy, project, version);
        var defaultBody = new[]
        {
            "- 请把本行替换为本次版本的主要变更（ReleaseDeck 只生成草稿，写入前由你确认）。",
        };
        draft.NewSection = string.Join("\n", new[] { heading, "" }.Concat(defaultBody)).TrimEnd();

        // Reference commits only; they are shown separately and are not silently copied into release notes.
        if (project.RepositoryRoot is not null)
        {
            var previous = project.LocalReleaseVersions.Where(v => v.CompareTo(version) < 0)
                .OrderByDescending(v => v).FirstOrDefault();
            if (previous is not null)
            {
                var previousTag = policy.TagTemplate.Replace("{version}", previous.ToString(), StringComparison.OrdinalIgnoreCase);
                if (await ReadOnlyGit.HasTagAsync(project.RepositoryRoot, previousTag, cancellationToken).ConfigureAwait(false))
                {
                    draft.PreviousTag = previousTag;
                    draft.ReferenceCommits = (await ReadOnlyGit.GetRecentCommitSubjectsAsync(project.RepositoryRoot, previousTag + "..HEAD", 20, cancellationToken).ConfigureAwait(false)).ToList();
                }
            }
            if (draft.PreviousTag is null)
                draft.ReferenceCommits = (await ReadOnlyGit.GetRecentCommitSubjectsAsync(project.RepositoryRoot, null, 20, cancellationToken).ConfigureAwait(false)).ToList();
        }
        draft.ProposedContent = ComposeProposed(draft, draft.NewSection, version);
        return draft;
    }

    public static string ComposeProposed(ChangelogDraft draft, string editedSection, ReleaseVersion version)
    {
        if (draft.AlreadyHasVersion) return draft.OriginalContent;
        var section = (editedSection ?? "").Trim();
        if (section.Length == 0)
            throw new InvalidOperationException("更新日志内容为空；不能写入。");
        if (!VersionToken.IsMatch(section))
            throw new InvalidOperationException($"更新日志必须保留包含 {version} 的版本标题。");
        var nl = draft.Newline;
        section = section.Replace("\r\n", "\n").Replace("\r", "\n").Replace("\n", nl).TrimEnd('\r', '\n');
        var original = draft.OriginalContent;
        if (original.Length == 0)
            return section + nl;

        var index = FindInsertionIndex(original);
        var before = original[..index].TrimEnd('\r', '\n');
        var after = original[index..].TrimStart('\r', '\n');
        var sb = new StringBuilder();
        if (before.Length > 0)
            sb.Append(before).Append(nl).Append(nl);
        sb.Append(section);
        if (after.Length > 0)
            sb.Append(nl).Append(nl).Append(after.TrimEnd('\r', '\n'));
        sb.Append(nl);
        return sb.ToString();
    }

    public async Task WriteAsync(
        ChangelogDraft draft,
        string editedSection,
        ReleaseVersion version,
        string runDirectory,
        CancellationToken cancellationToken = default)
    {
        if (draft.AlreadyHasVersion)
            return;
        var proposed = ComposeProposed(draft, editedSection, version);

        var exists = File.Exists(draft.TargetPath);
        if (exists != draft.FileExists)
            throw new IOException("CHANGELOG 在预览后发生了创建/删除，已停止写入。");
        if (exists)
        {
            string current;
            try
            {
                var bytes = await File.ReadAllBytesAsync(draft.TargetPath, cancellationToken).ConfigureAwait(false);
                current = new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes, draft.HasBom ? 3 : 0, bytes.Length - (draft.HasBom ? 3 : 0));
            }
            catch (DecoderFallbackException)
            {
                throw new IOException("CHANGELOG 在预览后变成非 UTF-8 内容，已停止写入。");
            }
            if (!string.Equals(current, draft.OriginalContent, StringComparison.Ordinal))
                throw new IOException("CHANGELOG 在预览后被其他程序修改，已停止写入。请重新生成预览。");
            Directory.CreateDirectory(runDirectory);
            await File.WriteAllTextAsync(Path.Combine(runDirectory, "changelog.before.md"), current, new UTF8Encoding(draft.HasBom), cancellationToken).ConfigureAwait(false);
        }

        var encoding = new UTF8Encoding(draft.HasBom);
        Directory.CreateDirectory(Path.GetDirectoryName(draft.TargetPath)!);
        AtomicFile.WriteAllText(draft.TargetPath, proposed, encoding);
    }

    public static string? ResolveTargetPath(ProjectRecord project, ProjectPolicy policy)
    {
        var root = project.ProjectRoot;
        var repoRoot = project.RepositoryRoot ?? root;
        string? candidate = null;
        if (!string.IsNullOrWhiteSpace(policy.ChangelogPath))
        {
            var expanded = policy.ChangelogPath!.Trim();
            if (expanded.Contains('{'))
            {
                // Only allow the documented placeholders; ExpandText throws on unknown ones.
                var probeVersion = project.Version.Adopted ?? new ReleaseVersion(0, 0, 0);
                expanded = CommandTemplateEngine.ExpandText(expanded, project, probeVersion);
            }
            candidate = Path.IsPathRooted(expanded) ? expanded : Path.Combine(root, expanded);
            candidate = PathUtil.NormalizeFile(candidate);
            if (!PathUtil.IsInsideDirectory(candidate, root) && !PathUtil.IsInsideDirectory(candidate, repoRoot))
                throw new InvalidOperationException("CHANGELOG 路径必须位于项目根或仓库根内。");
        }
        else
        {
            var a = Path.Combine(root, "CHANGELOG.md");
            var b = Path.Combine(repoRoot, "CHANGELOG.md");
            if (File.Exists(a)) candidate = a;
            else if (File.Exists(b)) candidate = b;
        }
        return candidate;
    }

    public static string? ExtractVersionSection(string changelog, ReleaseVersion version)
    {
        var lines = changelog.Replace("\r\n", "\n").Replace("\r", "\n").Split('\n');
        var start = -1;
        var startLevel = 0;
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            var trimmed = line.TrimStart();
            var hashes = trimmed.TakeWhile(c => c == '#').Count();
            if (hashes < 1 || hashes > 4) continue;
            var title = trimmed[hashes..].Trim();
            var token = VersionToken.Match(title);
            if (!token.Success || !ReleaseVersion.TryParse(token.Value, out var parsed)) continue;
            if (start < 0)
            {
                if (!parsed.Equals(version)) continue;
                start = i;
                startLevel = hashes;
            }
            else if (hashes <= startLevel)
            {
                return string.Join("\n", lines[start..i]).TrimEnd();
            }
        }
        return start >= 0 ? string.Join("\n", lines[start..]).TrimEnd() : null;
    }

    private static string BuildHeading(ProjectPolicy policy, ProjectRecord project, ReleaseVersion version)
    {
        var template = string.IsNullOrWhiteSpace(policy.ChangelogHeadingTemplate)
            ? "## {version} · {date}"
            : policy.ChangelogHeadingTemplate;
        return CommandTemplateEngine.ExpandText(template, project, version);
    }

    private static int FindInsertionIndex(string original)
    {
        var nl = original.Contains("\r\n", StringComparison.Ordinal) ? 2 : 1;
        var index = 0;
        // YAML front matter: skip it as a block.
        if (original.StartsWith("---", StringComparison.Ordinal))
        {
            var firstEnd = FindLineEnd(original, 0, nl);
            if (firstEnd >= 0 && original[firstEnd..].StartsWith(new string('\n', nl) + "---", StringComparison.Ordinal))
            {
                var second = original.IndexOf("\n---", firstEnd, StringComparison.Ordinal);
                if (second >= 0)
                    return SkipBlankLines(original, FindLineEnd(original, second + 1, nl) + nl);
            }
        }
        var lineEnd = FindLineEnd(original, 0, nl);
        if (lineEnd < 0) return 0;
        var firstLine = original[..lineEnd].TrimStart('\uFEFF');
        if (!firstLine.TrimStart().StartsWith("# ", StringComparison.Ordinal))
            return 0;
        index = lineEnd + nl;
        return SkipBlankLines(original, index);
    }

    private static int FindLineEnd(string text, int start, int newlineLength)
    {
        if (start >= text.Length) return -1;
        var index = text.IndexOf('\n', start);
        return index < 0 ? text.Length : index - (newlineLength == 2 && index > 0 && text[index - 1] == '\r' ? 1 : 0);
    }

    private static int SkipBlankLines(string text, int index)
    {
        while (index < text.Length)
        {
            var end = index;
            while (end < text.Length && (text[end] == ' ' || text[end] == '\t' || text[end] == '\r')) end++;
            if (end < text.Length && text[end] == '\n')
            {
                index = end + 1;
                continue;
            }
            break;
        }
        return index;
    }
}
