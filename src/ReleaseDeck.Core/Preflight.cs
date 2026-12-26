using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace ReleaseDeck.Core;

public enum PreflightSeverity
{
    Pass,
    Info,
    Warning,
    Error,
}

public sealed class PreflightFinding
{
    public PreflightSeverity Severity { get; set; }
    public string Code { get; set; } = "";
    public string Title { get; set; } = "";
    public string Detail { get; set; } = "";
    public string? RelativePath { get; set; }
    public int? Line { get; set; }
    public string? Rule { get; set; }
}

public sealed class PreflightReport
{
    public string ProjectId { get; set; } = "";
    public string ProjectName { get; set; } = "";
    public DateTimeOffset GeneratedAtUtc { get; set; }
    public ReleaseVersion? Version { get; set; }
    public List<PreflightFinding> Findings { get; set; } = new();

    public int ErrorCount => Findings.Count(f => f.Severity == PreflightSeverity.Error);
    public int WarningCount => Findings.Count(f => f.Severity == PreflightSeverity.Warning);
    public int PassCount => Findings.Count(f => f.Severity == PreflightSeverity.Pass);
}

public sealed class PreflightService
{
    public Task<PreflightReport> RunAsync(ProjectRecord project, AppConfig config, CancellationToken cancellationToken = default)
        => Task.Run(() => Run(project, config, cancellationToken), cancellationToken);

    public PreflightReport Run(ProjectRecord project, AppConfig config, CancellationToken cancellationToken = default)
    {
        var policyFound = config.TryFindPolicy(project.ProjectRoot, out var policy);
        if (!policyFound) policy = new ProjectPolicy();
        var report = new PreflightReport
        {
            ProjectId = project.Id,
            ProjectName = project.Name,
            Version = project.Version.Adopted,
            GeneratedAtUtc = DateTimeOffset.UtcNow,
        };
        var findings = report.Findings;
        var adopted = project.Version.Adopted;

        CheckVersion(project, findings);
        CheckGit(project, findings);
        CheckPolicyReadiness(project, policy, findings);
        CheckReleases(project, findings);
        CheckReleasePrivacy(project, findings);

        var secretScanner = new SecretScanner();
        var secretFindings = secretScanner.Scan(project.ProjectRoot, cancellationToken);
        foreach (var secret in secretFindings)
        {
            findings.Add(new PreflightFinding
            {
                Severity = PreflightSeverity.Error,
                Code = secret.FromFileName ? "PF_SECRET_FILENAME" : "PF_SECRET_CONTENT",
                Title = secret.FromFileName ? "疑似密钥文件（仅按文件名命中，未打开）" : "疑似密钥内容",
                Detail = secret.FromFileName
                    ? "未打开、未读取该文件内容；请人工确认并移出发布范围或加入忽略策略。"
                    : "命中内容规则；为避免泄露，此处不记录命中文本或整行。",
                RelativePath = secret.RelativePath,
                Line = secret.Line,
                Rule = secret.Rule,
            });
        }

        // Stable order: errors, warnings, informational, passes; within group keep discovery order.
        report.Findings = findings.OrderBy(f => f.Severity switch
        {
            PreflightSeverity.Error => 0,
            PreflightSeverity.Warning => 1,
            PreflightSeverity.Info => 2,
            _ => 3,
        }).ToList();
        return report;
    }

