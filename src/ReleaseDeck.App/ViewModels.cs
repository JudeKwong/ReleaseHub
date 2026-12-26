using System.Globalization;
using System.Windows.Media;
using ReleaseDeck.Core;

namespace ReleaseDeck.App;

internal static class UiBrushes
{
    private static readonly Dictionary<string, SolidColorBrush> Cache = new(StringComparer.OrdinalIgnoreCase);

    public static SolidColorBrush Get(string hex)
    {
        if (Cache.TryGetValue(hex, out var cached)) return cached;
        var brush = (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;
        brush.Freeze();
        Cache[hex] = brush;
        return brush;
    }
}

public sealed class ProjectRowVm
{
    public ProjectRowVm(ProjectRecord record)
    {
        Record = record;
        Name = record.Name;
        VersionText = record.Version.Adopted?.ToString() ?? "版本待确认";
        var version = record.Version.Adopted;
        if (version is null)
        {
            ChannelLabel = "待确认";
            ChannelBackground = UiBrushes.Get("#22FF9999");
            ChannelForeground = UiBrushes.Get("#FFB8B8");
        }
        else if (version.Stage == VersionStage.Beta)
        {
            ChannelLabel = "Beta";
            ChannelBackground = UiBrushes.Get("#269EC2FF");
            ChannelForeground = UiBrushes.Get("#BFD7FF");
        }
        else if (version.Stage == VersionStage.Rc)
        {
            ChannelLabel = "RC";
            ChannelBackground = UiBrushes.Get("#26F0C36A");
            ChannelForeground = UiBrushes.Get("#F2CD88");
        }
        else
        {
            ChannelLabel = "正式";
            ChannelBackground = UiBrushes.Get("#267ADCC3");
            ChannelForeground = UiBrushes.Get("#8FE4D0");
        }

        if (record.GitDirty == true)
        {
            DirtyLabel = "● 有改动";
            DirtyBrush = UiBrushes.Get("#F0C36A");
        }
        else if (record.GitDirty == false)
        {
            DirtyLabel = "● 干净";
            DirtyBrush = UiBrushes.Get("#7ADCC3");
        }
        else
        {
            DirtyLabel = "○ 无 Git";
            DirtyBrush = UiBrushes.Get("#8F98A6");
        }

        var latest = record.LatestStableAny;
        if (version is null) RelativeLabel = "版本待确认";
        else if (latest is null) RelativeLabel = "暂无正式版";
        else
        {
            var cmp = version.CompareTo(latest);
            RelativeLabel = cmp > 0 ? $"高于 {latest}" : cmp == 0 ? "与最新正式版一致" : $"低于 {latest}";
        }

        var conflicts = record.Version.Evidence.Any(e =>
            e.IsPrimary && e.Version is not null && !e.AgreesWithAdopted && e.Kind != EvidenceKind.ReleaseDirectory);
        NeedsAttention = version is null || record.Version.Confidence != VersionConfidence.High || record.GitDirty == true || conflicts;
        if (record.GitDirty == true)
        {
            RowStatusLabel = "有改动";
            RowStatusBrush = UiBrushes.Get("#F0C36A");
        }
        else if (NeedsAttention)
        {
            RowStatusLabel = "需确认";
            RowStatusBrush = UiBrushes.Get("#F0C36A");
        }
        else if (record.GitDirty == false)
        {
            RowStatusLabel = "干净";
            RowStatusBrush = UiBrushes.Get("#7ADCC3");
        }
        else
        {
            RowStatusLabel = "无 Git";
            RowStatusBrush = UiBrushes.Get("#8F98A6");
        }
        Tooltip = $"{RelativeLabel} · {DirtyLabel.TrimStart('●', '○', ' ')} · {record.ProjectRoot}";
    }

    public ProjectRecord Record { get; }
    public string Name { get; }
    public string VersionText { get; }
    public string ChannelLabel { get; }
    public SolidColorBrush ChannelBackground { get; }
    public SolidColorBrush ChannelForeground { get; }
    public string DirtyLabel { get; }
    public SolidColorBrush DirtyBrush { get; }
    public string RelativeLabel { get; }
    public bool NeedsAttention { get; }
    public string RowStatusLabel { get; }
    public SolidColorBrush RowStatusBrush { get; }
    public string Tooltip { get; }
}

public sealed class EvidenceRowVm
{
    public EvidenceRowVm(VersionEvidence evidence, string projectRoot)
    {
        var state = !evidence.IsPrimary ? "较低优先级"
            : evidence.AgreesWithAdopted ? "已采用"
            : "未采用";
        Title = evidence.Label + " · " + state;
        var location = "";
        if (!string.IsNullOrWhiteSpace(evidence.FilePath))
        {
            try
            {
                location = PathUtil.IsInsideDirectory(evidence.FilePath, projectRoot)
                    ? PathUtil.RelativePath(projectRoot, evidence.FilePath)
                    : evidence.FilePath;
            }
            catch { location = evidence.FilePath ?? ""; }
            if (evidence.Line is int line) location += ":" + line;
        }
        var details = new List<string>();
        if (location.Length > 0) details.Add(location);
        if (!string.IsNullOrWhiteSpace(evidence.Detail)) details.Add(evidence.Detail!);
        Detail = string.Join("  ·  ", details);
        Raw = evidence.RawVersion ?? "—";
        if (evidence.AgreesWithAdopted)
        {
            DotBrush = UiBrushes.Get("#7ADCC3");
            RawBrush = UiBrushes.Get("#BDEEDF");
        }
        else if (!evidence.IsPrimary)
        {
            DotBrush = UiBrushes.Get("#6F7885");
            RawBrush = UiBrushes.Get("#9099A6");
        }
        else
        {
            DotBrush = evidence.Kind == EvidenceKind.Readme ? UiBrushes.Get("#F0C36A") : UiBrushes.Get("#FF9999");
            RawBrush = evidence.Kind == EvidenceKind.Readme ? UiBrushes.Get("#F0C36A") : UiBrushes.Get("#FFAAAA");
        }
    }

