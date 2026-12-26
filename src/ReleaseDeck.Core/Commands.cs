using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace ReleaseDeck.Core;

public sealed record LogLine(DateTimeOffset Timestamp, string Stream, string Text);

public sealed class RunLogWriter : IDisposable
{
    private readonly StreamWriter _writer;
    private readonly object _gate = new();
    private bool _disposed;

    public RunLogWriter(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        _writer = new StreamWriter(new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read), new UTF8Encoding(false))
        {
            AutoFlush = true,
        };
    }

    public void Append(LogLine line)
    {
        lock (_gate)
        {
            if (_disposed) return;
            _writer.WriteLine($"[{line.Timestamp:HH:mm:ss}] [{(line.Stream == "err" ? "ERR" : "OUT")}] {line.Text}");
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _writer.Dispose();
        }
    }
}

/// <summary>
/// Redacts credentials before a log line is shown or persisted. Raw process output only lives
/// in memory long enough to be passed through this sanitizer.
/// </summary>
public sealed class LogSanitizer
{
    private static readonly Regex[] Rules =
    {
        new(@"(?i)(-----BEGIN [A-Z0-9 ]*PRIVATE KEY-----)(?:.*?)(-----END [A-Z0-9 ]*PRIVATE KEY-----)?", RegexOptions.CultureInvariant | RegexOptions.Compiled),
        new(@"(?<![\w-])sk-[A-Za-z0-9_-]{8,}", RegexOptions.CultureInvariant | RegexOptions.Compiled),
        new(@"(?<![A-Za-z0-9])(?:gh[pousr]_[A-Za-z0-9]{12,}|github_pat_[A-Za-z0-9_]{20,})", RegexOptions.CultureInvariant | RegexOptions.Compiled),
        new(@"(?<![A-Z0-9])AKIA[0-9A-Z]{12,}(?![A-Z0-9])", RegexOptions.CultureInvariant | RegexOptions.Compiled),
        new(@"AIza[0-9A-Za-z_-]{20,}", RegexOptions.CultureInvariant | RegexOptions.Compiled),
        new(@"xox[baprs]-[A-Za-z0-9-]{10,}", RegexOptions.CultureInvariant | RegexOptions.Compiled),
        new(@"(?i)(\bBearer\s+)[A-Za-z0-9._~+/\-=]{8,}", RegexOptions.CultureInvariant | RegexOptions.Compiled),
        new(@"(?i)(\b(?:api[_-]?key|apikey|client[_-]?secret|secret|access[_-]?token|auth[_-]?token|password|passwd|token|authorization)\b\s*[:=]\s*[""']?)[^\s""',;}\]]+", RegexOptions.CultureInvariant | RegexOptions.Compiled),
        new(@"(?i)([?&](?:access_token|token|api_key|apikey|secret|password)=)[^&\s]+", RegexOptions.CultureInvariant | RegexOptions.Compiled),
        new(@"(?i)(https?://)[^/\s:@]+:[^/\s@]+@", RegexOptions.CultureInvariant | RegexOptions.Compiled),
    };

    private readonly string[] _knownSecrets;
    private bool _inPrivateKeyBlock;

    public LogSanitizer(IEnumerable<string>? extraSecrets = null)
    {
        var values = new List<string>();
        foreach (var name in new[] { "GH_TOKEN", "GITHUB_TOKEN", "RELEASEDECK_WINISLANDS_TOKEN", "WINISLANDS_TOKEN" })
        {
            var value = Environment.GetEnvironmentVariable(name);
            if (!string.IsNullOrWhiteSpace(value) && value.Length >= 6)
                values.Add(value);
        }
        if (extraSecrets is not null)
        {
            foreach (var value in extraSecrets)
                if (!string.IsNullOrWhiteSpace(value) && value.Length >= 4)
                    values.Add(value);
        }
        _knownSecrets = values.Distinct(StringComparer.Ordinal).OrderByDescending(v => v.Length).ToArray();
    }

