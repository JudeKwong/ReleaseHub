using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ReleaseDeck.Core;

public enum GlassStyle
{
    Natural,
    Subtle,
    Crystal,
}

public sealed class AppearanceConfig
{
    public bool GlassEnabled { get; set; } = true;
    public GlassStyle GlassStyle { get; set; } = GlassStyle.Natural;
}

public sealed class NotificationConfig
{
    public bool WindowsToastEnabled { get; set; } = true;
    public bool WinIslandEnabled { get; set; }
    public int WinIslandPort { get; set; } = 9840;
    public string WinIslandTokenEnvironmentVariable { get; set; } = "RELEASEDECK_WINISLANDS_TOKEN";
}

public sealed class CommandTemplate
{
    public string File { get; set; } = "";
    public string Arguments { get; set; } = "";

    public bool IsConfigured => !string.IsNullOrWhiteSpace(File);
}

public sealed class ProjectPolicy
{
    public string? DisplayName { get; set; }
    public string? Repository { get; set; }
    public string ReleaseFolder { get; set; } = "releases";
    public string? WorkingDirectory { get; set; }
    /// <summary>Relative globs inside releases/&lt;version&gt;/. Each pattern must match at least one file.</summary>
    public List<string> LocalKeep { get; set; } = new();
    /// <summary>Relative globs inside releases/&lt;version&gt;/. Empty means upload every product in the version folder.</summary>
    public List<string> RemoteAssets { get; set; } = new();
    public CommandTemplate Build { get; set; } = new();
    public CommandTemplate Package { get; set; } = new();
    public string? ChangelogPath { get; set; }
    public string TagTemplate { get; set; } = "v{version}";
    public string ChangelogHeadingTemplate { get; set; } = "## {version} · {date}";
    public string? WebsiteStatus { get; set; }
    public string? StoreStatus { get; set; }
    public string? AmoStatus { get; set; }

    public bool HasCleanupPolicy => LocalKeep.Any(x => !string.IsNullOrWhiteSpace(x));
}

public sealed class AppConfig
{
    public int SchemaVersion { get; set; } = 1;
    public List<string> ScanRoots { get; set; } = new();
    public List<string> ExtraProjectPaths { get; set; } = new();
    public List<string> IgnoredPaths { get; set; } = new();
    public List<string> RemovedPaths { get; set; } = new();
    public Dictionary<string, ProjectPolicy> Projects { get; set; } = new();
    public AppearanceConfig Appearance { get; set; } = new();
    public NotificationConfig Notifications { get; set; } = new();

    public ProjectPolicy FindPolicy(string projectRoot)
    {
        foreach (var pair in Projects)
        {
            if (PathUtil.EqualsPath(pair.Key, projectRoot))
                return pair.Value;
        }
        return new ProjectPolicy();
    }

    public bool TryFindPolicy(string projectRoot, out ProjectPolicy policy)
    {
        foreach (var pair in Projects)
        {
            if (PathUtil.EqualsPath(pair.Key, projectRoot))
            {
                policy = pair.Value;
                return true;
            }
        }
        policy = new ProjectPolicy();
        return false;
    }

    public ProjectPolicy GetOrAddPolicy(string projectRoot)
    {
        foreach (var pair in Projects)
        {
            if (PathUtil.EqualsPath(pair.Key, projectRoot))
                return pair.Value;
        }
        var policy = new ProjectPolicy();
        Projects[PathUtil.NormalizeDirectory(projectRoot)] = policy;
        return policy;
    }

    public bool IsIgnored(string path) => IgnoredPaths.Any(x => PathUtil.EqualsPath(x, path));
    public bool IsRemoved(string path) => RemovedPaths.Any(x => PathUtil.EqualsPath(x, path));

    public void Normalize()
    {
        SchemaVersion = 1;
        ScanRoots ??= new();
        ExtraProjectPaths ??= new();
        IgnoredPaths ??= new();
        RemovedPaths ??= new();
        Projects ??= new();
        Appearance ??= new();
        Notifications ??= new();

        ScanRoots = CleanPaths(ScanRoots);
        ExtraProjectPaths = CleanPaths(ExtraProjectPaths);
        IgnoredPaths = CleanPaths(IgnoredPaths);
        RemovedPaths = CleanPaths(RemovedPaths);
        Notifications.WinIslandPort = Math.Clamp(Notifications.WinIslandPort, 1, 65535);
        if (string.IsNullOrWhiteSpace(Notifications.WinIslandTokenEnvironmentVariable))
            Notifications.WinIslandTokenEnvironmentVariable = "RELEASEDECK_WINISLANDS_TOKEN";

        foreach (var policy in Projects.Values)
        {
            policy.ReleaseFolder = string.IsNullOrWhiteSpace(policy.ReleaseFolder) ? "releases" : policy.ReleaseFolder.Trim();
            policy.TagTemplate = string.IsNullOrWhiteSpace(policy.TagTemplate) ? "v{version}" : policy.TagTemplate.Trim();
            policy.ChangelogHeadingTemplate = string.IsNullOrWhiteSpace(policy.ChangelogHeadingTemplate)
                ? "## {version} · {date}"
                : policy.ChangelogHeadingTemplate.Trim();
            policy.WebsiteStatus = NullIfWhite(policy.WebsiteStatus);
            policy.StoreStatus = NullIfWhite(policy.StoreStatus);
            policy.AmoStatus = NullIfWhite(policy.AmoStatus);
            policy.LocalKeep = CleanPatterns(policy.LocalKeep);
            policy.RemoteAssets = CleanPatterns(policy.RemoteAssets);
            policy.Build ??= new();
            policy.Package ??= new();
        }
    }