    private static void CheckVersion(ProjectRecord project, List<PreflightFinding> findings)
    {
        var decision = project.Version;
        var adopted = decision.Adopted;
        if (adopted is null)
        {
            findings.Add(new PreflightFinding
            {
                Severity = PreflightSeverity.Error,
                Code = "PF_VERSION_UNDETERMINED",
                Title = "当前版本无法确定",
                Detail = decision.Summary + "；请先让清单/CHANGELOG/README 的版本一致，或配置项目策略。",
            });
            return;
        }
        if (decision.Confidence == VersionConfidence.Low)
        {
            findings.Add(new PreflightFinding
            {
                Severity = PreflightSeverity.Warning,
                Code = "PF_VERSION_INFERRED",
                Title = "版本仅由文档或目录推断",
                Detail = $"采用 {adopted}，但没有构建清单印证；发布前应补齐清单版本。",
            });
        }
        else if (decision.Confidence == VersionConfidence.Medium)
        {
            findings.Add(new PreflightFinding
            {
                Severity = PreflightSeverity.Warning,
                Code = "PF_VERSION_SINGLE_SOURCE",
                Title = "版本只有单一主要来源",
                Detail = $"采用 {adopted}，尚无 CHANGELOG 或发布目录等第二类证据印证。",
            });
        }

        var conflicts = decision.Evidence
            .Where(e => e.IsPrimary && e.Version is not null && !e.AgreesWithAdopted && e.Kind != EvidenceKind.ReleaseDirectory)
            .ToList();
        if (conflicts.Count > 0)
        {
            var buildConflicts = conflicts.Where(e => e.Kind == EvidenceKind.BuildMetadata).ToList();
            var docConflicts = conflicts.Where(e => e.Kind is EvidenceKind.Readme or EvidenceKind.Changelog).ToList();
            var isBlocking = buildConflicts.Count > 0;
            var items = conflicts.Take(6).Select(e =>
            {
                var file = e.FilePath is null ? e.Label : Path.GetFileName(e.FilePath);
                return $"{e.Label} = {e.Version}{(e.Line is int l ? $"（{file}:{l}）" : "")}";
            });
            var suffix = conflicts.Count > 6 ? $"；另有 {conflicts.Count - 6} 处" : "";
            findings.Add(new PreflightFinding
            {
                Severity = isBlocking ? PreflightSeverity.Error : PreflightSeverity.Warning,
                Code = "PF_VERSION_CONFLICT",
                Title = isBlocking
                    ? $"版本号不一致：采用 {adopted}，另有 {buildConflicts.Count} 处清单证据不同"
                    : $"文档版本落后：采用 {adopted}，另有 {docConflicts.Count} 处文档证据不同",
                Detail = string.Join("；", items) + suffix + (isBlocking
                    ? "。不会自动修改，请先统一构建/包清单中的版本后再发布。"
                    : "。不会自动修改：发布向导的“更新日志”步骤会先展示草稿与写入差异，确认后才会写 CHANGELOG；README 需要你手动同步。"),
            });
        }
        else if (decision.Confidence is VersionConfidence.High or VersionConfidence.Medium)
        {
            findings.Add(new PreflightFinding
            {
                Severity = PreflightSeverity.Pass,
                Code = "PF_VERSION_OK",
                Title = $"版本证据一致：{adopted}",
                Detail = decision.Summary,
            });
        }

        var notes = decision.Notes.Where(n => n.Contains("README", StringComparison.Ordinal)).ToList();
        if (conflicts.Any(e => e.Kind == EvidenceKind.Readme) && notes.Count > 0)
        {
            findings.Add(new PreflightFinding
            {
                Severity = PreflightSeverity.Warning,
                Code = "PF_README_STALE",
                Title = "README 的版本文字落后于采用值",
                Detail = notes[0],
            });
        }
    }

    private static void CheckGit(ProjectRecord project, List<PreflightFinding> findings)
    {
        if (project.RepositoryRoot is null)
        {
            findings.Add(new PreflightFinding
            {
                Severity = PreflightSeverity.Info,
                Code = "PF_GIT_NONE",
                Title = "未检测到 Git 仓库",
                Detail = "无法判断未提交改动与最近提交；若项目应受版本控制，请检查工作区结构。",
            });
            return;
        }
        if (project.GitDirty is null)
        {
            findings.Add(new PreflightFinding
            {
                Severity = PreflightSeverity.Warning,
                Code = "PF_GIT_UNAVAILABLE",
                Title = "Git 状态不可用",
                Detail = project.GitError ?? "git status 未返回可用结果。",
            });
            return;
        }
        if (project.GitDirty == true)
        {
            findings.Add(new PreflightFinding
            {
                Severity = PreflightSeverity.Warning,
                Code = "PF_GIT_DIRTY",
                Title = $"有未提交改动（{project.GitChangedCount} 项）",
                Detail = "本地构建可继续；正式版上传 GitHub 前必须让工作区干净，防止产物与源码提交不对应。",
                RelativePath = project.RepositoryRoot,
            });
        }
        else
        {
            findings.Add(new PreflightFinding
            {
                Severity = PreflightSeverity.Pass,
                Code = "PF_GIT_CLEAN",
                Title = "Git 工作区干净",
                Detail = project.GitHeadCommit is { Length: >= 7 } hash ? $"HEAD {hash[..7]}" : "没有未提交改动。",
            });
        }
    }

