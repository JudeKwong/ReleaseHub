using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using ReleaseDeck.Core;

namespace ReleaseDeck.Checks;

internal static class TestRunner
{
    private static int _passed;
    private static readonly List<string> Failures = new();
    private static string _root = "";

    public static async Task<int> RunAsync()
    {
        _root = Path.Combine(Path.GetTempPath(), "ReleaseDeckChecks", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
        Console.WriteLine("ReleaseDeck self-checks · fixture root " + _root);
        try
        {
            await Run("versions", VersionTests);
            await Run("arguments", ArgumentTests);
            await Run("globs", GlobTests);
            await Run("sanitizer", SanitizerTests);
            await Run("config", ConfigTests);
            await Run("scanner-and-readonly", ScannerTests);
            await Run("changelog", ChangelogTests);
            await Run("preflight", PreflightTests);
            await Run("asset-plan", AssetPlanTests);
            await Run("cleanup", CleanupTests);
            await Run("commands", CommandTests);
            await Run("runs-and-notifications", RunAndNotificationTests);
        }
        finally
        {
            try { Directory.Delete(_root, recursive: true); } catch { }
        }
        Console.WriteLine();
        Console.WriteLine($"PASS {_passed} · FAIL {Failures.Count}");
        foreach (var failure in Failures) Console.WriteLine("  FAILED: " + failure);
        return Failures.Count == 0 ? 0 : 1;
    }

    private static async Task Run(string name, Func<Task> test)
    {
        var before = Failures.Count;
        try
        {
            await test();
            Console.WriteLine((Failures.Count == before ? "  ok   " : "  FAIL ") + name);
        }
        catch (Exception ex)
        {
            Failures.Add(name + " threw " + ex.GetType().Name + ": " + ex.Message);
            Console.WriteLine("  FAIL " + name + " threw " + ex.GetType().Name + ": " + ex.Message);
        }
    }

    private static void Check(bool condition, string label)
    {
        if (condition) _passed++;
        else Failures.Add(label);
    }

    private static string NewDir(string name)
    {
        var path = Path.Combine(_root, name);
        Directory.CreateDirectory(path);
        return path;
    }

    private static void Write(string path, string content = "fixture\n")
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content, new UTF8Encoding(false));
    }

    private static string Git(string directory, params string[] args)
    {
        var psi = new ProcessStartInfo("git")
        {
            WorkingDirectory = directory,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        psi.ArgumentList.Add("-c");
        psi.ArgumentList.Add("user.name=ReleaseDeck Checks");
        psi.ArgumentList.Add("-c");
        psi.ArgumentList.Add("user.email=checks@example.invalid");
        psi.ArgumentList.Add("-c");
        psi.ArgumentList.Add("commit.gpgsign=false");
        foreach (var arg in args) psi.ArgumentList.Add(arg);
        using var process = Process.Start(psi)!;
        var stdout = process.StandardOutput.ReadToEnd();
        var stderr = process.StandardError.ReadToEnd();
        process.WaitForExit();
        if (process.ExitCode != 0) throw new InvalidOperationException($"git {string.Join(' ', args)} failed: {stderr}");
        return stdout.Trim();
    }

    private static void InitGit(string directory, string remote = "https://github.com/example/fixture.git")
    {
        Git(directory, "init", "-q", "-b", "main");
        Git(directory, "remote", "add", "origin", remote);
        Git(directory, "add", "-A");
        Git(directory, "commit", "-q", "-m", "fixture commit");
    }

    private static string SnapshotTree(string directory)
    {
        var lines = Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories)
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
            .Select(p =>
            {
                var info = new FileInfo(p);
                return $"{Path.GetRelativePath(directory, p)}|{info.Length}|{info.LastWriteTimeUtc.Ticks}|{FileHash.Sha256(p)}";
            });
        return string.Join("\n", lines);
    }

    // ------------------------------------------------------------------ tests
    private static Task VersionTests()
    {
        Check(ReleaseVersion.TryParse("1.0.5-beta5", out var a) && a.ToString() == "1.0.5beta5", "parse dashed beta");
        Check(ReleaseVersion.TryParse("v2.3.0", out var b) && !b.IsPrerelease && b.Stage == VersionStage.Stable, "parse v stable");
        Check(ReleaseVersion.TryParse("1.0.5-beta.6", out var c) && c.ToString() == "1.0.5beta6" && c.StageNumber == 6, "parse dotted beta");
        Check(ReleaseVersion.TryParse("1.0.0rc2", out var d) && d.Stage == VersionStage.Rc, "parse rc");
        Check(!ReleaseVersion.TryParse("1.0", out _), "reject two-part");
        Check(!ReleaseVersion.TryParse("__VERSION__", out _), "reject template placeholder");
        Check(!ReleaseVersion.TryParse("1.0.0beta0", out _), "reject beta zero");
        Check(new ReleaseVersion(1, 0, 5, VersionStage.Beta, 5).CompareTo(new ReleaseVersion(1, 0, 5, VersionStage.Beta, 6)) < 0, "beta natural order");
        Check(new ReleaseVersion(1, 0, 5, VersionStage.Rc, 1).CompareTo(new ReleaseVersion(1, 0, 5, VersionStage.Beta, 99)) > 0, "rc after beta");
        Check(new ReleaseVersion(1, 0, 5, VersionStage.Stable).CompareTo(new ReleaseVersion(1, 0, 5, VersionStage.Rc, 9)) > 0, "stable after rc");
        Check(new ReleaseVersion(1, 0, 5, VersionStage.Stable).CompareTo(new ReleaseVersion(1, 0, 4, VersionStage.Stable)) > 0, "patch order");
        Check(ReleaseVersion.TryParseTag("release-1.0.5beta5", "release-{version}", out var tagged) && tagged.ToString() == "1.0.5beta5", "tag template parse");
        Check(!ReleaseVersion.TryParseTag("release-latest", "release-{version}", out _), "tag template rejects latest");
        return Task.CompletedTask;
    }

    private static Task ArgumentTests()
    {
        var split = WindowsArgumentSplitter.Split("--project \"C:\\My Files\\App\" --name \"A \\\"quoted\\\" B\"");
        Check(split.Count == 4 && split[0] == "--project" && split[1] == "C:\\My Files\\App", "split quoted path");
        Check(split.Count == 4 && split[3] == "A \"quoted\" B", "split escaped quotes");
        var tricky = WindowsArgumentSplitter.Split("a \"b\\\\\" c");
        Check(tricky.Count == 3 && tricky[1] == "b\\" && tricky[2] == "c", "backslashes before closing quote");
        try { WindowsArgumentSplitter.Split("a \"unterminated"); Check(false, "unterminated quote should throw"); }
        catch (FormatException) { Check(true, "unterminated quote throws"); }
        var arg = "C:\\My Files\\App\\";
        var roundtrip = WindowsArgumentSplitter.Split(WindowsArgumentSplitter.Quote(arg) + " tail");
        Check(roundtrip.Count == 2 && roundtrip[0] == arg && roundtrip[1] == "tail", "quote round trip");
        return Task.CompletedTask;
    }

    private static Task GlobTests()
    {
        Check(new RelativeGlob("*.zip").IsMatch("a.zip"), "root star");
        Check(!new RelativeGlob("*.zip").IsMatch("sub/a.zip"), "star does not cross directory");
        Check(new RelativeGlob("**/*.exe").IsMatch("a.exe") && new RelativeGlob("**/*.exe").IsMatch("a/b/a.exe"), "double star");
        Check(new RelativeGlob("folder/").IsMatch("folder/a/b.txt"), "trailing slash directory");
        var expandedGlob = GlobSet.ExpandVersion(new[] { "MyApp-{version}-*.zip" }, new ReleaseVersion(1, 2, 3, VersionStage.Beta, 1)).Single();
        Check(new RelativeGlob(expandedGlob).IsMatch("MyApp-1.2.3beta1-x.zip"), "version placeholder expanded before glob matching");
        Check(GlobSet.ExpandVersion(new[] { "App-{version}.zip" }, new ReleaseVersion(1, 2, 3, VersionStage.Beta, 4)).Single() == "App-1.2.3beta4.zip", "version expansion");
        return Task.CompletedTask;
    }

    private static Task SanitizerTests()
    {
        var sanitizer = new LogSanitizer(new[] { "EXTRA-PERSONAL-VALUE-12345" });
        var fakeSk = "sk-" + new string('A', 24) + "9876";
        var fakeGh = "ghp_" + new string('B', 28);
        var out1 = sanitizer.Sanitize("openai key " + fakeSk + " token " + fakeGh);
        Check(!out1.Contains(fakeSk) && !out1.Contains(fakeGh) && out1.Contains("sk-***"), "mask sk/github tokens");
        var out2 = sanitizer.Sanitize("Authorization: Bearer abcdefghijklmnopqrstuvwxyz012345");
        Check(!out2.Contains("abcdefghijklmnopqrstuvwxyz012345"), "mask bearer token");
        var out3 = sanitizer.Sanitize("password=\"super-secret-password-123\"");
        Check(!out3.Contains("super-secret-password-123") && out3.Contains("***"), "mask password assignment");
        var out4 = sanitizer.Sanitize("prefix EXTRA-PERSONAL-VALUE-12345 suffix");
        Check(!out4.Contains("EXTRA-PERSONAL-VALUE-12345"), "mask supplied secret value");
        var out5 = sanitizer.Sanitize("-----BEGIN PRIVATE KEY-----");
        var out6 = sanitizer.Sanitize("MIIEvQIBADANBgkqhkiG9w0BAQEFAASC");
        var out7 = sanitizer.Sanitize("-----END PRIVATE KEY-----");
        Check(out5.Contains("已打码") && out6.Contains("已打码") && out7.Contains("已打码"), "mask private key block");
        var clean = sanitizer.Sanitize("dotnet build completed with 0 errors");
        Check(clean == "dotnet build completed with 0 errors", "leave clean text unchanged");
        return Task.CompletedTask;
    }

    private static Task ConfigTests()
    {
        var dir = NewDir("config");
        var store = new ConfigStore(dir);
        var loaded = store.LoadOrCreate();
        Check(loaded.Created && File.Exists(store.ConfigPath), "create config in app data dir only");
        loaded.Config.Appearance.GlassStyle = GlassStyle.Crystal;
        loaded.Config.Notifications.WinIslandEnabled = true;
        loaded.Config.Notifications.WinIslandPort = 9999;
        store.Save(loaded.Config);
        var again = new ConfigStore(dir).LoadOrCreate();
        Check(again.Config.Appearance.GlassStyle == GlassStyle.Crystal, "glass style round trip");
        Check(again.Config.Notifications.WinIslandEnabled && again.Config.Notifications.WinIslandPort == 9999, "notification config round trip");
        File.WriteAllText(store.ConfigPath, "{ broken json");
        var recovered = new ConfigStore(dir).LoadOrCreate();
        Check(recovered.Warning is not null && recovered.Config.SchemaVersion == 1, "corrupt config backed up and rebuilt");
        Check(Directory.EnumerateFiles(dir, "config.json.invalid-*").Any(), "invalid config backup kept in app data dir");
        return Task.CompletedTask;
    }

    private static async Task ScannerTests()
    {
        var workspace = NewDir("scan-workspace");
        var outside = NewDir("scan-external");
        var alpha = Path.Combine(workspace, "AlphaApp");
        Write(Path.Combine(alpha, "README.md"), "# AlphaApp\n\n> 版本 **2.4.0**\n");
        Write(Path.Combine(alpha, "CHANGELOG.md"), "# 更新记录\n\n## 2.4.0 · 2026-01-01\n\n- stable\n");
        Write(Path.Combine(alpha, "src", "AlphaApp", "AlphaApp.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><OutputType>WinExe</OutputType><TargetFramework>net8.0-windows</TargetFramework><UseWPF>true</UseWPF><AssemblyName>AlphaApp</AssemblyName><Version>2.4.0</Version><InformationalVersion>2.4.0</InformationalVersion></PropertyGroup></Project>");
        Write(Path.Combine(alpha, "releases", "2.4.0", "AlphaApp-2.4.0-windows-portable", "AlphaApp.exe"), "portable");
        Write(Path.Combine(alpha, "releases", "2.4.0", "AlphaApp-2.4.0-windows-installer.msi"), "installer");
        InitGit(alpha);

        var beta = Path.Combine(workspace, "BetaWorkspace");
        Write(Path.Combine(beta, "README.md"), "# BetaProduct\n\n最新发布：`releases\\2.9.0\\`\n");
        Write(Path.Combine(beta, "releases", "2.9.0", "old.txt"), "old");
        Write(Path.Combine(beta, "releases", "3.0.0", "new.txt"), "new");
        var betaRepo = Path.Combine(beta, "BetaProduct-main");
        Write(Path.Combine(betaRepo, "BetaProduct.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><OutputType>WinExe</OutputType><AssemblyName>BetaProduct</AssemblyName><Version>3.0.0</Version></PropertyGroup></Project>");
        Write(Path.Combine(betaRepo, "CHANGELOG.md"), "## BetaProduct 3.0.0（正式版）\n\n- release\n");
        InitGit(betaRepo);
        var topFiles = Directory.EnumerateFiles(beta, "*", SearchOption.TopDirectoryOnly).Select(Path.GetFileName).OrderBy(x => x).ToArray();
        Check(!topFiles.Contains(".git") && !Directory.Exists(Path.Combine(beta, ".git")), "workspace top remains non-git");

        var gamma = Path.Combine(workspace, "GammaExtension");
        Write(Path.Combine(gamma, "package.json"), "{\"name\":\"gamma-extension\",\"version\":\"1.0.5-beta.6\"}");
        Write(Path.Combine(gamma, "src", "manifest.json"), "{\"manifest_version\":3,\"name\":\"Gamma Extension\",\"version\":\"1.0.5beta6\"}");
        Write(Path.Combine(gamma, "README.md"), "# Gamma Extension\n\n当前版本：**1.0.5beta6**\n");
        Write(Path.Combine(gamma, "releases", "1.0.5beta6", "GammaExtension-1.0.5beta6-chromium-extension.zip"), "zip");

        var delta = Path.Combine(workspace, "DeltaConflict");
        Write(Path.Combine(delta, "package.json"), "{\"name\":\"delta-conflict\",\"version\":\"1.2.0\"}");
        Write(Path.Combine(delta, "src", "manifest.json"), "{\"manifest_version\":3,\"name\":\"Delta\",\"version\":\"1.1.0\"}");

        var placeholder = Path.Combine(workspace, "PlaceholderProject");
        Write(Path.Combine(placeholder, "package.json"), "{\"name\":\"placeholder-project\",\"version\":\"0.5.0\"}");
        Write(Path.Combine(placeholder, "src", "manifest.json"), "{\"manifest_version\":3,\"version\":\"__VERSION__\"}");
        Write(Path.Combine(placeholder, "README.md"), "# PlaceholderProject\n\n当前版本：0.5.0\n");
        Write(Path.Combine(placeholder, "releases", "0.5.0", "PlaceholderProject-0.5.0-windows-portable", "PlaceholderProject.exe"), "portable");

        var self = Path.Combine(workspace, "ReleaseHub");
        Write(Path.Combine(self, ".releasedeck-app"));
        Write(Path.Combine(self, "README.md"), "# ReleaseDeck\n");
        var ignored = Path.Combine(workspace, "IgnoreMe");
        Write(Path.Combine(ignored, "README.md"), "# IgnoreMe\n");
        var removed = Path.Combine(workspace, "RemoveMe");
        Write(Path.Combine(removed, "README.md"), "# RemoveMe\n");
        Write(Path.Combine(outside, "README.md"), "# ExternalProject\n");

        var config = new AppConfig();
        config.ScanRoots.Add(workspace);
        config.ExtraProjectPaths.Add(outside);
        config.IgnoredPaths.Add(ignored);
        config.RemovedPaths.Add(removed);
        config.Normalize();
        var scanner = new ProjectScanner();
        var catalog = await scanner.ScanAsync(config);
        ProjectRecord? Find(string name) => catalog.Projects.FirstOrDefault(p => p.Name == name);

        var a = Find("AlphaApp");
        Check(a is not null && a.Version.Adopted?.ToString() == "2.4.0" && a.Version.Confidence == VersionConfidence.High, "fixture Alpha version consensus");
        Check(a?.LatestLocalStable?.ToString() == "2.4.0" && a.GitDirty == false && a.GitBranch == "main" && a.LastCommitTimeUtc is not null, "fixture Alpha git + stable metadata");
        Check(a?.Technologies.Contains("WPF") == true && a.Technologies.Contains(".NET"), "fixture Alpha WPF detection");

        var b = Find("BetaProduct");
        Check(b is not null && b.Version.Adopted?.ToString() == "3.0.0" && b.LatestLocalRelease?.ToString() == "3.0.0", "fixture nested repo product version");
        Check(b is not null && PathUtil.EqualsPath(b.RepositoryRoot!, betaRepo) && b.GitOriginSanitized == "https://github.com/example/fixture", "fixture nested repo resolved + remote sanitized");
        Check(b?.Version.Evidence.Any(e => e.Kind == EvidenceKind.Readme && e.Version?.ToString() == "2.9.0") == true && b.Version.Notes.Any(n => n.Contains("README", StringComparison.Ordinal)), "fixture stale README kept as conflict note");

        var g = catalog.Projects.FirstOrDefault(x => PathUtil.EqualsPath(x.ProjectRoot, gamma));
        Check(g is not null && g.Version.Adopted?.ToString() == "1.0.5beta6" && g.Version.Adopted!.IsPrerelease, "fixture dashed package version normalized to beta");
        Check(g?.Technologies.Contains("Node.js") == true && g.Technologies.Contains("浏览器扩展"), "fixture Node + extension technologies");
        Check(g?.Version.Confidence == VersionConfidence.High, "fixture extension manifest consensus");
        var p = Find("PlaceholderProject");
        Check(p is not null && p.Version.Adopted?.ToString() == "0.5.0" && !p.Version.Evidence.Any(e => e.RawVersion == "__VERSION__"), "fixture placeholder manifest excluded");
        var d = Find("DeltaConflict") ?? catalog.Projects.FirstOrDefault(x => x.Version.Adopted is null);
        Check(d is not null && d.Version.Adopted is null && d.Version.Confidence == VersionConfidence.Undetermined, "fixture equal-weight conflict not guessed");
        Check(Find("ExternalProject") is not null && Find("ExternalProject")!.IsExplicitlyAdded, "extra project path discovered");
        Check(!catalog.Projects.Any(x => x.Name == "ReleaseDeck"), "self workspace marker skipped");
        Check(!catalog.Projects.Any(x => PathUtil.EqualsPath(x.ProjectRoot, ignored)), "ignored path skipped");
        Check(catalog.Projects.Single(x => PathUtil.EqualsPath(x.ProjectRoot, removed)).IsHidden, "removed path hidden but recoverable");

        var before = SnapshotTree(workspace);
        var second = await scanner.ScanAsync(config);
        var after = SnapshotTree(workspace);
        Check(before == after, "scan is read-only across all fixture files including .git");
        Check(second.Projects.Count == catalog.Projects.Count, "repeat scan stable");

        Write(Path.Combine(alpha, "scratch.tmp"), "untracked");
        var dirtyCatalog = await scanner.ScanAsync(config);
        var dirtyAlpha = dirtyCatalog.Projects.Single(x => x.Id == a!.Id);
        Check(dirtyAlpha.GitDirty == true && dirtyAlpha.GitChangedCount >= 1, "dirty state reflects new untracked file");
        File.Delete(Path.Combine(alpha, "scratch.tmp"));

        var csproj = Path.Combine(alpha, "src", "AlphaApp", "AlphaApp.csproj");
        File.WriteAllText(csproj, "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><OutputType>WinExe</OutputType><AssemblyName>AlphaApp</AssemblyName><Version>2.5.0-beta1</Version><InformationalVersion>2.5.0-beta1</InformationalVersion></PropertyGroup></Project>");
        Write(Path.Combine(alpha, "README.md"), "# AlphaApp\n\n> 版本 **2.5.0beta1**\n");
        Write(Path.Combine(alpha, "CHANGELOG.md"), "# 更新记录\n\n## 2.5.0beta1 · 2026-02-01\n\n- beta\n");
        Directory.CreateDirectory(Path.Combine(alpha, "releases", "2.5.0beta1", "portable"));
        Write(Path.Combine(alpha, "releases", "2.5.0beta1", "portable", "AlphaApp.exe"), "beta portable");
        var changed = await scanner.ScanAsync(config);
        var changedAlpha = changed.Projects.Single(x => x.Id == a!.Id);
        Check(changedAlpha.Version.Adopted?.ToString() == "2.5.0beta1" && changedAlpha.Version.Adopted!.IsPrerelease && changedAlpha.Version.Confidence == VersionConfidence.High, "version mutation reflected dynamically");
        Check(changedAlpha.LatestLocalRelease?.ToString() == "2.5.0beta1" && changedAlpha.LatestLocalStable?.ToString() == "2.4.0", "latest beta kept relative to stable");
        Directory.Delete(Path.Combine(alpha, "releases", "2.4.0"), recursive: true);
        var removedRelease = await scanner.ScanAsync(config);
        var noStable = removedRelease.Projects.Single(x => x.Id == a!.Id);
        Check(noStable.LatestLocalStable is null && noStable.LatestLocalRelease?.ToString() == "2.5.0beta1", "deleted stable release disappears from scan");
    }

    private static async Task ChangelogTests()
    {
        var dir = NewDir("changelog-project");
        var project = new ProjectRecord
        {
            Id = "fixture", Name = "ChangelogFixture", ProjectRoot = dir, RepositoryRoot = null,
            ReleaseFolder = "releases",
            Version = new VersionDecision { Adopted = new ReleaseVersion(1, 1, 0), Confidence = VersionConfidence.Medium },
        };
        var original = "# Changelog\r\n\r\nIntro line.\r\n\r\n## 1.0.0 · 2026-01-01\r\n\r\n- old change\r\n";
        Write(Path.Combine(dir, "CHANGELOG.md"), original);
        var policy = new ProjectPolicy { ChangelogPath = "CHANGELOG.md" };
        var service = new ChangelogService();
        var version = new ReleaseVersion(1, 1, 0);
        var draft = await service.PrepareAsync(project, policy, version);
        Check(!draft.AlreadyHasVersion && draft.FileExists && draft.Newline == "\r\n", "prepare changelog draft without writing");
        Check(File.ReadAllText(Path.Combine(dir, "CHANGELOG.md")) == original, "prepare leaves file untouched");
        var edited = "## 1.1.0 · 2026-02-01\r\n\r\n- new feature";
        var proposed = ChangelogService.ComposeProposed(draft, edited, version);
        Check(proposed.IndexOf("## 1.1.0", StringComparison.Ordinal) < proposed.IndexOf("Intro line.", StringComparison.Ordinal), "new section inserted after H1");
        Check(proposed.Contains("## 1.0.0 · 2026-01-01", StringComparison.Ordinal) && proposed.Contains("\r\n"), "history preserved with CRLF");
        var runDir = NewDir("changelog-run");
        await service.WriteAsync(draft, edited, version, runDir);
        var written = File.ReadAllText(Path.Combine(dir, "CHANGELOG.md"));
        Check(written.Contains("## 1.1.0 · 2026-02-01") && written.Contains("- new feature") && written.Contains("Intro line."), "confirmed write updates target");
        Check(File.Exists(Path.Combine(runDir, "changelog.before.md")) && File.ReadAllText(Path.Combine(runDir, "changelog.before.md")) == original, "backup placed in app data run dir");
        var existing = await service.PrepareAsync(project, policy, version);
        Check(existing.AlreadyHasVersion && existing.ExistingVersionSection?.Contains("new feature") == true, "existing version section detected");
        await service.WriteAsync(existing, existing.NewSection, version, runDir);
        Check(File.ReadAllText(Path.Combine(dir, "CHANGELOG.md")) == written, "already-existing section not written twice");
        try { ChangelogService.ComposeProposed(draft, "- missing heading", version); Check(false, "heading validation should fail"); }
        catch (InvalidOperationException) { Check(true, "compose rejects section without version heading"); }
        Write(Path.Combine(dir, "CHANGELOG.md"), original);
        var staleDraft = await service.PrepareAsync(project, policy, version);
        Write(Path.Combine(dir, "CHANGELOG.md"), original + "\r\nchanged externally\r\n");
        try { await service.WriteAsync(staleDraft, edited, version, runDir); Check(false, "concurrent edit should abort"); }
        catch (IOException) { Check(true, "write aborts when file changed after preview"); }

        var nonUtf8Dir = NewDir("changelog-non-utf8");
        var badBytes = new byte[] { 0xB8, 0xFC, 0xCA, 0xFD, 0x0A }; // GBK-like bytes, not valid UTF-8
        File.WriteAllBytes(Path.Combine(nonUtf8Dir, "CHANGELOG.md"), badBytes);
        var nonUtf8Project = new ProjectRecord { Id = "non-utf8", Name = "NonUtf8", ProjectRoot = nonUtf8Dir, RepositoryRoot = null, ReleaseFolder = "releases" };
        try { await service.PrepareAsync(nonUtf8Project, new ProjectPolicy { ChangelogPath = "CHANGELOG.md" }, new ReleaseVersion(1, 2, 0)); Check(false, "non-UTF-8 CHANGELOG should be refused"); }
        catch (InvalidOperationException) { Check(true, "non-UTF-8 CHANGELOG is refused instead of silently corrupted"); }
        Check(File.ReadAllBytes(Path.Combine(nonUtf8Dir, "CHANGELOG.md")).SequenceEqual(badBytes), "refused CHANGELOG is left byte-for-byte unchanged");
    }

    private static async Task PreflightTests()
    {
        var workspace = NewDir("preflight-workspace");
        var dir = Path.Combine(workspace, "CleanApp");
        Write(Path.Combine(dir, "README.md"), "# CleanApp\n\n当前版本：**1.0.0**\n");
        Write(Path.Combine(dir, "CHANGELOG.md"), "# Changelog\n\n## 1.0.0 · 2026-01-01\n\n- initial\n");
        Write(Path.Combine(dir, "src", "CleanApp", "CleanApp.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><OutputType>WinExe</OutputType><AssemblyName>CleanApp</AssemblyName><Version>1.0.0</Version></PropertyGroup></Project>");
        Write(Path.Combine(dir, "releases", "1.0.0", "CleanApp-1.0.0-windows-portable", "CleanApp.exe"), "portable-binary");
        Write(Path.Combine(dir, "releases", "1.0.0", "CleanApp-1.0.0-windows-installer.msi"), "installer-binary");
        InitGit(dir, "https://github.com/example/CleanApp.git");
        var config = new AppConfig();
        config.ScanRoots.Add(workspace);
        config.Projects[dir] = new ProjectPolicy
        {
            Repository = "example/CleanApp",
            RemoteAssets = new() { "**/*.exe", "**/*.msi" },
            ChangelogPath = "CHANGELOG.md",
        };
        config.Normalize();
        var scanner = new ProjectScanner();
        var catalog = await scanner.ScanAsync(config);
        var project = catalog.Projects.Single();
        var service = new PreflightService();
        var clean = await service.RunAsync(project, config);
        Check(clean.Findings.Any(f => f.Code == "PF_VERSION_OK" && f.Severity == PreflightSeverity.Pass), "preflight passes version");
        Check(clean.Findings.Any(f => f.Code == "PF_GIT_CLEAN" && f.Severity == PreflightSeverity.Pass), "preflight passes clean git");
        Check(clean.Findings.Any(f => f.Code == "PF_RELEASE_ARCHIVES" && f.Severity == PreflightSeverity.Info),
            "preflight only reports an advisory archive count, without LocalKeep judgements");
        Check(clean.ErrorCount == 0, "clean fixture has no blocking findings before adding secrets");

        var fakeKey = "sk-" + new string('Z', 24) + "4321";
        var fakeFileContent = "DO-NOT-REPORT-THIS-CONTENT " + fakeKey + "\n";
        Write(Path.Combine(dir, "releases", "1.0.0", "notes.txt"), fakeFileContent);
        Write(Path.Combine(dir, "APIKey.txt"), "THIS-FILE-CONTENT-MUST-NEVER-APPEAR\n");
        Write(Path.Combine(dir, "releases", "1.0.0", "data", "settings.json"), "{\"account\":\"private\"}");
        Write(Path.Combine(dir, "releases", "1.0.0", "data", "app.db"), "not-really-a-db");
        var sensitive = await service.RunAsync(project, config);
        var serialized = JsonSerializer.Serialize(sensitive, JsonDefaults.Options);
        Check(!serialized.Contains(fakeKey) && !serialized.Contains("DO-NOT-REPORT-THIS-CONTENT") && !serialized.Contains("THIS-FILE-CONTENT-MUST-NEVER-APPEAR"), "secret content never appears in preflight report");
        Check(!serialized.Contains("not-really-a-db") && !serialized.Contains("private"), "sensitive release file content not read into report");
        var skFinding = sensitive.Findings.FirstOrDefault(f => f.Code == "PF_SECRET_CONTENT" && f.Rule == "sk-prefix");
        Check(skFinding is not null && skFinding.RelativePath == "releases/1.0.0/notes.txt" && skFinding.Line == 1, "content rule reports path + line only");
        Check(sensitive.Findings.Any(f => f.Code == "PF_SECRET_FILENAME" && f.RelativePath == "APIKey.txt"), "API key filename flagged without opening");
        Check(sensitive.Findings.Any(f => f.Code == "PF_RELEASE_PERSONAL_DATA" && f.RelativePath!.EndsWith("settings.json")), "settings.json in release flagged");
        Check(sensitive.Findings.Any(f => f.Code == "PF_RELEASE_PERSONAL_DATA" && f.RelativePath!.EndsWith("app.db")), "database in release flagged");
        Check(sensitive.ErrorCount >= 4, "secret/privacy findings are blocking errors");

        Write(Path.Combine(dir, "README.md"), "# CleanApp\n\n当前版本：**1.0.1**\n");
        project = (await scanner.ScanAsync(config)).Projects.Single();
        var mismatch = await service.RunAsync(project, config);
        Check(mismatch.Findings.Any(f => f.Code == "PF_VERSION_CONFLICT" && f.Severity == PreflightSeverity.Warning), "preflight flags README version mismatch as a warning");
        var manifestConflict = new ProjectRecord
        {
            Id = "manifest-conflict", Name = "ManifestConflict", ProjectRoot = dir, ReleaseFolder = "releases", HasPolicy = true,
            Version = new VersionDecision
            {
                Adopted = new ReleaseVersion(1, 0, 0), Confidence = VersionConfidence.Medium, Summary = "fixture",
                Evidence = new()
                {
                    new VersionEvidence { Kind = EvidenceKind.BuildMetadata, Label = "A", RawVersion = "1.0.0", Version = new ReleaseVersion(1, 0, 0), IsPrimary = true, AgreesWithAdopted = true },
                    new VersionEvidence { Kind = EvidenceKind.BuildMetadata, Label = "B", RawVersion = "1.0.2", Version = new ReleaseVersion(1, 0, 2), IsPrimary = true, AgreesWithAdopted = false },
                },
            },
        };
        var manifestConflictReport = await service.RunAsync(manifestConflict, config);
        Check(manifestConflictReport.Findings.Any(f => f.Code == "PF_VERSION_CONFLICT" && f.Severity == PreflightSeverity.Error), "manifest-vs-manifest version conflict remains blocking");
        Write(Path.Combine(dir, "README.md"), "# CleanApp\n\n当前版本：**1.0.0**\n");
        File.Delete(Path.Combine(dir, "scratch.tmp"));
        Write(Path.Combine(dir, "scratch.tmp"), "untracked");
        project = (await scanner.ScanAsync(config)).Projects.Single();
        var dirty = await service.RunAsync(project, config);
        Check(dirty.Findings.Any(f => f.Code == "PF_GIT_DIRTY" && f.Severity == PreflightSeverity.Warning), "preflight flags dirty as warning");
    }

    private static Task AssetPlanTests()
    {
        var dir = NewDir("asset-plan");
        Write(Path.Combine(dir, "portable", "App.exe"), "portable");
        Write(Path.Combine(dir, "App-1.0.0-windows-installer.msi"), "msi-content");
        Write(Path.Combine(dir, "sums", "SHA256SUMS.txt"), "sums");
        var version = new ReleaseVersion(1, 0, 0);
        var plan = ReleaseAssetPlanner.Plan(dir, new[] { "**/*.exe", "*.msi", "**/*.txt" }, version);
        Check(plan.IsValid && plan.Assets.Count == 3, "asset plan collects nested and root files");
        var uploadAll = ReleaseAssetPlanner.Plan(dir, Array.Empty<string>(), version);
        Check(uploadAll.IsValid && uploadAll.Assets.Count == 3, "empty upload rules mean upload every product in the version directory");
        Check(plan.Assets.Single(a => a.AssetName == "App.exe").Size == 8, "asset plan records size");
        var missing = ReleaseAssetPlanner.Plan(dir, new[] { "*.zip" }, version);
        Check(!missing.IsValid && missing.MissingPatterns.Contains("*.zip"), "asset plan flags unmatched required pattern");
        var collisionDir = NewDir("asset-collision");
        Write(Path.Combine(collisionDir, "one", "dup.txt"), "a");
        Write(Path.Combine(collisionDir, "two", "dup.txt"), "b");
        var collision = ReleaseAssetPlanner.Plan(collisionDir, new[] { "**/*.txt" }, version);
        Check(!collision.IsValid && collision.Collisions.Count == 1, "asset plan catches GitHub filename collision");
        var remote = new List<RemoteReleaseAsset>
        {
            new() { Name = "App.exe", Size = 8 }, new() { Name = "extra.zip", Size = 5 },
        };
        var expected = new List<PlannedAsset>
        {
            new(Path.Combine(dir, "portable", "App.exe"), "App.exe", 8),
            new(Path.Combine(dir, "App-1.0.0-windows-installer.msi"), "App-1.0.0-windows-installer.msi", 11),
        };
        var comparison = ReleaseAssetPlanner.Compare(expected, remote);
        Check(comparison.Missing.Single() == "App-1.0.0-windows-installer.msi", "compare reports missing asset");
        Check(comparison.Extra.Single() == "extra.zip", "compare reports extra asset");
        Check(comparison.SizeMismatches.Count == 0, "compare matches equal size");
        remote[0].Size = 7;
        var mismatch = ReleaseAssetPlanner.Compare(expected, remote);
        Check(mismatch.SizeMismatches.Count == 1 && mismatch.SizeMismatches[0].Contains("App.exe"), "compare reports size mismatch");
        try { GitHubService.ValidateStableRelease(new ReleaseVersion(1, 0, 0, VersionStage.Beta, 1)); Check(false, "beta upload validation should throw"); }
        catch (GitHubException) { Check(true, "beta upload is blocked in GitHub layer"); }
        Check(GitHubService.ValidateStableRelease(new ReleaseVersion(1, 0, 0)) == "1.0.0", "stable release validation");
        return Task.CompletedTask;
    }

    private static async Task CleanupTests()
    {
        var workspace = NewDir("cleanup-workspace");
        var projectDir = Path.Combine(workspace, "CleanupApp");
        var version = new ReleaseVersion(1, 0, 0);
        var releaseDir = Path.Combine(projectDir, "releases", version.ToString());
        Write(Path.Combine(releaseDir, "portable", "App.exe"), "keep");
        Write(Path.Combine(releaseDir, "preexisting-extra.zip"), "old redundant");
        var before = ReleaseSnapshot.Capture(releaseDir);
        Write(Path.Combine(releaseDir, "owned.tmp"), "new temp");
        Write(Path.Combine(releaseDir, "locked.tmp"), "locked temp");
        Write(Path.Combine(releaseDir, "changed.tmp"), "will change");
        var project = new ProjectRecord
        {
            Id = "cleanup", Name = "CleanupApp", ProjectRoot = projectDir, RepositoryRoot = null,
            ReleaseFolder = "releases", Version = new VersionDecision { Adopted = version },
        };
        var policy = new ProjectPolicy { LocalKeep = new() { "portable/**" } };
        var fake = new FakeDisposer { LockedSuffix = "locked.tmp" };
        var service = new CleanupService(fake);
        try
        {
            await service.BuildPlanAsync(project, policy, version, before, remoteVerified: false);
            Check(false, "stable cleanup without remote verification should throw");
        }
        catch (InvalidOperationException) { Check(true, "stable cleanup blocked before remote verification"); }
        var formalPlan = await service.BuildPlanAsync(project, policy, version, before, remoteVerified: true);
        Check(formalPlan.Candidates.Count == 4, "formal plan offers all non-kept files");
        Check(formalPlan.Candidates.Single(c => c.RelativePath == "owned.tmp").IsOwnedByRun, "plan marks files created after snapshot");
        Check(!formalPlan.Candidates.Single(c => c.RelativePath == "preexisting-extra.zip").IsOwnedByRun, "plan distinguishes pre-existing redundant file");
        Check(formalPlan.Candidates.All(c => c.RelativePath != "portable/App.exe"), "LocalKeep files never become candidates");
        var betaVersionDir = Path.Combine(projectDir, "releases", "1.0.0beta1");
        Write(Path.Combine(betaVersionDir, "portable", "App.exe"), "keep beta");
        Write(Path.Combine(betaVersionDir, "preexisting-extra.zip"), "old beta extra");
        var betaBefore = ReleaseSnapshot.Capture(betaVersionDir);
        Write(Path.Combine(betaVersionDir, "owned.tmp"), "beta owned");
        var betaProject = new ProjectRecord
        {
            Id = "beta-cleanup", Name = "CleanupApp", ProjectRoot = projectDir, ReleaseFolder = "releases",
            Version = new VersionDecision { Adopted = new ReleaseVersion(1, 0, 0, VersionStage.Beta, 1) },
        };
        var betaV = new ReleaseVersion(1, 0, 0, VersionStage.Beta, 1);
        var betaPlan = await service.BuildPlanAsync(betaProject, policy, betaV, betaBefore, remoteVerified: false);
        Check(betaPlan.Candidates.Count == 1 && betaPlan.Candidates[0].RelativePath == "owned.tmp" && betaPlan.PreExistingNotOffered == 1, "beta cleanup only offers files produced by this run");

        // Change changed.tmp after preview; it must be skipped rather than disposed with stale approval.
        File.WriteAllText(Path.Combine(releaseDir, "changed.tmp"), "changed after preview");
        var selected = formalPlan.Candidates.Where(c => c.RelativePath is "owned.tmp" or "locked.tmp" or "changed.tmp").ToList();
        var result = await service.DisposeAsync(formalPlan, selected);
        Check(result.Items.Single(i => i.RelativePath == "owned.tmp").Outcome == CleanupItemOutcome.Cleaned, "owned file disposed via disposer");
        Check(result.Items.Single(i => i.RelativePath == "locked.tmp").Outcome == CleanupItemOutcome.SkippedLocked, "locked file skipped with rename/close suggestion");
        Check(result.Items.Single(i => i.RelativePath == "changed.tmp").Outcome == CleanupItemOutcome.SkippedChanged, "file changed after preview is skipped");
        Check(fake.Calls.SequenceEqual(new[] { "locked.tmp", "owned.tmp" }), "disposer attempted only locked + owned; changed file was never sent to disposer");
        Check(File.Exists(Path.Combine(releaseDir, "locked.tmp")) && File.Exists(Path.Combine(releaseDir, "changed.tmp")) && File.Exists(Path.Combine(releaseDir, "portable", "App.exe")), "skipped and kept files remain");
        Check(!File.Exists(Path.Combine(releaseDir, "owned.tmp")), "cleaned file is gone from fixture release dir");
    }

    private static async Task CommandTests()
    {
        var runner = new CommandRunner();
        var lines = new List<LogLine>();
        var sanitizer = new LogSanitizer();
        var cwd = NewDir("command-cwd");
        var spec = new CommandSpec { File = "cmd.exe", Arguments = new List<string> { "/d", "/s", "/c", "echo hello & echo password=fixture-password-123 & exit /b 0" }, WorkingDirectory = cwd };
        var ok = await runner.RunAsync(spec, sanitizer, line => { lock (lines) lines.Add(line); });
        Check(ok.Success && ok.Started && ok.ExitCode == 0, "command runner success + exit code");
        var combined = string.Join("\n", lines.Select(l => l.Text));
        Check(combined.Contains("hello"), "command runner streams stdout");
        Check(!combined.Contains("fixture-password-123") && combined.Contains("password=***"), "streamed password is masked before callback");
        var failure = await runner.RunAsync(new CommandSpec { File = "cmd.exe", Arguments = new List<string> { "/d", "/s", "/c", "exit /b 7" }, WorkingDirectory = cwd }, sanitizer, null);
        Check(failure.Started && failure.ExitCode == 7 && !failure.Success, "non-zero exit code reported and marked failure");
        var missing = await runner.RunAsync(new CommandSpec { File = "ReleaseDeck-command-that-does-not-exist.exe", WorkingDirectory = cwd }, sanitizer, null);
        Check(!missing.Started && missing.StartError is not null, "missing executable fails cleanly without throwing");

        var project = new ProjectRecord { ProjectRoot = cwd, Name = "CmdProject", ReleaseFolder = "releases", RepositoryRoot = cwd };
        var version = new ReleaseVersion(2, 3, 4);
        var specResolved = CommandTemplateEngine.Resolve(new CommandTemplate { File = "cmd.exe", Arguments = "/d /c echo \"{projectRoot}\" {version} \"{releaseDir}\"" }, "Build", project, version);
        Check(specResolved.Arguments.Contains(version.ToString()) && specResolved.Display.Contains("cmd.exe"), "command template expands placeholders");
        try { CommandTemplateEngine.Resolve(new CommandTemplate { File = "cmd.exe", Arguments = "{unknownThing}" }, "Build", project, version); Check(false, "unknown placeholder should throw"); }
        catch (InvalidOperationException) { Check(true, "unknown placeholder rejected"); }
        try { CommandTemplateEngine.Resolve(new CommandTemplate { File = "cmd.exe", Arguments = "\"unterminated" }, "Build", project, version); Check(false, "unbalanced quote should throw"); }
        catch (FormatException) { Check(true, "unbalanced quotes rejected before execution"); }
    }

    private static async Task RunAndNotificationTests()
    {
        var store = new RunStore(NewDir("runs"));
        var project = new ProjectRecord { Id = "p", Name = "RunStoreApp", ProjectRoot = _root, ReleaseFolder = "releases" };
        var run = store.Create(project, new ReleaseVersion(1, 0, 0, VersionStage.Beta, 1), "owner/repo", "v1.0.0beta1");
        Check(run.Steps.Count == 5 && run.Steps[1].Kind == PublishStepKind.PrepareArtifacts &&
              run.Steps.All(s => s.Kind is not (PublishStepKind.Build or PublishStepKind.Package or PublishStepKind.Cleanup)) &&
              run.Outcome == RunOutcome.InProgress && Directory.Exists(store.GetRunDirectory(run.Id)),
            "run created with five steps (no build/package/cleanup UI) and app-data directory");
        run.Steps[0].Status = PublishStepStatus.Done;
        run.Steps[0].Summary = "ok";
        store.Save(run);
        var loaded = store.LoadAll().Single();
        Check(loaded.Steps[0].Status == PublishStepStatus.Done && loaded.Tag == "v1.0.0beta1" && loaded.IsPrerelease, "run record persists steps and version metadata");
        var again = store.Create(project, new ReleaseVersion(1, 0, 0, VersionStage.Beta, 1), null, null);
        Check(again.Id != run.Id && store.LoadAll().Count == 2, "run ids unique on collision");
        var chinese = store.Create(new ProjectRecord { Id = "student-id-1234", Name = "学生管理系统", ProjectRoot = _root }, new ReleaseVersion(2, 0, 0), null, null);
        Check(chinese.Id.All(c => c <= 0x7F) && store.Load(chinese.Id)?.ProjectName == "学生管理系统", "non-ASCII project name gets an ASCII-safe run id and still persists");

        var remoteCache = new RemoteCache();
        remoteCache.Repos["owner/repo"] = new RemoteRepoSnapshot
        {
            Repo = "owner/repo",
            FetchedAtUtc = DateTimeOffset.UtcNow,
            Releases = new List<RemoteReleaseSummary>
            {
                new() { TagName = "v2.4.0", Draft = false, PublishedAtUtc = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero) },
                new() { TagName = "v2.5.0beta1", Draft = false, PublishedAtUtc = new DateTimeOffset(2026, 2, 1, 0, 0, 0, TimeSpan.Zero) },
                new() { TagName = "v2.6.0", Draft = true, PublishedAtUtc = null },
            },
        };
        var p = new ProjectRecord
        {
            Id = "remote", Name = "RemoteApp", GitHubRepository = "owner/repo",
            Version = new VersionDecision { Adopted = new ReleaseVersion(2, 4, 0) },
        };
        RemoteCacheProjector.Apply(p, remoteCache, "v{version}");
        Check(p.RemoteLatestStable?.ToString() == "2.4.0" && p.RemoteLatestPublishedAtUtc?.Year == 2026 && p.RemoteCurrentPublishedAtUtc is not null, "remote cache projects stable release + publish time");
        Check(p.RemoteLatestPublishedAtUtc?.Month == 2, "latest published time uses newest published release including prerelease");
        Check(p.RemoteLatestTag == "v2.4.0", "remote latest tag only from stable releases");
        await Task.CompletedTask;
    }

    private sealed class FakeDisposer : IFileDisposer
    {
        public string? LockedSuffix { get; init; }
        public List<string> Calls { get; } = new();

        public void DisposeFile(string path)
        {
            var name = Path.GetFileName(path);
            Calls.Add(name);
            if (LockedSuffix is not null && name.EndsWith(LockedSuffix, StringComparison.OrdinalIgnoreCase))
                throw new FileDisposalException("simulated sharing violation", 0x20);
            File.Delete(path);
        }
    }
}
