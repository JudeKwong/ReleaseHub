using System.Text.Json;
using System.Text.Json.Serialization;

// A strictly local offline stand-in for the small gh surface ReleaseDeck uses in diagnostics.
// It never contacts GitHub. State lives in FAKE_GH_STATE.
var statePath = Environment.GetEnvironmentVariable("FAKE_GH_STATE");
if (string.IsNullOrWhiteSpace(statePath))
{
    Console.Error.WriteLine("FAKE_GH_STATE is not set");
    return 2;
}
var options = new JsonSerializerOptions
{
    PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    PropertyNameCaseInsensitive = true,
    WriteIndented = true,
};
var state = JsonSerializer.Deserialize<FakeState>(File.ReadAllText(statePath), options) ?? new FakeState();

int Fail(string message, int code = 1)
{
    Console.Error.WriteLine("gh: " + message);
    return code;
}

void Save() => File.WriteAllText(statePath, JsonSerializer.Serialize(state, options));

if (args.Length >= 2 && args[0] == "auth" && args[1] == "status")
{
    Console.WriteLine("github.com\n  ✓ Logged in to github.com account fake-qa (FAKE_GH_STATE)");
    return 0;
}

if (args.Length >= 2 && args[0] == "api")
{
    var method = "GET";
    var endpoint = "";
    var draftFalse = false;
    for (var i = 1; i < args.Length; i++)
    {
        if (args[i] == "--method" && i + 1 < args.Length) method = args[++i].ToUpperInvariant();
        else if (args[i] == "-F" && i + 1 < args.Length) { if (args[i + 1] == "draft=false") draftFalse = true; i++; }
        else if (args[i] == "-f" || args[i] == "-H") i++;
        else if (args[i].Contains("repos/", StringComparison.Ordinal)) endpoint = args[i];
    }
    if (endpoint.Length == 0) return Fail("no API endpoint found", 2);
    var repoSlug = string.Join('/', endpoint.Split('/').Skip(1).Take(2));
    if (method == "GET" && endpoint.Contains("/releases?per_page=", StringComparison.Ordinal) || endpoint.EndsWith("/releases", StringComparison.Ordinal))
    {
        Console.WriteLine(JsonSerializer.Serialize(state.Releases.Select(ToApi), options));
        return 0;
    }
    if (method == "GET" && endpoint.Contains("/releases/tags/", StringComparison.Ordinal))
    {
        var tag = Uri.UnescapeDataString(endpoint[(endpoint.IndexOf("/releases/tags/", StringComparison.Ordinal) + "/releases/tags/".Length)..]);
        var release = state.Releases.FirstOrDefault(r => r.TagName == tag);
        if (release is null) return Fail("Not Found (HTTP 404)");
        Console.WriteLine(JsonSerializer.Serialize(ToApi(release), options));
        return 0;
    }
    if (method == "GET" && endpoint.Contains("/git/ref/tags/", StringComparison.Ordinal))
    {
        var tag = Uri.UnescapeDataString(endpoint[(endpoint.IndexOf("/git/ref/tags/", StringComparison.Ordinal) + "/git/ref/tags/".Length)..]);
        if (!state.Tags.Contains(tag, StringComparer.Ordinal)) return Fail("Not Found (HTTP 404)");
        Console.WriteLine(JsonSerializer.Serialize(new Dictionary<string, object?> { ["ref"] = "refs/tags/" + tag, ["object"] = new Dictionary<string, string> { ["sha"] = new string('a', 40), ["type"] = "commit" } }, options));
        return 0;
    }
    if (method == "PATCH" && endpoint.Contains("/releases/", StringComparison.Ordinal) && draftFalse)
    {
        var idText = endpoint[(endpoint.LastIndexOf('/') + 1)..];
        if (!long.TryParse(idText, out var id)) return Fail("bad release id", 2);
        var release = state.Releases.FirstOrDefault(r => r.Id == id);
        if (release is null) return Fail("Not Found (HTTP 404)");
        release.Draft = false;
        release.PublishedAt = DateTimeOffset.UtcNow.ToString("O");
        Save();
        Console.WriteLine(JsonSerializer.Serialize(ToApi(release), options));
        return 0;
    }
    return Fail("unsupported fake api request: " + method + " " + endpoint, 2);
}