    public string Sanitize(string? line)
    {
        if (string.IsNullOrEmpty(line)) return "";
        var text = line;
        if (_inPrivateKeyBlock)
        {
            if (text.Contains("PRIVATE KEY-----", StringComparison.OrdinalIgnoreCase) &&
                text.Contains("END", StringComparison.OrdinalIgnoreCase))
                _inPrivateKeyBlock = false;
            return "[私钥块已打码]";
        }
        if (text.Contains("BEGIN", StringComparison.OrdinalIgnoreCase) &&
            text.Contains("PRIVATE KEY-----", StringComparison.OrdinalIgnoreCase))
        {
            _inPrivateKeyBlock = !(text.Contains("END", StringComparison.OrdinalIgnoreCase) &&
                                   text.IndexOf("END", StringComparison.OrdinalIgnoreCase) >
                                   text.IndexOf("BEGIN", StringComparison.OrdinalIgnoreCase));
            return "[私钥块已打码]";
        }

        foreach (var secret in _knownSecrets)
            text = text.Replace(secret, "***", StringComparison.Ordinal);
        text = Rules[0].Replace(text, "[私钥块已打码]");
        text = Rules[1].Replace(text, "sk-***");
        text = Rules[2].Replace(text, "***");
        text = Rules[3].Replace(text, "AKIA***");
        text = Rules[4].Replace(text, "***");
        text = Rules[5].Replace(text, "***");
        text = Rules[6].Replace(text, "$1***");
        text = Rules[7].Replace(text, "$1***");
        text = Rules[8].Replace(text, "$1***");
        text = Rules[9].Replace(text, "$1***@");
        return text;
    }
}

public sealed class CommandSpec
{
    public string File { get; set; } = "";
    public List<string> Arguments { get; set; } = new();
    public string WorkingDirectory { get; set; } = "";
    public string Display { get; set; } = "";
    public string Kind { get; set; } = "";
}

public sealed class CommandExecution
{
    public bool Started { get; set; }
    public int ExitCode { get; set; } = -1;
    public string? StartError { get; set; }
    public TimeSpan Duration { get; set; }

    public bool Success => Started && ExitCode == 0;
}

public sealed class CommandRunner
{
    public async Task<CommandExecution> RunAsync(CommandSpec spec, LogSanitizer sanitizer, Action<LogLine>? onLine)
    {
        var startedAt = Stopwatch.StartNew();
        var psi = new ProcessStartInfo
        {
            FileName = spec.File,
            WorkingDirectory = spec.WorkingDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var argument in spec.Arguments) psi.ArgumentList.Add(argument);
        psi.Environment["NO_COLOR"] = "1";
        psi.Environment["GH_PROMPT_DISABLED"] = "1";
        psi.Environment["GH_PAGER"] = "cat";
        psi.Environment["GIT_TERMINAL_PROMPT"] = "0";
        psi.Environment["GIT_OPTIONAL_LOCKS"] = "0";
        psi.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
        psi.Environment["DOTNET_NOLOGO"] = "1";

        using var process = new Process { StartInfo = psi };
        void Emit(string stream, string? text)
        {
            if (text is null) return;
            onLine?.Invoke(new LogLine(DateTimeOffset.Now, stream, sanitizer.Sanitize(text)));
        }
        process.OutputDataReceived += (_, e) => Emit("out", e.Data);
        process.ErrorDataReceived += (_, e) => Emit("err", e.Data);

        try
        {
            if (!process.Start())
            {
                startedAt.Stop();
                return new CommandExecution { Started = false, StartError = "无法启动命令。", Duration = startedAt.Elapsed };
            }
        }
        catch (Exception ex)
        {
            startedAt.Stop();
            var safe = sanitizer.Sanitize(ex.Message);
            onLine?.Invoke(new LogLine(DateTimeOffset.Now, "err", "无法启动命令：" + safe));
            return new CommandExecution { Started = false, StartError = safe, Duration = startedAt.Elapsed };
        }

        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        await process.WaitForExitAsync().ConfigureAwait(false);
        // Ensure asynchronous output handlers have delivered their final lines.
        await Task.Run(() => process.WaitForExit()).ConfigureAwait(false);
        startedAt.Stop();
        return new CommandExecution { Started = true, ExitCode = process.ExitCode, Duration = startedAt.Elapsed };
    }
}