    private static void CheckPolicyReadiness(ProjectRecord project, ProjectPolicy policy, List<PreflightFinding> findings)
    {
        if (!project.HasPolicy)
        {
            findings.Add(new PreflightFinding
            {
                Severity = PreflightSeverity.Warning,
                Code = "PF_POLICY_MISSING",
                Title = "尚未配置发布设置",
                Detail = "需要配置发布时要用的 GitHub 仓库和上传哪些文件；上传范围默认是版本目录里的全部产物。ReleaseDeck 不构建、也不删除本地文件。",
            });
        }
        if (!policy.TagTemplate.Contains("{version}", StringComparison.Ordinal))
        {
            findings.Add(new PreflightFinding
            {
                Severity = PreflightSeverity.Error,
                Code = "PF_TAG_TEMPLATE_INVALID",
                Title = "tag 模板缺少 {version}",
                Detail = $"当前模板：{policy.TagTemplate}。每个版本必须有独立的 tag 模板。",
            });
        }
        if (project.GitHubRepository is null)
        {
            findings.Add(new PreflightFinding
            {
                Severity = PreflightSeverity.Warning,
                Code = "PF_REPO_UNKNOWN",
                Title = "未识别 GitHub 仓库",
                Detail = "git origin 不是可识别的 GitHub 地址；可在发布策略中填写 owner/name，或保持仅本地发布。",
            });
        }
        if (project.Version.Adopted is { IsPrerelease: true })
        {
            findings.Add(new PreflightFinding
            {
                Severity = PreflightSeverity.Info,
                Code = "PF_PRERELEASE_LOCAL_ONLY",
                Title = "Beta / RC：按规则只走本地",
                Detail = "发布向导会跳过 GitHub Release 与远端资产核对步骤，不会上传该版本。",
            });
        }
    }

    private static void CheckReleases(ProjectRecord project, List<PreflightFinding> findings)
    {
        var releaseRoot = PathUtil.NormalizeDirectory(Path.Combine(project.ProjectRoot, project.ReleaseFolder));
        if (!Directory.Exists(releaseRoot))
        {
            findings.Add(new PreflightFinding
            {
                Severity = PreflightSeverity.Info,
                Code = "PF_RELEASES_NONE",
                Title = "releases 目录尚不存在",
                Detail = "当前项目还没有本地发布目录。",
                RelativePath = PathUtil.RelativePath(project.ProjectRoot, releaseRoot),
            });
            return;
        }

        var dirs = new List<(string Path, ReleaseVersion Version)>();
        try
        {
            foreach (var dir in Directory.GetDirectories(releaseRoot))
            {
                try
                {
                    if ((File.GetAttributes(dir) & FileAttributes.ReparsePoint) != 0) continue;
                    if (ReleaseVersion.TryParse(Path.GetFileName(dir), out var version))
                        dirs.Add((dir, version));
                }
                catch { }
            }
        }
        catch (Exception ex)
        {
            findings.Add(new PreflightFinding
            {
                Severity = PreflightSeverity.Warning,
                Code = "PF_RELEASES_UNREADABLE",
                Title = "无法读取 releases 目录",
                Detail = ex.Message,
            });
            return;
        }

        if (dirs.Count == 0)
        {
            findings.Add(new PreflightFinding
            {
                Severity = PreflightSeverity.Info,
                Code = "PF_RELEASES_EMPTY",
                Title = "releases 下没有可识别的版本目录",
                Detail = "版本目录必须命名为 x.y.z、x.y.zbetaN 或 x.y.zrcN。",
            });
            return;
        }

        var archiveCount = 0;
        foreach (var (dir, _) in dirs)
        {
            foreach (var file in SafeFileWalker.EnumerateFiles(dir, 64, new HashSet<string>(StringComparer.OrdinalIgnoreCase)))
            {
                if (LooksLikeArchiveOrInstaller(file)) archiveCount++;
            }
        }
        if (archiveCount > 0)
        {
            findings.Add(new PreflightFinding
            {
                Severity = PreflightSeverity.Info,
                Code = "PF_RELEASE_ARCHIVES",
                Title = $"releases 中有 {archiveCount} 个安装包或压缩包",
                Detail = "ReleaseDeck 不会修改或删除本地文件；如需本地只留最小产物，请自行整理。",
                RelativePath = project.ReleaseFolder,
            });
        }
    }

