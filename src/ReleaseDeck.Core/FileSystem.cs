using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace ReleaseDeck.Core;

public static class PathUtil
{
    public static string NormalizeDirectory(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return "";
        var expanded = Environment.ExpandEnvironmentVariables(path.Trim().Trim('"'));
        var full = Path.GetFullPath(expanded);
        var root = Path.GetPathRoot(full);
        return string.Equals(full, root, StringComparison.OrdinalIgnoreCase)
            ? full
            : Path.TrimEndingDirectorySeparator(full);
    }

    public static string NormalizeFile(string path)
    {
        return Path.GetFullPath(Environment.ExpandEnvironmentVariables(path.Trim().Trim('"')));
    }

    public static bool EqualsPath(string? left, string? right)
    {
        if (string.IsNullOrWhiteSpace(left) || string.IsNullOrWhiteSpace(right))
            return false;
        return string.Equals(NormalizeDirectory(left), NormalizeDirectory(right), StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsInsideDirectory(string path, string directory, bool allowEqual = false)
    {
        var fullPath = Path.GetFullPath(path);
        var fullDir = NormalizeDirectory(directory);
        if (EqualsPath(fullPath, fullDir))
            return allowEqual;
        var prefix = fullDir.EndsWith(Path.DirectorySeparatorChar) ? fullDir : fullDir + Path.DirectorySeparatorChar;
        return fullPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }

    public static string RelativePath(string root, string path)
    {
        return Path.GetRelativePath(root, path).Replace('\\', '/');
    }

    public static string ToDisplayPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "";
        return path.Replace('\\', '/');
    }

    public static string Shorten(string text, int max)
    {
        if (string.IsNullOrEmpty(text) || text.Length <= max) return text;
        return text[..Math.Max(0, max - 1)] + "…";
    }
}

/// <summary>A small relative glob matcher: * stays in one segment, ** crosses folders, ? is one character.</summary>
public sealed class RelativeGlob
{
    private readonly Regex _regex;

    public RelativeGlob(string pattern)
    {
        Pattern = NormalizePattern(pattern);
        _regex = new Regex("^" + ToRegex(Pattern) + "$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);
    }

    public string Pattern { get; }

    public bool IsMatch(string relativePath)
    {
        var candidate = relativePath.Replace('\\', '/').TrimStart('/');
        return _regex.IsMatch(candidate);
    }

    public static string NormalizePattern(string pattern)
    {
        var value = pattern.Trim().Replace('\\', '/');
        while (value.StartsWith("./", StringComparison.Ordinal)) value = value[2..];
        return value.TrimStart('/');
    }

    private static string ToRegex(string pattern)
    {
        if (pattern.EndsWith('/'))
            pattern += "**";
        var sb = new StringBuilder();
        for (var i = 0; i < pattern.Length; i++)
        {
            var c = pattern[i];
            if (c == '*')
            {
                if (i + 1 < pattern.Length && pattern[i + 1] == '*')
                {
                    i++;
                    if (i + 1 < pattern.Length && pattern[i + 1] == '/')
                    {
                        i++;
                        sb.Append("(?:.*/)?");
                    }
                    else
                    {
                        sb.Append(".*");
                    }
                }
                else
                {
                    sb.Append("[^/]*");
                }
            }
            else if (c == '?')
            {
                sb.Append("[^/]");
            }
            else
            {
                sb.Append(Regex.Escape(c.ToString()));
            }
        }
        return sb.ToString();
    }
}

public static class GlobSet
{
    public static bool IsMatch(IEnumerable<string> patterns, string relativePath)
    {
        foreach (var raw in patterns)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            if (new RelativeGlob(raw).IsMatch(relativePath))
                return true;
        }
        return false;
    }

    public static List<string> ExpandVersion(IEnumerable<string> patterns, ReleaseVersion version)
    {
        var text = version.ToString();
        return patterns.Select(p => p.Replace("{version}", text, StringComparison.OrdinalIgnoreCase)).ToList();
    }
}

public static class SafeFileWalker
{
    public static readonly HashSet<string> DefaultSkippedDirectories = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", "node_modules", "bin", "obj", ".build", ".artifacts", ".wrangler", ".playwright",
        ".playwright-cli", "coverage", "dist", "out", ".next", ".nuget", "TestResults", ".vs",
        "build", "output",
    };