if (args.Length >= 2 && args[0] == "release" && args[1] == "create")
{
    if (Environment.GetEnvironmentVariable("FAKE_GH_FAIL_CREATE") == "1")
        return Fail("simulated upload failure");
    string? repo = null, title = null, notesFile = null;
    var draft = false;
    var verifyTag = false;
    var positional = new List<string>();
    for (var i = 2; i < args.Length; i++)
    {
        var arg = args[i];
        switch (arg)
        {
            case "--repo": repo = args[++i]; break;
            case "--title": title = args[++i]; break;
            case "--notes-file": notesFile = args[++i]; break;
            case "--draft": draft = true; break;
            case "--verify-tag": verifyTag = true; break;
            default:
                if (arg.StartsWith("--", StringComparison.Ordinal)) return Fail("unsupported flag " + arg, 2);
                positional.Add(arg);
                break;
        }
    }
    if (positional.Count == 0) return Fail("missing tag", 2);
    var tag = positional[0];
    var assetPaths = positional.Skip(1).ToList();
    if (notesFile is null || !File.Exists(notesFile)) return Fail("notes file missing", 2);
    if (repo != state.Repo) return Fail($"repository mismatch: {repo} != {state.Repo}", 2);
    if (verifyTag && !state.Tags.Contains(tag, StringComparer.Ordinal)) return Fail("tag not found on remote; --verify-tag aborted");
    if (state.Releases.Any(r => r.TagName == tag)) return Fail("a release for this tag already exists");
    var release = new FakeRelease
    {
        Id = state.NextId++,
        TagName = tag,
        Name = title ?? tag,
        Draft = draft,
        HtmlUrl = $"https://github.com/{repo}/releases/tag/{tag}",
        CreatedAt = DateTimeOffset.UtcNow.ToString("O"),
        PublishedAt = draft ? null : DateTimeOffset.UtcNow.ToString("O"),
    };
    foreach (var path in assetPaths)
    {
        if (!File.Exists(path)) return Fail("asset file missing: " + path);
        var name = Path.GetFileName(path);
        if (name == state.InjectMissingAsset) continue;
        release.Assets.Add(new FakeAsset { Name = name, Size = new FileInfo(path).Length });
    }
    if (!string.IsNullOrWhiteSpace(state.InjectExtraAsset))
        release.Assets.Add(new FakeAsset { Name = state.InjectExtraAsset, Size = 123 });
    state.Releases.Add(release);
    Save();
    Console.WriteLine(release.HtmlUrl);
    return 0;
}

Console.Error.WriteLine("fake gh: unsupported command: " + string.Join(' ', args));
return 2;

static object ToApi(FakeRelease r) => new Dictionary<string, object?>
{
    ["id"] = r.Id,
    ["html_url"] = r.HtmlUrl,
    ["tag_name"] = r.TagName,
    ["name"] = r.Name,
    ["draft"] = r.Draft,
    ["prerelease"] = r.Prerelease,
    ["created_at"] = r.CreatedAt,
    ["published_at"] = r.PublishedAt,
    ["assets"] = r.Assets.Select(a => new Dictionary<string, object?> { ["name"] = a.Name, ["size"] = a.Size }).ToArray(),
};

internal sealed class FakeState
{
    public string Repo { get; set; } = "owner/repo";
    public List<string> Tags { get; set; } = new();
    public List<FakeRelease> Releases { get; set; } = new();
    public long NextId { get; set; } = 101;
    public string? InjectMissingAsset { get; set; }
    public string? InjectExtraAsset { get; set; }
}

internal sealed class FakeRelease
{
    public long Id { get; set; }
    public string HtmlUrl { get; set; } = "";
    public string TagName { get; set; } = "";
    public string Name { get; set; } = "";
    public bool Draft { get; set; }
    public bool Prerelease { get; set; }
    public string? CreatedAt { get; set; }
    public string? PublishedAt { get; set; }
    public List<FakeAsset> Assets { get; set; } = new();
}

internal sealed class FakeAsset
{
    public string Name { get; set; } = "";
    public long Size { get; set; }
}