public static class CommandTemplateEngine
{
    private static readonly Regex Placeholder = new(@"\{([A-Za-z][A-Za-z0-9_]*)\}", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly HashSet<string> Allowed = new(StringComparer.OrdinalIgnoreCase)
    {
        "projectRoot", "repoRoot", "releaseDir", "releaseRoot", "version", "date", "name",
    };

    public static CommandSpec Resolve(CommandTemplate template, string kind, ProjectRecord project, ReleaseVersion version)
    {
        if (!template.IsConfigured)
            throw new InvalidOperationException($"{kind} 命令尚未配置。");
        var values = BuildValues(project, version);
        var file = Expand(template.File.Trim(), values, "命令文件");
        var argsText = Expand(template.Arguments ?? "", values, "命令参数");
        var policyWorkDir = GetPolicyWorkingDirectory(project);
        var workingDirectory = Expand(string.IsNullOrWhiteSpace(policyWorkDir) ? project.ProjectRoot : policyWorkDir, values, "工作目录");
        if (!Path.IsPathRooted(workingDirectory))
            workingDirectory = Path.Combine(project.ProjectRoot, workingDirectory);
        workingDirectory = PathUtil.NormalizeDirectory(workingDirectory);
        if (!Directory.Exists(workingDirectory))
            throw new InvalidOperationException($"工作目录不存在：{workingDirectory}");
        var args = WindowsArgumentSplitter.Split(argsText);
        return new CommandSpec
        {
            File = file,
            Arguments = args,
            WorkingDirectory = workingDirectory,
            Kind = kind,
            Display = QuoteForDisplay(file) + (args.Count > 0 ? " " + string.Join(" ", args.Select(WindowsArgumentSplitter.Quote)) : ""),
        };
    }

    public static string ExpandText(string text, ProjectRecord project, ReleaseVersion version) =>
        Expand(text, BuildValues(project, version), "文本");

    private static Dictionary<string, string> BuildValues(ProjectRecord project, ReleaseVersion version)
    {
        var repo = project.RepositoryRoot ?? project.ProjectRoot;
        var releaseRoot = Path.Combine(project.ProjectRoot, string.IsNullOrWhiteSpace(project.ReleaseFolder) ? "releases" : project.ReleaseFolder);
        return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["projectRoot"] = project.ProjectRoot,
            ["repoRoot"] = repo,
            ["releaseDir"] = Path.Combine(releaseRoot, version.ToString()),
            ["releaseRoot"] = releaseRoot,
            ["version"] = version.ToString(),
            ["date"] = DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            ["name"] = project.Name,
        };
    }

    private static string Expand(string text, Dictionary<string, string> values, string context)
    {
        foreach (Match match in Placeholder.Matches(text))
        {
            if (!Allowed.Contains(match.Groups[1].Value))
                throw new InvalidOperationException($"{context}包含未知占位符 {{{match.Groups[1].Value}}}；允许：{{projectRoot}}、{{repoRoot}}、{{releaseDir}}、{{releaseRoot}}、{{version}}、{{date}}、{{name}}。");
        }
        var result = text;
        foreach (var pair in values)
            result = result.Replace("{" + pair.Key + "}", pair.Value, StringComparison.OrdinalIgnoreCase);
        return result;
    }

    // WorkingDirectory is supplied by the caller during Resolve via the project policy lookup below.
    // Stored on the command template as a transient property so Core stays free of UI state.
    private static string? GetPolicyWorkingDirectory(ProjectRecord project) => project.WorkingDirectory;

    private static string QuoteForDisplay(string file) => WindowsArgumentSplitter.Quote(file);
}

public static class WindowsArgumentSplitter
{
    public static List<string> Split(string commandLine)
    {
        var result = new List<string>();
        if (string.IsNullOrEmpty(commandLine)) return result;

        var current = new StringBuilder();
        var inQuotes = false;
        var tokenStarted = false;
        var i = 0;
        while (i < commandLine.Length)
        {
            var c = commandLine[i];
            if (c == '\\')
            {
                var backslashes = 0;
                while (i < commandLine.Length && commandLine[i] == '\\')
                {
                    backslashes++;
                    i++;
                }
                if (i < commandLine.Length && commandLine[i] == '"')
                {
                    current.Append('\\', backslashes / 2);
                    if (backslashes % 2 == 1)
                    {
                        current.Append('"');
                        tokenStarted = true;
                        i++;
                    }
                    else
                    {
                        inQuotes = !inQuotes;
                        tokenStarted = true;
                        i++;
                    }
                }
                else
                {
                    current.Append('\\', backslashes);
                    tokenStarted = true;
                }
                continue;
            }
            if (c == '"')
            {
                inQuotes = !inQuotes;
                tokenStarted = true;
                i++;
                continue;
            }
            if (char.IsWhiteSpace(c) && !inQuotes)
            {
                if (tokenStarted)
                {
                    result.Add(current.ToString());
                    current.Clear();
                    tokenStarted = false;
                }
                i++;
                continue;
            }
            current.Append(c);
            tokenStarted = true;
            i++;
        }
        if (inQuotes)
            throw new FormatException("命令参数中存在未闭合的双引号。");
        if (tokenStarted)
            result.Add(current.ToString());
        return result;
    }

    public static string Quote(string argument)
    {
        if (argument.Length == 0) return "\"\"";
        if (!argument.Any(c => char.IsWhiteSpace(c) || c == '"')) return argument;
        var sb = new StringBuilder();
        sb.Append('"');
        var backslashes = 0;
        foreach (var c in argument)
        {
            if (c == '\\')
            {
                backslashes++;
                continue;
            }
            if (c == '"')
            {
                sb.Append('\\', backslashes * 2 + 1);
                sb.Append('"');
                backslashes = 0;
                continue;
            }
            sb.Append('\\', backslashes);
            backslashes = 0;
            sb.Append(c);
        }
        sb.Append('\\', backslashes * 2);
        sb.Append('"');
        return sb.ToString();
    }
}