    public static IEnumerable<string> EnumerateFiles(
        string root,
        int maxDepth,
        IReadOnlySet<string>? skippedDirectories = null,
        Func<string, bool>? skipDirectory = null)
    {
        if (!Directory.Exists(root))
            yield break;

        var queue = new Queue<(string Path, int Depth)>();
        queue.Enqueue((PathUtil.NormalizeDirectory(root), 0));
        var skip = skippedDirectories ?? DefaultSkippedDirectories;

        while (queue.Count > 0)
        {
            var (directory, depth) = queue.Dequeue();
            string[] files;
            try { files = Directory.GetFiles(directory); }
            catch { continue; }

            foreach (var file in files)
            {
                try
                {
                    var attributes = File.GetAttributes(file);
                    if ((attributes & FileAttributes.ReparsePoint) != 0)
                        continue;
                }
                catch { continue; }
                yield return file;
            }

            if (depth >= maxDepth)
                continue;

            string[] children;
            try { children = Directory.GetDirectories(directory); }
            catch { continue; }
            foreach (var child in children)
            {
                try
                {
                    var info = new DirectoryInfo(child);
                    if ((info.Attributes & FileAttributes.ReparsePoint) != 0)
                        continue;
                    if (skip.Contains(info.Name))
                        continue;
                    if (skipDirectory is not null && skipDirectory(info.FullName))
                        continue;
                    queue.Enqueue((info.FullName, depth + 1));
                }
                catch { /* an unreadable nested directory must not fail the whole scan */ }
            }
        }
    }

    public static IEnumerable<string> EnumerateDirectories(string root, int maxDepth, IReadOnlySet<string>? skippedDirectories = null)
    {
        if (!Directory.Exists(root))
            yield break;
        var queue = new Queue<(string Path, int Depth)>();
        queue.Enqueue((PathUtil.NormalizeDirectory(root), 0));
        var skip = skippedDirectories ?? DefaultSkippedDirectories;
        while (queue.Count > 0)
        {
            var (directory, depth) = queue.Dequeue();
            string[] children;
            try { children = Directory.GetDirectories(directory); }
            catch { continue; }
            foreach (var child in children)
            {
                DirectoryInfo info;
                try
                {
                    info = new DirectoryInfo(child);
                    if ((info.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                }
                catch { continue; }
                if (skip.Contains(info.Name)) continue;
                if (depth + 1 <= maxDepth)
                {
                    yield return child;
                    queue.Enqueue((child, depth + 1));
                }
            }
        }
    }
}

public sealed record FileStamp(string RelativePath, long Size, long LastWriteUtcTicks);

public static class ReleaseSnapshot
{
    public static Dictionary<string, FileStamp> Capture(string releaseDirectory)
    {
        var result = new Dictionary<string, FileStamp>(StringComparer.OrdinalIgnoreCase);
        if (!Directory.Exists(releaseDirectory))
            return result;
        foreach (var file in SafeFileWalker.EnumerateFiles(releaseDirectory, 64, new HashSet<string>(StringComparer.OrdinalIgnoreCase)))
        {
            try
            {
                var info = new FileInfo(file);
                var relative = PathUtil.RelativePath(releaseDirectory, file);
                result[relative] = new FileStamp(relative, info.Length, info.LastWriteTimeUtc.Ticks);
            }
            catch { /* best-effort snapshot; candidate checks repeat later */ }
        }
        return result;
    }

    public static bool WasCreatedOrChanged(Dictionary<string, FileStamp> before, string releaseDirectory, string file)
    {
        var relative = PathUtil.RelativePath(releaseDirectory, file);
        if (!before.TryGetValue(relative, out var stamp))
            return true;
        try
        {
            var info = new FileInfo(file);
            return info.Length != stamp.Size || info.LastWriteTimeUtc.Ticks != stamp.LastWriteUtcTicks;
        }
        catch
        {
            return false;
        }
    }
}

public static class FileHash
{
    public static async Task<string> Sha256Async(string path, CancellationToken cancellationToken = default)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1024 * 128, useAsync: true);
        var hash = await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    public static string Sha256(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }

    public static string Sha256Text(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();
}
