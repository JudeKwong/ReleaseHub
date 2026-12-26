using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace ReleaseDeck.Core;

public sealed class InspectionResult
{
    public string BrandName { get; set; } = "";
    public List<string> Technologies { get; } = new();
    public List<string> TechnologyEvidence { get; } = new();
    public List<VersionEvidence> Evidence { get; } = new();
    public VersionDecision Version { get; set; } = new();
    public List<ReleaseVersion> LocalReleaseVersions { get; } = new();
    public ReleaseVersion? LatestLocalRelease { get; set; }
    public ReleaseVersion? LatestLocalStable { get; set; }
    public DateTimeOffset? LatestLocalReleaseTimeUtc { get; set; }
    public string ReleaseFolderPath { get; set; } = "";
    public List<string> Notices { get; } = new();
}

public sealed class ProjectInspector
{
    private static readonly Regex VersionToken = new(
        @"[vV]?\d+\.\d+\.\d+(?:[\s._-]*(?:beta|rc)[\s._-]*\d+)?",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex ReadmeCurrent = new(
        @"(?:当前版本|目前版本|current\s+version)\s*[:：]?\s*(?:版本)?\s*[`*]*\s*(?<v>[vV]?\d+\.\d+\.\d+(?:[\s._-]*(?:beta|rc)[\s._-]*\d+)?)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex ReadmeVersion = new(
        @"(?:^|[\s>|（(])版本\s*[:：]?\s*[`*]*\s*(?<v>[vV]?\d+\.\d+\.\d+(?:[\s._-]*(?:beta|rc)[\s._-]*\d+)?)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex ReadmeLatest = new(
        @"(?:最新发布|最新版本|latest\s+release)\s*[:：]?\s*[`*]*\s*(?:releases[\\/])?\s*(?<v>[vV]?\d+\.\d+\.\d+(?:[\s._-]*(?:beta|rc)[\s._-]*\d+)?)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex GradleVersionName = new(
        @"versionName\s*(?:=|\s)\s*[""'](?<v>[^""']+)[""']",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly HashSet<string> BuildSkippedDirectories = new(SafeFileWalker.DefaultSkippedDirectories, StringComparer.OrdinalIgnoreCase)
    {
        ".github", ".gitlab", "tests", "test", "__tests__", ".idea", "macos", "tools", "samples", "demo",
    };

    public InspectionResult Inspect(string projectRoot, string? repositoryRoot, string directoryName, ProjectPolicy policy)
    {
        var result = new InspectionResult();
        var repoRoot = repositoryRoot ?? projectRoot;
        var releaseFolder = string.IsNullOrWhiteSpace(policy.ReleaseFolder) ? "releases" : policy.ReleaseFolder;
        var releasePath = PathUtil.NormalizeDirectory(Path.Combine(projectRoot, releaseFolder));
        result.ReleaseFolderPath = releasePath;

        var files = SafeFileWalker.EnumerateFiles(projectRoot, 5, BuildSkippedDirectories).ToList();
        if (!PathUtil.EqualsPath(projectRoot, repoRoot) && Directory.Exists(repoRoot))
        {
            files.AddRange(SafeFileWalker.EnumerateFiles(repoRoot, 2, BuildSkippedDirectories)
                .Where(f => Path.GetFileName(f).Equals("Directory.Build.props", StringComparison.OrdinalIgnoreCase)
                            || Path.GetFileName(f).Equals("CHANGELOG.md", StringComparison.OrdinalIgnoreCase)));
        }
        files = files.Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        var dotnetCandidates = new List<DotnetVersionEntry>();
        var parsedProjects = new List<ParsedDotnetFile>();
        var brandCandidates = new List<BrandCandidate>();
        var tech = new List<string>();
        var techEvidence = new List<string>();
        var solutionFiles = files.Where(f => f.EndsWith(".sln", StringComparison.OrdinalIgnoreCase)
                                             || f.EndsWith(".slnx", StringComparison.OrdinalIgnoreCase)).ToList();
        var projectFiles = files.Where(f => (f.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase)
                                             || f.EndsWith(".props", StringComparison.OrdinalIgnoreCase))
                                            && !IsOtherPlatformPath(f)).ToList();

        foreach (var file in projectFiles)
        {
            var name = Path.GetFileName(file);
            if (name.Contains("test", StringComparison.OrdinalIgnoreCase) || HasPathSegment(file, "tests") || HasPathSegment(file, "test"))
                continue;
            XDocument doc;
            try { doc = XDocument.Load(file, LoadOptions.SetLineInfo); }
            catch { continue; }
            var isProject = file.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase);
            var outputType = ValueOf(doc, "OutputType");
            var isExe = isProject && (outputType.Equals("WinExe", StringComparison.OrdinalIgnoreCase) || outputType.Equals("Exe", StringComparison.OrdinalIgnoreCase));
            var assemblyName = ValueOf(doc, "AssemblyName");
            var product = ValueOf(doc, "Product");
            if (assemblyName.Equals("Tests", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".Tests.csproj", StringComparison.OrdinalIgnoreCase))
                continue;
            parsedProjects.Add(new ParsedDotnetFile(file, isProject, isExe, assemblyName, product, doc));
        }

        var exeFiles = parsedProjects.Where(p => p.IsProject && p.IsExecutable).ToList();
        var propsRoots = parsedProjects.Where(p => !p.IsProject).ToList();
        foreach (var entry in exeFiles)
        {
            if (!string.IsNullOrWhiteSpace(entry.AssemblyName)) brandCandidates.Add(new BrandCandidate(entry.AssemblyName, true));
            if (!string.IsNullOrWhiteSpace(entry.Product)) brandCandidates.Add(new BrandCandidate(entry.Product, true));
        }
        foreach (var prop in propsRoots)
        {
            if (string.IsNullOrWhiteSpace(prop.Product)) continue;
            var dir = Path.GetDirectoryName(prop.File) ?? "";
            var appliesToExe = exeFiles.Count == 0 || PathUtil.EqualsPath(dir, projectRoot) || PathUtil.EqualsPath(dir, repoRoot) ||
                               exeFiles.Any(exe => PathUtil.IsInsideDirectory(exe.File, dir));
            if (appliesToExe)
                brandCandidates.Add(new BrandCandidate(prop.Product, false));
        }
        if (exeFiles.Count == 0)
        {
            foreach (var entry in parsedProjects.Where(p => p.IsProject).Take(2))
            {
                if (!string.IsNullOrWhiteSpace(entry.AssemblyName)) brandCandidates.Add(new BrandCandidate(entry.AssemblyName, false));
                if (!string.IsNullOrWhiteSpace(entry.Product)) brandCandidates.Add(new BrandCandidate(entry.Product, false));
            }
        }

        var versionFiles = (exeFiles.Count > 0 ? exeFiles.Cast<ParsedDotnetFile>().ToList() : parsedProjects.Where(p => p.IsProject).ToList());
        var applicableProps = propsRoots.Where(prop =>
        {
            var dir = Path.GetDirectoryName(prop.File) ?? "";
            return PathUtil.EqualsPath(dir, projectRoot) || PathUtil.EqualsPath(dir, repoRoot) ||
                   versionFiles.Any(exe => PathUtil.IsInsideDirectory(exe.File, dir));
        }).ToList();
        foreach (var entry in versionFiles.Concat(applicableProps))
        {
            foreach (var prop in new[] { "InformationalVersion", "Version", "VersionPrefix" })
            {
                var element = entry.Document.Descendants().FirstOrDefault(e => e.Name.LocalName.Equals(prop, StringComparison.OrdinalIgnoreCase));
                if (element is null) continue;
                var raw = element.Value.Trim();
                if (raw.Length == 0 || raw.Contains("$(", StringComparison.Ordinal) || raw.Contains("$([", StringComparison.Ordinal))
                    continue;
                if (!ReleaseVersion.TryParse(raw, out var parsed))
                    continue;
                var line = element is IXmlLineInfo info && info.HasLineInfo() ? info.LineNumber : (int?)null;
                dotnetCandidates.Add(new DotnetVersionEntry(prop, raw, parsed, entry.File, line));
            }
        }

        if (projectFiles.Count > 0 || solutionFiles.Count > 0)
        {
            AddTech(tech, techEvidence, ".NET", projectFiles.Count > 0 ? projectFiles[0] : solutionFiles[0]);
            var anyWpf = false;
            var anyWinUi = false;
            var anyAvalonia = false;
            foreach (var file in projectFiles)
            {
                string text;
                try { text = ReadTextCapped(file, 512 * 1024); } catch { continue; }
                if (text.Contains("<UseWPF>true</UseWPF>", StringComparison.OrdinalIgnoreCase) || text.Contains("UseWPF>true", StringComparison.OrdinalIgnoreCase))
                    anyWpf = true;
                if (text.Contains("Microsoft.WindowsAppSDK", StringComparison.OrdinalIgnoreCase) || text.Contains("UseWinUI", StringComparison.OrdinalIgnoreCase))
                    anyWinUi = true;
                if (text.Contains("Avalonia", StringComparison.OrdinalIgnoreCase))
                    anyAvalonia = true;
            }
            if (anyWinUi) AddTech(tech, techEvidence, "WinUI 3", files.FirstOrDefault(f => f.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase)) ?? projectRoot);
            else if (anyWpf) AddTech(tech, techEvidence, "WPF", files.FirstOrDefault(f => f.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase)) ?? projectRoot);
            if (anyAvalonia) AddTech(tech, techEvidence, "Avalonia", files.FirstOrDefault(f => f.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase)) ?? projectRoot);
        }

        if (dotnetCandidates.Count > 0)
        {
            var chosenProperty = new[] { "InformationalVersion", "Version", "VersionPrefix" }
                .FirstOrDefault(prop => dotnetCandidates.Any(c => c.Property.Equals(prop, StringComparison.OrdinalIgnoreCase)));
            foreach (var candidate in dotnetCandidates)
            {
                var primary = candidate.Property.Equals(chosenProperty, StringComparison.OrdinalIgnoreCase);
                var label = candidate.Property;
                result.Evidence.Add(new VersionEvidence
                {
                    Kind = EvidenceKind.BuildMetadata,
                    Label = ".NET " + label,
                    FilePath = candidate.File,
                    Line = candidate.Line,
                    RawVersion = candidate.Raw,
                    Version = candidate.Version,
                    IsPrimary = primary,
                    Detail = primary ? null : $"较低优先级（由 {chosenProperty} 覆盖）",
                });
            }
        }

        // package.json at the project root is product metadata; nested packages are usually site/tooling.
        var rootPackage = Path.Combine(projectRoot, "package.json");
        if (File.Exists(rootPackage))
        {
            try
            {
                using var stream = File.OpenRead(rootPackage);
                using var document = JsonDocument.Parse(stream);
                if (document.RootElement.TryGetProperty("version", out var versionElement) && versionElement.ValueKind == JsonValueKind.String)
                {
                    var raw = versionElement.GetString()?.Trim() ?? "";
                    if (!LooksLikeTemplate(raw) && ReleaseVersion.TryParse(raw, out var parsed))
                    {
                        result.Evidence.Add(new VersionEvidence
                        {
                            Kind = EvidenceKind.BuildMetadata,
                            Label = "package.json",
                            FilePath = rootPackage,
                            Line = FindPropertyLine(rootPackage, "version"),
                            RawVersion = raw,
                            Version = parsed,
                            IsPrimary = true,
                        });
                    }
                }
                AddTech(tech, techEvidence, "Node.js", rootPackage);
                var hasElectron = false;
                foreach (var section in new[] { "dependencies", "devDependencies" })
                {
                    if (document.RootElement.TryGetProperty(section, out var deps) && deps.ValueKind == JsonValueKind.Object &&
                        deps.TryGetProperty("electron", out _))
                        hasElectron = true;
                }
                if (hasElectron) AddTech(tech, techEvidence, "Electron", rootPackage);
                if (document.RootElement.TryGetProperty("name", out var nameElement) && nameElement.ValueKind == JsonValueKind.String)
                {
                    var packageName = nameElement.GetString();
                    if (!string.IsNullOrWhiteSpace(packageName))
                        brandCandidates.Add(new BrandCandidate(packageName, false));
                }
                if (document.RootElement.TryGetProperty("scripts", out var scripts) && scripts.ValueKind == JsonValueKind.Object &&
                    scripts.EnumerateObject().Any(p => p.Name.StartsWith("site:", StringComparison.OrdinalIgnoreCase)))
                {
                    AddTech(tech, techEvidence, "网站", rootPackage);
                }
            }
            catch { result.Notices.Add("package.json 无法解析，已跳过其中的版本与依赖信息。"); }
        }

        // Browser extension manifests can live at root or src/.
        var manifestFiles = files.Where(f => Path.GetFileName(f).Equals("manifest.json", StringComparison.OrdinalIgnoreCase)).Take(8).ToList();
        foreach (var file in manifestFiles)
        {
            try
            {
                using var document = JsonDocument.Parse(File.ReadAllText(file, Encoding.UTF8));
                if (!document.RootElement.TryGetProperty("manifest_version", out _)) continue;
                AddTech(tech, techEvidence, "浏览器扩展", file);
                if (document.RootElement.TryGetProperty("version", out var v) && v.ValueKind == JsonValueKind.String)
                {
                    var raw = v.GetString()?.Trim() ?? "";
                    if (!LooksLikeTemplate(raw) && ReleaseVersion.TryParse(raw, out var parsed))
                    {
                        result.Evidence.Add(new VersionEvidence
                        {
                            Kind = EvidenceKind.BuildMetadata,
                            Label = "扩展 manifest",
                            FilePath = file,
                            Line = FindPropertyLine(file, "version"),
                            RawVersion = raw,
                            Version = parsed,
                            IsPrimary = true,
                        });
                    }
                    else if (LooksLikeTemplate(raw))
                    {
                        result.Notices.Add($"扩展 manifest 的版本是模板占位符（{PathUtil.RelativePath(projectRoot, file)}），未作为版本证据。");
                    }
                }
                if (document.RootElement.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String)
                {
                    var name = n.GetString();
                    if (!string.IsNullOrWhiteSpace(name) && name.Length <= 48)
                        brandCandidates.Add(new BrandCandidate(name, false));
                }
            }
            catch { /* not a browser manifest we can read */ }
        }

        // Android manifest and Gradle versionName.
        var androidManifests = files.Where(f => Path.GetFileName(f).Equals("AndroidManifest.xml", StringComparison.OrdinalIgnoreCase)).Take(6).ToList();
        foreach (var file in androidManifests)
        {
            try
            {
                var doc = XDocument.Load(file, LoadOptions.SetLineInfo);
                XNamespace android = "http://schemas.android.com/apk/res/android";
                var manifest = doc.Root;
                var versionName = manifest?.Attribute(android + "versionName")?.Value
                                  ?? manifest?.Attributes().FirstOrDefault(a => a.Name.LocalName == "versionName")?.Value;
                if (!string.IsNullOrWhiteSpace(versionName) && ReleaseVersion.TryParse(versionName, out var parsed))
                {
                    var attr = manifest?.Attributes().FirstOrDefault(a => a.Name.LocalName == "versionName");
                    result.Evidence.Add(new VersionEvidence
                    {
                        Kind = EvidenceKind.BuildMetadata,
                        Label = "AndroidManifest versionName",
                        FilePath = file,
                        Line = attr is IXmlLineInfo li && li.HasLineInfo() ? li.LineNumber : null,
                        RawVersion = versionName.Trim(),
                        Version = parsed,
                        IsPrimary = true,
                    });
                }
                AddTech(tech, techEvidence, "Android", file);
            }
            catch { /* ignore malformed manifests */ }
        }
        var androidDir = Path.Combine(projectRoot, "android");
        if (Directory.Exists(androidDir) || androidManifests.Count > 0)
            AddTech(tech, techEvidence, "Android", Directory.Exists(androidDir) ? androidDir : androidManifests[0]);
        var gradleFiles = files.Where(f => Path.GetFileName(f).StartsWith("build.gradle", StringComparison.OrdinalIgnoreCase)).Take(8).ToList();
        foreach (var file in gradleFiles)
        {
            try
            {
                var lineNumber = 0;
                foreach (var line in File.ReadLines(file).Take(400))
                {
                    lineNumber++;
                    var match = GradleVersionName.Match(line);
                    if (!match.Success) continue;
                    var raw = match.Groups["v"].Value.Trim();
                    if (ReleaseVersion.TryParse(raw, out var parsed))
                    {
                        result.Evidence.Add(new VersionEvidence
                        {
                            Kind = EvidenceKind.BuildMetadata,
                            Label = "Gradle versionName",
                            FilePath = file,
                            Line = lineNumber,
                            RawVersion = raw,
                            Version = parsed,
                            IsPrimary = true,
                        });
                        break;
                    }
                }
            }
            catch { }
        }

        // README: only explicitly labelled version lines. Badges and historical prose are ignored.
        var readmes = new List<string>();
        foreach (var candidate in new[] { Path.Combine(projectRoot, "README.md"), Path.Combine(repoRoot, "README.md") })
        {
            if (File.Exists(candidate) && !readmes.Any(r => PathUtil.EqualsPath(r, candidate)))
                readmes.Add(candidate);
        }
        foreach (var readme in readmes)
        {
            var h1 = ExtractH1(readme);
            if (!string.IsNullOrWhiteSpace(h1)) brandCandidates.Add(new BrandCandidate(h1, false));
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var lineNumber = 0;
            foreach (var line in ReadLinesCapped(readme, 800, 900_000))
            {
                lineNumber++;
                if (line.Contains("shields.io", StringComparison.OrdinalIgnoreCase) ||
                    line.Contains("img.shields", StringComparison.OrdinalIgnoreCase) ||
                    line.Contains("badge", StringComparison.OrdinalIgnoreCase))
                    continue;

                var matches = new List<(string Prefix, Match Match)>();
                var current = ReadmeCurrent.Match(line);
                if (current.Success) matches.Add(("当前版本", current));
                if (!current.Success)
                {
                    var generic = ReadmeVersion.Match(line);
                    if (generic.Success) matches.Add(("版本", generic));
                }
                var latest = ReadmeLatest.Match(line);
                if (latest.Success) matches.Add(("最新发布", latest));

                foreach (var (prefix, match) in matches)
                {
                    var raw = match.Groups["v"].Value.Trim();
                    if (!ReleaseVersion.TryParse(raw, out var parsed)) continue;
                    var key = lineNumber + "|" + parsed;
                    if (!seen.Add(key)) continue;
                    result.Evidence.Add(new VersionEvidence
                    {
                        Kind = EvidenceKind.Readme,
                        Label = prefix,
                        FilePath = readme,
                        Line = lineNumber,
                        RawVersion = raw,
                        Version = parsed,
                        IsPrimary = true,
                    });
                }
            }
        }

        // CHANGELOG: first versioned heading only.
        var changelogs = new List<string>();
        foreach (var candidate in new[] { Path.Combine(projectRoot, "CHANGELOG.md"), Path.Combine(repoRoot, "CHANGELOG.md") })
        {
            if (File.Exists(candidate) && !changelogs.Any(c => PathUtil.EqualsPath(c, candidate)))
                changelogs.Add(candidate);
        }
        foreach (var changelog in changelogs)
        {
            var lineNumber = 0;
            foreach (var line in ReadLinesCapped(changelog, 160, 500_000))
            {
                lineNumber++;
                var trimmed = line.TrimStart();
                if (!trimmed.StartsWith("#", StringComparison.Ordinal)) continue;
                var heading = trimmed.TrimStart('#').Trim();
                var token = VersionToken.Match(heading);
                if (!token.Success || !ReleaseVersion.TryParse(token.Value, out var parsed)) continue;
                result.Evidence.Add(new VersionEvidence
                {
                    Kind = EvidenceKind.Changelog,
                    Label = "CHANGELOG 顶部标题",
                    FilePath = changelog,
                    Line = lineNumber,
                    RawVersion = token.Value,
                    Version = parsed,
                    IsPrimary = true,
                });
                break;
            }
        }

        // Release directories. Only the highest numbered directory is a candidate for "current".
        if (Directory.Exists(releasePath))
        {
            var dirs = new List<(string Path, ReleaseVersion Version)>();
            string[] children;
            try { children = Directory.GetDirectories(releasePath); }
            catch { children = Array.Empty<string>(); }
            foreach (var dir in children)
            {
                DirectoryInfo info;
                try
                {
                    info = new DirectoryInfo(dir);
                    if ((info.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                }
                catch { continue; }
                if (ReleaseVersion.TryParse(info.Name, out var parsed))
                    dirs.Add((dir, parsed));
            }
            result.LocalReleaseVersions.AddRange(dirs.Select(d => d.Version).OrderByDescending(v => v).ThenByDescending(v => v.ToString(), StringComparer.OrdinalIgnoreCase));
            result.LatestLocalStable = result.LocalReleaseVersions.Where(v => !v.IsPrerelease).OrderByDescending(v => v).FirstOrDefault();
            result.LatestLocalRelease = result.LocalReleaseVersions.OrderByDescending(v => v).FirstOrDefault();
            if (result.LatestLocalRelease is not null)
            {
                var latestDir = dirs.OrderByDescending(d => d.Version).First(d => d.Version.Equals(result.LatestLocalRelease));
                result.LatestLocalReleaseTimeUtc = LatestArtifactTime(latestDir.Path);
            }
            foreach (var entry in dirs)
            {
                result.Evidence.Add(new VersionEvidence
                {
                    Kind = EvidenceKind.ReleaseDirectory,
                    Label = "releases 目录",
                    FilePath = entry.Path,
                    RawVersion = entry.Version.ToString(),
                    Version = entry.Version,
                    IsPrimary = entry.Version.Equals(result.LatestLocalRelease),
                    Detail = entry.Version.Equals(result.LatestLocalRelease) ? "最新本地发布目录" : "历史发布目录（不作为当前版本候选）",
                });
            }
        }

        result.Technologies.AddRange(tech);
        result.TechnologyEvidence.AddRange(techEvidence);
        if (TryReadDir(Path.Combine(projectRoot, "site")) || TryReadDir(Path.Combine(projectRoot, "website")) ||
            File.Exists(Path.Combine(projectRoot, "wrangler.toml")))
            AddTech(result.Technologies, result.TechnologyEvidence, "网站", TryReadDir(Path.Combine(projectRoot, "site")) ? Path.Combine(projectRoot, "site") : projectRoot);

        var h1Name = brandCandidates.Where(b => !b.FromExecutable).Select(b => b.Name).LastOrDefault(n => !string.IsNullOrWhiteSpace(n) && n.Length <= 48);
        result.BrandName = ChooseDisplayName(directoryName, brandCandidates, h1Name);
        result.Version = DecideVersion(result.Evidence);
        result.Notices.AddRange(result.Version.Notes);
        return result;
    }

    private static VersionDecision DecideVersion(List<VersionEvidence> allEvidence)
    {
        var decision = new VersionDecision { Evidence = allEvidence };
        var candidates = allEvidence.Where(e => e.IsPrimary && e.Version is not null).ToList();
        if (candidates.Count == 0)
        {
            decision.Summary = "未找到可解析的版本证据";
            decision.Confidence = VersionConfidence.Undetermined;
            return decision;
        }

        var groups = candidates.GroupBy(e => e.Version!).ToList();
        ReleaseVersion? adopted = null;
        var confidence = VersionConfidence.Undetermined;
        var summary = "";

        static int Weight(EvidenceKind kind) => kind switch
        {
            EvidenceKind.BuildMetadata => 3,
            EvidenceKind.Changelog => 2,
            EvidenceKind.ReleaseDirectory => 2,
            EvidenceKind.Readme => 1,
            _ => 0,
        };
        static int StrongKinds(IEnumerable<VersionEvidence> group) =>
            group.Select(e => e.Kind).Where(k => k is EvidenceKind.BuildMetadata or EvidenceKind.Changelog or EvidenceKind.ReleaseDirectory).Distinct().Count();

        var scored = groups.Select(g => new
        {
            Version = g.Key,
            Evidence = g.ToList(),
            Score = g.Sum(e => Weight(e.Kind)),
            Strong = StrongKinds(g),
        }).OrderByDescending(g => g.Score).ToList();

        var strong = scored.Where(g => g.Strong >= 2).ToList();
        if (strong.Count == 1)
        {
            adopted = strong[0].Version;
            confidence = VersionConfidence.High;
            summary = $"清单、日志或发布目录相互印证（{strong[0].Strong} 类证据）";
        }
        else if (strong.Count > 1)
        {
            summary = "多个各有印证来源的版本并存，需你确认当前版本";
        }
        else
        {
            var build = scored.Where(g => g.Evidence.Any(e => e.Kind == EvidenceKind.BuildMetadata)).ToList();
            if (build.Count > 0)
            {
                if (build.Count == 1 || build[0].Score > build[1].Score)
                {
                    adopted = build[0].Version;
                    confidence = VersionConfidence.Medium;
                    summary = "采用主要来源中的版本，尚无第二类证据印证";
                }
                else
                {
                    summary = "多个清单位于同等优先级但版本不同，需你确认";
                }
            }
            else if (scored.Count == 1 || scored[0].Score > scored[1].Score)
            {
                adopted = scored[0].Version;
                confidence = VersionConfidence.Low;
                summary = "仅由文档或目录推断，尚无构建清单印证";
            }
            else
            {
                summary = "文档/目录给出了不同版本，需你确认";
            }
        }

        decision.Adopted = adopted;
        decision.Confidence = confidence;
        decision.Summary = summary;
        foreach (var evidence in allEvidence)
        {
            evidence.AgreesWithAdopted = adopted is not null && evidence.Version is not null && evidence.Version.Equals(adopted);
        }

        if (adopted is not null)
        {
            foreach (var group in scored.Where(g => !g.Version.Equals(adopted)))
            {
                foreach (var evidence in group.Evidence)
                {
                    var location = evidence.FilePath is null
                        ? evidence.Label
                        : $"{Path.GetFileName(evidence.FilePath)}{(evidence.Line is int line ? ":" + line : "")}";
                    if (evidence.Kind == EvidenceKind.Readme)
                        decision.Notes.Add($"README 的版本 {group.Version} 与采用值 {adopted} 不一致（{location}），已按清单/日志采用较新的值；该文档可能落后。");
                    else
                        decision.Notes.Add($"另一版本证据 {group.Version}（{location}，{evidence.Label}）未被采用。");
                }
            }
            foreach (var nonPrimary in allEvidence.Where(e => !e.IsPrimary && e.Version is not null && e.Kind != EvidenceKind.ReleaseDirectory))
            {
                var location = nonPrimary.FilePath is null ? nonPrimary.Label : Path.GetFileName(nonPrimary.FilePath);
                if (nonPrimary.Version != adopted)
                    decision.Notes.Add($"较低优先级版本值 {nonPrimary.Version}（{location}，{nonPrimary.Label}）被覆盖。");
            }
        }
        else
        {
            foreach (var group in scored)
                decision.Notes.Add($"候选 {group.Version}：{string.Join("、", group.Evidence.Select(e => e.Label).Distinct())}");
        }
        return decision;
    }

    private static string ChooseDisplayName(string directoryName, List<BrandCandidate> candidates, string? h1)
    {
        static string Fold(string value) => new(value.Where(char.IsLetterOrDigit).ToArray());
        foreach (var candidate in candidates)
        {
            var name = candidate.Name.Trim();
            if (name.Length == 0 || name.Length > 48 || name.StartsWith("@", StringComparison.Ordinal) || name.Contains(' ')) continue;
            if (Fold(name).Equals(Fold(directoryName), StringComparison.OrdinalIgnoreCase))
                return directoryName;
        }
        var related = candidates
            .Select(c => c.Name.Trim())
            .Where(name => name.Length > 0 && name.Length <= 48 && !name.StartsWith("@", StringComparison.Ordinal) && !name.Contains(' '))
            .Where(name => name.Contains(directoryName, StringComparison.OrdinalIgnoreCase) ||
                           directoryName.Contains(name, StringComparison.OrdinalIgnoreCase))
            .OrderBy(name => Math.Abs(name.Length - directoryName.Length))
            .FirstOrDefault();
        if (related is not null)
            return related;
        if (!string.IsNullOrWhiteSpace(h1) && h1.Length <= 48 && !h1.Contains('/')) return h1;
        return directoryName;
    }

    private static string? ExtractH1(string path)
    {
        foreach (var line in ReadLinesCapped(path, 40, 120_000))
        {
            var trimmed = line.Trim();
            if (!trimmed.StartsWith("# ", StringComparison.Ordinal)) continue;
            var title = trimmed[2..].Trim();
            title = Regex.Replace(title, @"<[^>]+>", "").Trim();
            foreach (var separator in new[] { " · ", " | ", " / ", " - " })
            {
                var index = title.IndexOf(separator, StringComparison.Ordinal);
                if (index > 0) title = title[..index].Trim();
            }
            return title.Trim('*', '`', ' ');
        }
        return null;
    }

    private static string ValueOf(XDocument doc, string localName) =>
        doc.Descendants().FirstOrDefault(e => e.Name.LocalName.Equals(localName, StringComparison.OrdinalIgnoreCase))?.Value.Trim() ?? "";

    private static bool LooksLikeTemplate(string raw) =>
        raw.Contains("__", StringComparison.Ordinal) || raw.Contains("${", StringComparison.Ordinal) ||
        raw.Contains("{{", StringComparison.Ordinal) || raw.Contains("$((", StringComparison.Ordinal);

    private static int? FindPropertyLine(string path, string propertyName)
    {
        try
        {
            var number = 0;
            foreach (var line in File.ReadLines(path).Take(3000))
            {
                number++;
                if (line.Contains('"' + propertyName + '"') && line.Contains(':'))
                    return number;
            }
        }
        catch { }
        return null;
    }

    private static void AddTech(ICollection<string> tech, ICollection<string> evidence, string name, string path)
    {
        if (tech.Contains(name, StringComparer.OrdinalIgnoreCase)) return;
        tech.Add(name);
        evidence.Add(path);
    }

    private static bool HasPathSegment(string path, string segment) =>
        path.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            .Any(p => p.Equals(segment, StringComparison.OrdinalIgnoreCase));

    private static bool IsOtherPlatformPath(string path) =>
        path.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            .Any(segment => segment.Equals("macos", StringComparison.OrdinalIgnoreCase) ||
                            segment.Equals("mac", StringComparison.OrdinalIgnoreCase) ||
                            segment.EndsWith("-mac", StringComparison.OrdinalIgnoreCase) ||
                            segment.StartsWith("macos-", StringComparison.OrdinalIgnoreCase));

    private static bool TryReadDir(string path) => Directory.Exists(path);

    private static DateTimeOffset? SafeDirectoryTime(string path)
    {
        try { return new DateTimeOffset(Directory.GetLastWriteTimeUtc(path), TimeSpan.Zero); }
        catch { return null; }
    }

    private static DateTimeOffset? LatestArtifactTime(string directory)
    {
        try
        {
            var latest = Directory.GetLastWriteTimeUtc(directory);
            foreach (var file in SafeFileWalker.EnumerateFiles(directory, 64, new HashSet<string>(StringComparer.OrdinalIgnoreCase)))
            {
                try
                {
                    var time = File.GetLastWriteTimeUtc(file);
                    if (time > latest) latest = time;
                }
                catch { }
            }
            return new DateTimeOffset(latest, TimeSpan.Zero);
        }
        catch { return SafeDirectoryTime(directory); }
    }

    private static string ReadTextCapped(string path, int maxBytes)
    {
        var info = new FileInfo(path);
        if (!info.Exists) return "";
        if (info.Length > maxBytes) return "";
        return File.ReadAllText(path, Encoding.UTF8);
    }

    private static IEnumerable<string> ReadLinesCapped(string path, int maxLines, int maxBytes)
    {
        var info = new FileInfo(path);
        if (!info.Exists || info.Length > maxBytes) yield break;
        using var reader = new StreamReader(path, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        for (var i = 0; i < maxLines; i++)
        {
            var line = reader.ReadLine();
            if (line is null) yield break;
            yield return line;
        }
    }

    private sealed record BrandCandidate(string Name, bool FromExecutable);
    private sealed record DotnetVersionEntry(string Property, string Raw, ReleaseVersion Version, string File, int? Line);
    private sealed record ParsedDotnetFile(string File, bool IsProject, bool IsExecutable, string AssemblyName, string Product, XDocument Document);
}