    private static void CheckReleasePrivacy(ProjectRecord project, List<PreflightFinding> findings)
    {
        var releaseRoot = PathUtil.NormalizeDirectory(Path.Combine(project.ProjectRoot, project.ReleaseFolder));
        if (!Directory.Exists(releaseRoot)) return;
        var flaggedDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var flaggedFiles = 0;
        foreach (var file in SafeFileWalker.EnumerateFiles(releaseRoot, 64, new HashSet<string>(StringComparer.OrdinalIgnoreCase)))
        {
            var relativeToRoot = PathUtil.RelativePath(releaseRoot, file);
            var segments = relativeToRoot.Split('/');
            var protectedIndex = Array.FindIndex(segments, s => IsProtectedDirectoryName(s));
            if (protectedIndex >= 0)
            {
                var protectedRelative = string.Join('/', segments.Take(protectedIndex + 1));
                if (flaggedDirs.Add(protectedRelative))
                {
                    findings.Add(new PreflightFinding
                    {
                        Severity = PreflightSeverity.Error,
                        Code = "PF_RELEASE_SECRET_DIR",
                        Title = "发布目录内发现敏感目录（仅按路径，未打开内容）",
                        Detail = "疑似密钥/凭据目录，规则禁止把密钥与个人数据放入发布目录或上传；请人工移出后再继续。",
                        RelativePath = Path.Combine(project.ReleaseFolder, protectedRelative).Replace('\\', '/'),
                        Rule = "sensitive-directory-name",
                    });
                }
                continue;
            }
            if (IsReleaseSensitiveFile(relativeToRoot))
            {
                flaggedFiles++;
                findings.Add(new PreflightFinding
                {
                    Severity = PreflightSeverity.Error,
                    Code = "PF_RELEASE_PERSONAL_DATA",
                    Title = "发布目录内疑似个人配置、数据库或密钥文件",
                    Detail = "只按文件名与路径判定，未读取内容；通用规则严禁把配置、账号、密钥、数据库存入发布目录或上传。",
                    RelativePath = PathUtil.RelativePath(project.ProjectRoot, file),
                    Rule = "release-personal-data-name",
                });
            }
        }
        if (flaggedFiles == 0 && flaggedDirs.Count == 0)
        {
            findings.Add(new PreflightFinding
            {
                Severity = PreflightSeverity.Pass,
                Code = "PF_RELEASE_PRIVACY_OK",
                Title = "发布目录未发现明显的个人数据文件名",
                Detail = "按文件名/扩展名检查了配置、数据库、密钥与敏感目录；不保证二进制内容中绝无敏感数据。",
            });
        }
    }