    private static List<string> CleanPaths(IEnumerable<string> paths) =>
        paths.Where(p => !string.IsNullOrWhiteSpace(p))
            .Select(p => PathUtil.NormalizeDirectory(Environment.ExpandEnvironmentVariables(p.Trim())))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

    private static List<string> CleanPatterns(IEnumerable<string> patterns) =>
        patterns.Where(p => !string.IsNullOrWhiteSpace(p))
            .Select(p => p.Trim().Replace('\\', '/'))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

    private static string? NullIfWhite(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();
}

public static class JsonDefaults
{
    public static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter() },
    };

    public static readonly JsonSerializerOptions Compact = new()
    {
        WriteIndented = false,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter() },
    };
}

public sealed class ConfigLoadResult
{
    public required AppConfig Config { get; init; }
    public string? Warning { get; init; }
    public bool Created { get; init; }
}

public sealed class ConfigStore
{
    public ConfigStore(string baseDirectory)
    {
        BaseDirectory = Path.GetFullPath(baseDirectory);
        ConfigPath = Path.Combine(BaseDirectory, "config.json");
        CacheDirectory = Path.Combine(BaseDirectory, "cache");
        RunsDirectory = Path.Combine(BaseDirectory, "runs");
        LogsDirectory = Path.Combine(BaseDirectory, "logs");
    }

    public string BaseDirectory { get; }
    public string ConfigPath { get; }
    public string CacheDirectory { get; }
    public string RunsDirectory { get; }
    public string LogsDirectory { get; }

    public ConfigLoadResult LoadOrCreate()
    {
        Directory.CreateDirectory(BaseDirectory);
        if (!File.Exists(ConfigPath))
        {
            var fresh = new AppConfig();
            var defaultRoot = Environment.GetEnvironmentVariable("RELEASEDECK_DEFAULT_ROOT");
            if (string.IsNullOrWhiteSpace(defaultRoot))
            {
                var conventional = @"E:\MyFiles\Program";
                if (Directory.Exists(conventional))
                    defaultRoot = conventional;
            }
            if (!string.IsNullOrWhiteSpace(defaultRoot) && Directory.Exists(defaultRoot))
                fresh.ScanRoots.Add(PathUtil.NormalizeDirectory(defaultRoot));
            fresh.Normalize();
            Save(fresh);
            return new ConfigLoadResult { Config = fresh, Created = true };
        }

        try
        {
            var json = File.ReadAllText(ConfigPath, Encoding.UTF8);
            var config = JsonSerializer.Deserialize<AppConfig>(json, JsonDefaults.Options)
                         ?? throw new JsonException("配置内容为空。");
            config.Normalize();
            return new ConfigLoadResult { Config = config };
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            var backup = ConfigPath + ".invalid-" + DateTime.Now.ToString("yyyyMMdd-HHmmss");
            try { File.Copy(ConfigPath, backup, overwrite: false); } catch { /* keep original untouched */ }
            var fresh = new AppConfig();
            fresh.Normalize();
            Save(fresh);
            return new ConfigLoadResult
            {
                Config = fresh,
                Warning = $"配置文件无法读取，已在应用数据目录备份原文件并创建新配置：{ex.Message}",
            };
        }
    }

    public void Save(AppConfig config)
    {
        config.Normalize();
        Directory.CreateDirectory(BaseDirectory);
        AtomicFile.WriteAllText(ConfigPath, JsonSerializer.Serialize(config, JsonDefaults.Options), new UTF8Encoding(false));
    }
}

public sealed class CatalogStore
{
    private readonly string _path;

    public CatalogStore(string cacheDirectory)
    {
        _path = Path.Combine(cacheDirectory, "catalog.json");
    }

    public ProjectCatalog? Load()
    {
        try
        {
            if (!File.Exists(_path)) return null;
            var catalog = JsonSerializer.Deserialize<ProjectCatalog>(File.ReadAllText(_path, Encoding.UTF8), JsonDefaults.Options);
            if (catalog is not null) catalog.FromCache = true;
            return catalog;
        }
        catch
        {
            return null;
        }
    }

    public void Save(ProjectCatalog catalog)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        AtomicFile.WriteAllText(_path, JsonSerializer.Serialize(catalog, JsonDefaults.Options), new UTF8Encoding(false));
    }
}

public sealed class RemoteCacheStore
{
    private readonly string _path;

    public RemoteCacheStore(string cacheDirectory)
    {
        _path = Path.Combine(cacheDirectory, "remote.json");
    }

    public RemoteCache Load()
    {
        try
        {
            if (!File.Exists(_path)) return new RemoteCache();
            return JsonSerializer.Deserialize<RemoteCache>(File.ReadAllText(_path, Encoding.UTF8), JsonDefaults.Options) ?? new RemoteCache();
        }
        catch
        {
            return new RemoteCache();
        }
    }

    public void Save(RemoteCache cache)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        AtomicFile.WriteAllText(_path, JsonSerializer.Serialize(cache, JsonDefaults.Options), new UTF8Encoding(false));
    }
}

public static class AtomicFile
{
    public static void WriteAllText(string path, string content, Encoding encoding)
    {
        var directory = Path.GetDirectoryName(path) ?? throw new IOException("目标文件没有有效目录。");
        Directory.CreateDirectory(directory);
        var temp = Path.Combine(directory, "." + Path.GetFileName(path) + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp");
        try
        {
            File.WriteAllText(temp, content, encoding);
            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            try { if (File.Exists(temp)) File.Delete(temp); } catch { /* best-effort cleanup of our own temp file */ }
        }
    }
}