    public string Title { get; }
    public string Detail { get; }
    public string Raw { get; }
    public SolidColorBrush DotBrush { get; }
    public SolidColorBrush RawBrush { get; }
}

public sealed class FindingRowVm
{
    public FindingRowVm(PreflightFinding finding, string projectRoot)
    {
        Title = finding.Title;
        Detail = finding.Detail;
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(finding.RelativePath)) parts.Add(finding.RelativePath!);
        if (finding.Line is int line) parts.Add("行 " + line);
        if (!string.IsNullOrWhiteSpace(finding.Rule)) parts.Add("规则 " + finding.Rule);
        Meta = parts.Count > 0 ? string.Join("  ·  ", parts) : finding.Code;
        DotBrush = finding.Severity switch
        {
            PreflightSeverity.Error => UiBrushes.Get("#FF9999"),
            PreflightSeverity.Warning => UiBrushes.Get("#F0C36A"),
            PreflightSeverity.Info => UiBrushes.Get("#9EC2FF"),
            _ => UiBrushes.Get("#7ADCC3"),
        };
    }

    public string Title { get; }
    public string Detail { get; }
    public string Meta { get; }
    public SolidColorBrush DotBrush { get; }
}

public sealed class StepRowVm
{
    public StepRowVm(RunStep step, int index)
    {
        Title = $"{index + 1:D2}  {step.Title}";
        Summary = string.IsNullOrWhiteSpace(step.Summary) ? "等待" : step.Summary;
        (Glyph, GlyphBrush) = step.Status switch
        {
            PublishStepStatus.Done => ("✓", UiBrushes.Get("#7ADCC3")),
            PublishStepStatus.Running => ("●", UiBrushes.Get("#B7D2FF")),
            PublishStepStatus.Failed => ("×", UiBrushes.Get("#FF9999")),
            PublishStepStatus.Cancelled => ("–", UiBrushes.Get("#A4ADBA")),
            PublishStepStatus.Skipped => ("↷", UiBrushes.Get("#8F98A6")),
            PublishStepStatus.Blocked => ("!", UiBrushes.Get("#F0C36A")),
            _ => ("·", UiBrushes.Get("#74808F")),
        };
        RowBackground = step.Status switch
        {
            PublishStepStatus.Running => UiBrushes.Get("#1C2D3B55"),
            PublishStepStatus.Failed => UiBrushes.Get("#1CFF9999"),
            PublishStepStatus.Blocked => UiBrushes.Get("#1AF0C36A"),
            _ => Brushes.Transparent,
        };
    }

    public string Title { get; }
    public string Summary { get; }
    public string Glyph { get; }
    public SolidColorBrush GlyphBrush { get; }
    public SolidColorBrush RowBackground { get; }
}

public sealed class RunRowVm
{
    public RunRowVm(RunRecord record)
    {
        Record = record;
        Title = $"{record.ProjectName}  {record.Version}";
        var local = record.StartedAtUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
        Subtitle = record.Repo is null ? local : $"{local} · {record.Repo}";
        (Outcome, OutcomeBrush) = record.Outcome switch
        {
            RunOutcome.Succeeded => ("完成", UiBrushes.Get("#7ADCC3")),
            RunOutcome.Warning => ("待处理", UiBrushes.Get("#F0C36A")),
            RunOutcome.Failed => ("失败", UiBrushes.Get("#FF9999")),
            RunOutcome.Cancelled => ("已取消", UiBrushes.Get("#9CA5B2")),
            RunOutcome.CleanupPending => ("清理待处理", UiBrushes.Get("#F0C36A")),
            _ => ("进行中", UiBrushes.Get("#B7D2FF")),
        };
    }

    public RunRecord Record { get; }
    public string Title { get; }
    public string Subtitle { get; }
    public string Outcome { get; }
    public SolidColorBrush OutcomeBrush { get; }
}