    private static bool IsProtectedDirectoryName(string name) =>
        name.Equals(".secrets", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("secrets", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("keystore", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("keystores", StringComparison.OrdinalIgnoreCase);

    public static bool IsReleaseSensitiveFile(string relativePath)
    {
        var file = Path.GetFileName(relativePath);
        var lower = file.ToLowerInvariant();
        var ext = Path.GetExtension(lower);
        if (ext is ".db" or ".sqlite" or ".sqlite3" or ".kdbx" or ".pem" or ".key" or ".pfx" or ".p12" or ".jks" or ".keystore")
            return true;
        if (lower == ".env" || (lower.StartsWith(".env.", StringComparison.Ordinal) && !lower.EndsWith(".example", StringComparison.Ordinal) && !lower.EndsWith(".sample", StringComparison.Ordinal)))
            return true;
        if (lower is "settings.json" or "credentials.json" or "secrets.json" or "cookies.json" or "appsettings.json" or "appsettings.production.json")
            return true;
        return relativePath.Replace('\\', '/').Contains("/data/", StringComparison.OrdinalIgnoreCase) &&
               ext is ".json" or ".db" or ".sqlite" or ".sqlite3" or ".csv";
    }

    private static bool LooksLikeArchiveOrInstaller(string file)
    {
        var name = Path.GetFileName(file).ToLowerInvariant();
        var ext = Path.GetExtension(name);
        if (ext is ".zip" or ".7z" or ".rar" or ".tar" or ".gz" or ".tgz" or ".bz2" or ".xz" or ".msi" or ".msix" or ".msixbundle" or ".appx" or ".appxbundle" or ".dmg" or ".pkg" or ".deb" or ".rpm" or ".xpi" or ".apk" or ".aab")
            return true;
        return ext == ".exe" && (name.Contains("installer", StringComparison.Ordinal) || name.Contains("setup", StringComparison.Ordinal));
    }
}

public sealed record SecretFinding(string RelativePath, int? Line, string Rule, bool FromFileName);

public sealed class SecretScanner
{
    private static readonly Regex[] Patterns =
    {
        new(@"(?<![A-Za-z0-9])sk-[A-Za-z0-9_-]{16,}", RegexOptions.CultureInvariant | RegexOptions.Compiled),
        new(@"(?<![A-Za-z0-9])(?:gh[pousr]_[A-Za-z0-9]{20,}|github_pat_[A-Za-z0-9_]{30,})", RegexOptions.CultureInvariant | RegexOptions.Compiled),
        new(@"(?<![A-Z0-9])AKIA[0-9A-Z]{16}(?![A-Z0-9])", RegexOptions.CultureInvariant | RegexOptions.Compiled),
        new(@"AIza[0-9A-Za-z_-]{30,}", RegexOptions.CultureInvariant | RegexOptions.Compiled),
        new(@"xox[baprs]-[A-Za-z0-9-]{12,}", RegexOptions.CultureInvariant | RegexOptions.Compiled),
        new(@"-----BEGIN [A-Z0-9 ]*PRIVATE KEY-----", RegexOptions.CultureInvariant | RegexOptions.Compiled),
        new(@"(?i)\b(?:api[_-]?key|apikey|client[_-]?secret|secret|access[_-]?token|auth[_-]?token|password|passwd)\b\s*[:=]\s*[""'](?<value>[^""'\s]{12,})[""']", RegexOptions.CultureInvariant | RegexOptions.Compiled),
    };

    private static readonly string[] RuleNames =
    {
        "sk-prefix", "github-token", "aws-access-key-id", "google-api-key", "slack-token",
        "private-key-pem-header", "generic-credential-assignment",
    };

    private static readonly HashSet<string> TextExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".md", ".markdown", ".json", ".jsonc", ".yaml", ".yml", ".toml", ".ini", ".cfg", ".conf", ".config",
        ".xml", ".props", ".targets", ".csproj", ".sln", ".slnx", ".env", ".properties", ".cs", ".js", ".mjs", ".cjs",
        ".ts", ".tsx", ".jsx", ".py", ".java", ".kt", ".kts", ".go", ".rs", ".php", ".rb", ".sh", ".ps1", ".psm1", ".bat",
        ".cmd", ".html", ".htm", ".css", ".scss", ".sql", ".gradle", ".npmrc", ".pypirc", ".gitconfig",
    };

    private static readonly HashSet<string> DataTextExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".json", ".jsonc", ".yaml", ".yml", ".toml", ".ini", ".cfg", ".conf", ".config", ".xml", ".env",
        ".properties", ".ps1", ".cmd", ".bat", ".sh",
    };

    public List<SecretFinding> Scan(string projectRoot, CancellationToken cancellationToken = default)
    {
        var results = new List<SecretFinding>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        const int maxResults = 400;
        var stop = false;

        void Add(string relative, int? line, string rule, bool fromFileName)
        {
            if (stop) return;
            var key = relative + "|" + line + "|" + rule;
            if (!seen.Add(key)) return;
            results.Add(new SecretFinding(relative, line, rule, fromFileName));
            if (results.Count >= maxResults) stop = true;
        }

        foreach (var file in SafeFileWalker.EnumerateFiles(projectRoot, 24))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (stop) break;
            var relative = PathUtil.RelativePath(projectRoot, file);
            var segments = relative.Split('/');
            var protectedIndex = Array.FindIndex(segments, s =>
                s.Equals(".secrets", StringComparison.OrdinalIgnoreCase) ||
                s.Equals("secrets", StringComparison.OrdinalIgnoreCase) ||
                s.Equals("keystore", StringComparison.OrdinalIgnoreCase) ||
                s.Equals("keystores", StringComparison.OrdinalIgnoreCase));
            if (protectedIndex >= 0)
            {
                var dir = string.Join('/', segments.Take(protectedIndex + 1));
                if (seenDirs.Add(dir))
                    Add(dir, null, "sensitive-directory-name", true);
                continue;
            }

            var fileName = Path.GetFileName(file);
            if (IsSecretFileName(fileName))
            {
                Add(relative, null, "sensitive-filename", true);
                continue; // never open a file that is itself a suspected key container
            }

            var ext = Path.GetExtension(fileName);
            if (!TextExtensions.Contains(ext) && !IsTextLikeFileName(fileName)) continue;
            long length;
            try { length = new FileInfo(file).Length; }
            catch { continue; }
            if (length <= 0 || length > 2_000_000) continue;

            try
            {
                using var reader = new StreamReader(file, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
                var lineNumber = 0;
                var perFile = 0;
                while (reader.ReadLine() is { } line)
                {
                    lineNumber++;
                    cancellationToken.ThrowIfCancellationRequested();
                    if (lineNumber > 60_000) break;
                    if (line.Length == 0) continue;
                    if (line.Length > 8000) line = line[..8000];
                    if (line.IndexOf('\0') >= 0) break;
                    for (var i = 0; i < Patterns.Length; i++)
                    {
                        var match = Patterns[i].Match(line);
                        if (!match.Success) continue;
                        if (i == 6 && !LooksLikeRealCredential(match.Groups["value"].Value)) continue;
                        Add(relative, lineNumber, RuleNames[i], false);
                        perFile++;
                        if (perFile >= 20) break;
                    }
                    if (perFile >= 20) break;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Unreadable source files are ignored; a failed secret read must never echo content into logs.
            }
        }
        return results;
    }

    private static bool IsSecretFileName(string fileName)
    {
        var lower = fileName.ToLowerInvariant();
        var ext = Path.GetExtension(lower);
        if (ext is ".pem" or ".key" or ".pfx" or ".p12" or ".keystore" or ".jks" or ".kdbx" or ".ppk")
            return true;
        if (lower == ".env" || lower.StartsWith(".env.", StringComparison.Ordinal))
        {
            if (lower.EndsWith(".example", StringComparison.Ordinal) || lower.EndsWith(".sample", StringComparison.Ordinal) || lower.EndsWith(".template", StringComparison.Ordinal))
                return false;
            return true;
        }
        if (lower is "id_rsa" or "id_dsa" or "id_ecdsa" or "id_ed25519" ||
            lower.StartsWith("id_rsa.", StringComparison.Ordinal) || lower.StartsWith("id_ed25519.", StringComparison.Ordinal))
            return true;
        var dataLike = DataTextExtensions.Contains(ext);
        if (!dataLike) return false;
        if (lower.Contains("apikey", StringComparison.Ordinal) || lower.Contains("api_key", StringComparison.Ordinal) ||
            lower.Contains("api-key", StringComparison.Ordinal) || lower.Contains("api key", StringComparison.Ordinal))
            return true;
        if (lower.Contains("credential", StringComparison.Ordinal) || lower.Contains("secret", StringComparison.Ordinal) ||
            lower.Contains("password", StringComparison.Ordinal) || lower.Contains("token", StringComparison.Ordinal))
        {
            if (lower.EndsWith(".example", StringComparison.Ordinal) || lower.EndsWith(".sample", StringComparison.Ordinal) ||
                lower.EndsWith(".template", StringComparison.Ordinal))
                return false;
            return true;
        }
        return lower is "credentials.json" or "secrets.json" or "secrets.txt" or "credentials.txt";
    }

    private static bool LooksLikeRealCredential(string value)
    {
        var lower = value.ToLowerInvariant();
        if (lower.Length < 12) return false;
        if (lower.Contains("process.env") || lower.Contains("os.environ") || lower.Contains("environment.getenvironmentvariable") ||
            lower.Contains("import.meta.env") || lower.Contains("system.getenv"))
            return false;
        foreach (var marker in new[] { "your_", "your-", "example", "placeholder", "replace_me", "replace-me", "changeme", "change_me", "dummy", "sample", "xxxxxxxx", "******" })
        {
            if (lower.Contains(marker, StringComparison.Ordinal)) return false;
        }
        if (value.Distinct().Count() <= 2) return false;
        if (value.StartsWith("${", StringComparison.Ordinal) || value.StartsWith("{{", StringComparison.Ordinal) || value.StartsWith("<", StringComparison.Ordinal))
            return false;
        return true;
    }

    private static bool IsTextLikeFileName(string fileName) =>
        fileName.Equals("Dockerfile", StringComparison.OrdinalIgnoreCase) ||
        fileName.Equals("Makefile", StringComparison.OrdinalIgnoreCase) ||
        fileName.Equals(".npmrc", StringComparison.OrdinalIgnoreCase) ||
        fileName.Equals("Directory.Build.props", StringComparison.OrdinalIgnoreCase);
}
