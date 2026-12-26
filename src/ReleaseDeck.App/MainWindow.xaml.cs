using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using LiquidGlass;
using Microsoft.Win32;
using ReleaseDeck.Core;

namespace ReleaseDeck.App;

public partial class MainWindow : Window
{
    private enum UiSection { Projects, Runs, Settings }
    private enum DetailTab { Overview, Preflight, Publish }

    private readonly StartupOptions _options;
    private readonly ConfigStore _configStore;
    private readonly CatalogStore _catalogStore;
    private readonly RemoteCacheStore _remoteStore;
    private readonly RunStore _runStore;
    private readonly ProjectScanner _scanner = new();
    private readonly PreflightService _preflightService = new();
    private readonly GitHubService _github;
    private readonly ChangelogService _changelog = new();
    private readonly NotificationCoordinator _notifications = new();
    private readonly LogSanitizer _sanitizer = new();

    private AppConfig _config = new();
    private RemoteCache _remoteCache = new();
    private ProjectCatalog _catalog = new();
    private ObservableCollection<ProjectRowVm> _rows = new();
    private List<ProjectRowVm> _allRows = new();
    private ProjectRecord? _selected;
    private UiSection _activeSection = UiSection.Projects;
    private DetailTab _activeTab = DetailTab.Overview;
    private string _filter = "all";
    private string _search = "";
    private bool _initializing = true;
    private bool _scanning;
    private bool _suppressSelection;
    private CancellationTokenSource? _scanCts;
    private int _preflightGeneration;
    private CancellationTokenSource? _preflightCts;
    private bool _suspendAutoPreflight;
    private DispatcherTimer? _glassWatchTimer;
    private bool _glassRequested;
    private bool _glassFallback;
    private bool _glassLoaded;
    private readonly bool _sessionGlassDisabled;
    private string? _startupWarning;
    private int _settingsGeneration;
    private bool _forceCloseForAutomation;

    public MainWindow(StartupOptions options)
    {
        _options = options;
        _sessionGlassDisabled = options.GlassDisabled;
        _configStore = new ConfigStore(options.DataDirectory);
        _catalogStore = new CatalogStore(_configStore.CacheDirectory);
        _remoteStore = new RemoteCacheStore(_configStore.CacheDirectory);
        _runStore = new RunStore(_configStore.RunsDirectory);
        _github = new GitHubService(options.GhExecutableOverride ?? "gh");

        _initializing = true;
        InitializeComponent();
        Loaded += MainWindow_Loaded;
        Closing += MainWindow_Closing;
        Closed += MainWindow_Closed;
        StateChanged += MainWindow_StateChanged;
        ContentSurface.SizeChanged += (_, _) => UpdateContentClip();
        LoadInitialState();
        _initializing = false;
    }

    private void LoadInitialState()
    {
        var loaded = _configStore.LoadOrCreate();
        _config = loaded.Config;
        _startupWarning = loaded.Warning;
        if (_options.RootOverride is not null)
        {
            _config.ScanRoots.Clear();
            _config.ScanRoots.Add(PathUtil.NormalizeDirectory(_options.RootOverride));
        }
        _remoteCache = _remoteStore.Load();
        _catalog = _catalogStore.Load() ?? new ProjectCatalog();
        ApplyRemoteCacheToCatalog();
        RefreshSettingsUi();
        _allRows = _catalog.Projects.Select(p => new ProjectRowVm(p)).ToList();
        ApplyProjectFilter(_selected?.Id, autoSelect: _allRows.Any(p => !p.Record.IsHidden));
        UpdateSidebar();
        UpdateRunsView();
    }

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        _glassLoaded = true;
        ApplyWindowStateVisuals();
        ApplyGlassSettings();
        _glassWatchTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1400) };
        _glassWatchTimer.Tick += (_, _) =>
        {
            if (_glassRequested && Glass.HasFailed)
            {
                _glassFallback = true;
                _glassRequested = false;
                Glass.IsActive = false;
                var hwnd = new WindowInteropHelper(this).Handle;
                if (hwnd != IntPtr.Zero) DesktopBackdropCapture.ExcludeFromCapture(hwnd, false);
                SetGlassVisualState(false);
                UpdateAppearanceDescription();
            }
        };
        _glassWatchTimer.Start();

        await RefreshCatalogAsync();
        _initialScanTcs.TrySetResult(true);
        if (!string.IsNullOrWhiteSpace(_startupWarning) && _options.SnapshotDirectory is null)
        {
            var warning = _startupWarning!;
            _startupWarning = null;
            ConfirmDialog.Alert(this, "配置已备份并重建", warning);
        }
    }

    private void MainWindow_StateChanged(object? sender, EventArgs e)
    {
        if (!_glassLoaded) return;
        ApplyWindowStateVisuals();
        if (WindowState == WindowState.Minimized)
        {
            _glassRequested = false;
            Glass.IsActive = false;
        }
        else
        {
            ApplyGlassSettings();
        }
    }

    private void MainWindow_Closing(object? sender, CancelEventArgs e)
    {
        if (_runBusy && !_forceCloseForAutomation)
        {
            e.Cancel = true;
            ConfirmDialog.Alert(this, "命令仍在运行",
                "ReleaseDeck 不会结束正在运行的命令或任何其他进程。请等待当前步骤退出后再关闭窗口；本次运行状态已保存到应用数据目录。");
        }
    }

    private void MainWindow_Closed(object? sender, EventArgs e)
    {
        _preflightCts?.Cancel();
        _scanCts?.Cancel();
        _glassWatchTimer?.Stop();
        Glass.IsActive = false;
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd != IntPtr.Zero)
        {
            try { DesktopBackdropCapture.ExcludeFromCapture(hwnd, false); } catch { }
        }
        CloseRunLog();
        _notifications.Dispose();
    }

    internal void CloseForAutomation()
    {
        _forceCloseForAutomation = true;
        Close();
    }

    // ---------------------------------------------------------------- glass
    private void ApplyGlassSettings()
    {
        if (!_glassLoaded) return;
        Glass.CornerRadius = WindowState == WindowState.Normal ? 20 : 0;
        Glass.Material = GlassRecipes.Create(_config.Appearance.GlassStyle);
        var wantGlass = _config.Appearance.GlassEnabled && !_sessionGlassDisabled;
        var hwnd = new WindowInteropHelper(this).Handle;
        if (!wantGlass)
        {
            Glass.IsActive = false;
            if (hwnd != IntPtr.Zero) DesktopBackdropCapture.ExcludeFromCapture(hwnd, false);
            _glassRequested = false;
            _glassFallback = false;
            SetGlassVisualState(false);
            UpdateAppearanceDescription();
            return;
        }
        if (WindowState == WindowState.Minimized) return;

        Glass.IsActive = false;
        var excluded = hwnd != IntPtr.Zero && DesktopBackdropCapture.ExcludeFromCapture(hwnd, true);
        if (!excluded)
        {
            _glassRequested = false;
            _glassFallback = true;
            SetGlassVisualState(false);
            UpdateAppearanceDescription();
            return;
        }
        _glassFallback = false;
        _glassRequested = true;
        SetGlassVisualState(true);
        Glass.IsActive = true;
        UpdateAppearanceDescription();
    }

    private void SetGlassVisualState(bool active)
    {
        ContentSurface.Background = active
            ? new SolidColorBrush(Color.FromArgb(0xC5, 0x12, 0x15, 0x1A))
            : new SolidColorBrush(Color.FromArgb(0xF7, 0x12, 0x15, 0x1A));
    }

    private void ApplyWindowStateVisuals()
    {
        var maximized = WindowState == WindowState.Maximized;
        ContentSurface.Margin = maximized ? new Thickness(0) : new Thickness(8);
        ContentSurface.CornerRadius = new CornerRadius(maximized ? 0 : 14);
        FallbackSurface.CornerRadius = new CornerRadius(maximized ? 0 : 20);
        OuterRim.CornerRadius = new CornerRadius(maximized ? 0 : 20);
        OuterRim.Visibility = maximized ? Visibility.Collapsed : Visibility.Visible;
        Glass.CornerRadius = maximized ? 0 : 20;
        MaximizeButton.Content = maximized ? "\uE923" : "\uE922";
        UpdateContentClip();
    }

    private void UpdateContentClip()
    {
        var radius = WindowState == WindowState.Maximized ? 0 : 14;
        if (ContentSurface.ActualWidth <= 0 || ContentSurface.ActualHeight <= 0) return;
        ContentSurface.Clip = new RectangleGeometry(new Rect(0, 0, ContentSurface.ActualWidth, ContentSurface.ActualHeight), radius, radius);
    }

    private void HeaderBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)
        {
            ToggleMaximize();
            return;
        }
        if (e.ButtonState == MouseButtonState.Pressed && WindowState == WindowState.Normal)
            DragMove();
    }

    private void MinimizeButton_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void MaximizeButton_Click(object sender, RoutedEventArgs e) => ToggleMaximize();

    private void ToggleMaximize()
    {
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();

    // ---------------------------------------------------------------- catalog / list
    private async void HeaderRefreshButton_Click(object sender, RoutedEventArgs e)
    {
        await RefreshCatalogAsync();
    }

    private async Task RefreshCatalogAsync()
    {
        if (_scanning) return;
        _scanning = true;
        HeaderRefreshButton.IsEnabled = false;
        RescanButton.IsEnabled = false;
        SetSidebarScanning();
        _scanCts?.Cancel();
        _scanCts = new CancellationTokenSource();
        try
        {
            var catalog = await _scanner.ScanAsync(_config, _remoteCache, _scanCts.Token);
            _catalog = catalog;
            ApplyRemoteCacheToCatalog();
            _catalog.FromCache = false;
            try { _catalogStore.Save(_catalog); } catch { /* cache write failure must not hide a successful scan */ }
            _allRows = _catalog.Projects.Select(p => new ProjectRowVm(p)).ToList();
            ApplyProjectFilter(_selected?.Id, autoSelect: true);
            UpdateSidebar();
            if (_activeSection == UiSection.Settings) RefreshSettingsUi();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            ConfirmDialog.Alert(this, "扫描没有完成", _sanitizer.Sanitize(ex.Message));
        }
        finally
        {
            _scanning = false;
            HeaderRefreshButton.IsEnabled = true;
            RescanButton.IsEnabled = true;
            UpdateSidebar();
        }
    }

    private void ApplyRemoteCacheToCatalog()
    {
        foreach (var project in _catalog.Projects)
            RemoteCacheProjector.Apply(project, _remoteCache, _config.FindPolicy(project.ProjectRoot).TagTemplate);
    }

    private void ApplyProjectFilter(string? selectId, bool autoSelect)
    {
        var wanted = selectId;
        var query = _allRows.Where(row => !row.Record.IsHidden);
        query = _filter switch
        {
            "attention" => query.Where(row => row.NeedsAttention),
            "beta" => query.Where(row => row.Record.Version.Adopted?.IsPrerelease == true),
            "stable" => query.Where(row => row.Record.Version.Adopted is { IsPrerelease: false }),
            _ => query,
        };
        if (!string.IsNullOrWhiteSpace(_search))
        {
            var needle = _search;
            query = query.Where(row =>
                row.Name.Contains(needle, StringComparison.OrdinalIgnoreCase) ||
                row.VersionText.Contains(needle, StringComparison.OrdinalIgnoreCase) ||
                row.Record.ProjectRoot.Contains(needle, StringComparison.OrdinalIgnoreCase) ||
                row.Record.Technologies.Any(t => t.Contains(needle, StringComparison.OrdinalIgnoreCase)) ||
                (row.Record.GitHubRepository?.Contains(needle, StringComparison.OrdinalIgnoreCase) ?? false));
        }
        _rows = new ObservableCollection<ProjectRowVm>(query.OrderBy(row => row.Name, StringComparer.OrdinalIgnoreCase));
        _suppressSelection = true;
        ProjectList.ItemsSource = _rows;
        var chosen = wanted is null ? null : _rows.FirstOrDefault(r => r.Record.Id == wanted);
        if (chosen is null && autoSelect && _rows.Count > 0) chosen = _rows[0];
        ProjectList.SelectedItem = chosen;
        _suppressSelection = false;
        SelectProject(chosen?.Record);
        UpdateListCounts();
        UpdateEmptyState();
    }

    private void UpdateListCounts()
    {
        var total = _allRows.Count(row => !row.Record.IsHidden);
        ProjectCountText.Text = total.ToString();
        ProjectListFooter.Text = _rows.Count == total
            ? $"{total} 个项目 · 只读扫描"
            : $"显示 {_rows.Count} / {total} 个项目";
    }

    private void UpdateEmptyState()
    {
        if (_selected is not null)
        {
            DetailEmpty.Visibility = Visibility.Collapsed;
            DetailPanel.Visibility = Visibility.Visible;
            return;
        }
        DetailPanel.Visibility = Visibility.Collapsed;
        DetailEmpty.Visibility = Visibility.Visible;
        var hasProjects = _allRows.Any(row => !row.Record.IsHidden);
        if (!hasProjects)
        {
            EmptyGlyph.Text = "\uE838";
            EmptyTitle.Text = "尚未登记项目";
            EmptyDescription.Text = _config.ScanRoots.Count == 0
                ? "还没有配置扫描目录。选择一个本地目录，ReleaseDeck 会用只读扫描自动发现项目；不会向项目写入任何文件。"
                : "在这个扫描目录中没有发现带项目标记的目录。可以添加具体项目目录，或在设置中添加另一个扫描根目录。";
            EmptyActions.Visibility = Visibility.Visible;
        }
        else
        {
            EmptyGlyph.Text = "\uE721";
            EmptyTitle.Text = "没有匹配的项目";
            EmptyDescription.Text = "调整搜索文字或上方筛选条件即可。";
            EmptyActions.Visibility = Visibility.Collapsed;
        }
    }

    private void UpdateSidebar()
    {
        var active = _catalog.Projects.Count(p => !p.IsHidden);
        var attention = _allRows.Count(row => !row.Record.IsHidden && row.NeedsAttention);
        SidebarSummary.Text = _scanning
            ? "正在只读扫描…"
            : active == 0 ? "尚未发现项目" : $"发现 {active} 个项目 · {attention} 个需留意";
        SidebarScanTime.Text = _catalog.ScannedAtUtc == default
            ? ""
            : $"最近扫描 {_catalog.ScannedAtUtc.ToLocalTime():HH:mm:ss}" + (_catalog.FromCache ? " · 缓存" : "");
    }

    private void SetSidebarScanning()
    {
        SidebarSummary.Text = "正在只读扫描…";
        SidebarScanTime.Text = "不会向项目写入文件";
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        SearchHint.Visibility = string.IsNullOrEmpty(SearchBox.Text) ? Visibility.Visible : Visibility.Collapsed;
        if (_initializing) return;
        _search = SearchBox.Text.Trim();
        ApplyProjectFilter(_selected?.Id, autoSelect: true);
    }

    private void ProjectFilter_Click(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;
        _filter = sender == FilterAttention ? "attention" : sender == FilterBeta ? "beta" : sender == FilterStable ? "stable" : "all";
        ApplyProjectFilter(_selected?.Id, autoSelect: true);
    }

    private void ProjectList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_initializing || _suppressSelection) return;
        if (ProjectList.SelectedItem is ProjectRowVm row)
            SelectProject(row.Record);
    }

    private void SelectProject(ProjectRecord? record)
    {
        var changed = _selected?.Id != record?.Id;
        _selected = record;
        UpdateEmptyState();
        if (record is null)
        {
            if (changed) ResetPublishViewForSelection();
            return;
        }
        RenderOverview(record);
        if (changed)
        {
            _preflightCts?.Cancel();
            _preflightGeneration++;
            _preflight = null;
            ResetPublishViewForSelection();
        }
        if (_activeTab == DetailTab.Preflight && !_suspendAutoPreflight)
            _ = RunPreflightAsync();
    }

    private void RenderOverview(ProjectRecord p)
    {
        DetailName.Text = p.Name;
        DetailPath.Text = p.ProjectRoot;
        DetailPath.ToolTip = p.ProjectRoot;
        DetailScannedAt.Text = "扫描于 " + p.ScannedAtUtc.ToLocalTime().ToString("HH:mm:ss");
        var version = p.Version.Adopted;
        OverviewVersion.Text = version?.ToString() ?? "待确认";
        var channel = DescribeChannel(p);
        OverviewChannelText.Text = channel.Label;
        OverviewChannelText.Foreground = channel.Foreground;
        OverviewChannelBadge.Background = channel.Background;
        OverviewChannelBadge.Visibility = Visibility.Visible;
        OverviewRelative.Text = RelativeText(version, p.LatestStableAny);
        var confidence = p.Version.Confidence switch
        {
            VersionConfidence.High => "高",
            VersionConfidence.Medium => "中",
            VersionConfidence.Low => "低",
            _ => "未定",
        };
        OverviewConfidence.Text = $"判定：{confidence} · {p.Version.Summary}";
        OverviewSuggestion.Text = version switch
        {
            { Stage: VersionStage.Beta } => $"下一迭代建议：{version.CoreText}beta{(version.StageNumber ?? 0) + 1}。仅显示建议，ReleaseDeck 不会自动修改任何版本文件。",
            { Stage: VersionStage.Rc } => $"下一迭代建议：{version.CoreText}rc{(version.StageNumber ?? 0) + 1}。仅显示建议，ReleaseDeck 不会自动修改任何版本文件。",
            not null => "数值版本号遵循规则：只有你明确改动后才会变化，ReleaseDeck 不会自动改主版本号。",
            _ => "版本未确定；不会猜测或自动改写任何版本号。",
        };

        OverviewLatestStable.Text = DescribeLatestStable(p);
        OverviewTech.Text = p.Technologies.Count > 0 ? string.Join(" / ", p.Technologies) : "待识别";
        OverviewGit.Text = DescribeGit(p);
        OverviewLastCommit.Text = p.LastCommitTimeUtc is { } commitTime
            ? $"{commitTime.ToLocalTime():yyyy-MM-dd HH:mm} · {(p.GitHeadCommit is { Length: >= 7 } hash ? hash[..7] : "—")}"
            : "无 Git 数据";
        OverviewLocalRelease.Text = p.LatestLocalRelease is not null && p.LatestLocalReleaseTimeUtc is { } localTime
            ? $"{p.LatestLocalRelease} · {localTime.ToLocalTime():yyyy-MM-dd HH:mm}"
            : "暂无发布目录";
        OverviewRemotePublished.Text = p.RemoteFetchedAtUtc is null
            ? "尚未刷新远端"
            : p.RemoteLatestPublishedAtUtc is { } remoteTime
                ? $"{remoteTime.ToLocalTime():yyyy-MM-dd HH:mm} · {p.RemoteLatestTag ?? "—"}"
                : "远端没有已发布 Release";

        EvidenceList.ItemsSource = p.Version.Evidence
            .OrderByDescending(e => e.IsPrimary && e.AgreesWithAdopted)
            .ThenByDescending(e => e.IsPrimary)
            .Select(e => new EvidenceRowVm(e, p.ProjectRoot)).ToList();
        var notes = p.Version.Notes
            .Where(n => !string.IsNullOrWhiteSpace(n) && !n.StartsWith("较低优先级", StringComparison.Ordinal))
            .Distinct().ToList();
        if (p.GitError is not null) notes.Add("Git：" + p.GitError);
        NotesList.ItemsSource = notes;
        NotesPanel.Visibility = notes.Count == 0 ? Visibility.Collapsed : Visibility.Visible;

        TechTagsPanel.Children.Clear();
        if (p.Technologies.Count == 0)
        {
            TechTagsPanel.Children.Add(MakeChip("待识别"));
        }
        else
        {
            foreach (var tech in p.Technologies)
                TechTagsPanel.Children.Add(MakeChip(tech));
        }
        TechEvidenceText.Text = p.TechnologyEvidence.Count == 0
            ? "未找到项目清单或配置证据。"
            : "证据：" + string.Join("  ·  ", p.TechnologyEvidence.Take(4).Select(path => DisplayPath(p, path))) + (p.TechnologyEvidence.Count > 4 ? $"  等 {p.TechnologyEvidence.Count} 处" : "");

        _config.TryFindPolicy(p.ProjectRoot, out var policy);
        var policyParts = new List<string>();
        policyParts.Add(policy.RemoteAssets.Count > 0 ? $"上传规则 {policy.RemoteAssets.Count}" : "上传全部产物");
        policyParts.Add(string.IsNullOrWhiteSpace(policy.Repository) ? (p.GitHubRepository ?? "未识别 GitHub") : policy.Repository!);
        PolicySummary.Text = string.Join("  ·  ", policyParts);
        ExternalStatusText.Text =
            $"网站：{ValueOrUnset(policy.WebsiteStatus)}  ·  商店：{ValueOrUnset(policy.StoreStatus)}  ·  AMO：{ValueOrUnset(policy.AmoStatus)}  （只手动展示，不执行部署或提交）";
        RefreshRemoteButton.IsEnabled = p.GitHubRepository is not null && !_runBusy;
        PolicyButton.IsEnabled = !_runBusy;
        IgnoreProjectButton.IsEnabled = !_runBusy;
        RemoveProjectButton.IsEnabled = !_runBusy;
    }

    private static Border MakeChip(string text)
    {
        return new Border
        {
            Background = UiBrushes.Get("#18FFFFFF"),
            BorderBrush = UiBrushes.Get("#24FFFFFF"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(7),
            Padding = new Thickness(9, 4, 9, 4),
            Margin = new Thickness(0, 0, 6, 6),
            Child = new TextBlock { Text = text, FontSize = 11.5, Foreground = UiBrushes.Get("#CFD6E0") },
        };
    }

    private static string RelativeText(ReleaseVersion? version, ReleaseVersion? latest)
    {
        if (version is null) return "版本待确认";
        if (latest is null) return "暂无正式版";
        var cmp = version.CompareTo(latest);
        return cmp > 0 ? $"高于最新正式版 {latest}" : cmp == 0 ? $"与最新正式版 {latest} 一致" : $"低于最新正式版 {latest}";
    }

    private static string ValueOrUnset(string? value) => string.IsNullOrWhiteSpace(value) ? "未填写" : value!.Trim();

    private static (string Label, SolidColorBrush Background, SolidColorBrush Foreground) DescribeChannel(ProjectRecord p)
    {
        var version = p.Version.Adopted;
        if (version is null) return ("版本待确认", UiBrushes.Get("#22FF9999"), UiBrushes.Get("#FFB8B8"));
        if (version.Stage == VersionStage.Beta) return ("本地 Beta · 不上传", UiBrushes.Get("#269EC2FF"), UiBrushes.Get("#BFD7FF"));
        if (version.Stage == VersionStage.Rc) return ("本地 RC · 不上传", UiBrushes.Get("#26F0C36A"), UiBrushes.Get("#F2CD88"));
        return p.RemoteCurrentPublishedAtUtc is not null
            ? ("正式 · 远端已发布", UiBrushes.Get("#267ADCC3"), UiBrushes.Get("#8FE4D0"))
            : ("正式 · 远端未核实", UiBrushes.Get("#267ADCC3"), UiBrushes.Get("#8FE4D0"));
    }

    private static string DescribeLatestStable(ProjectRecord p)
    {
        var local = p.LatestLocalStable;
        var remote = p.RemoteLatestStable;
        if (local is null && remote is null) return "暂无正式版";
        if (local is not null && remote is not null)
            return local.CompareTo(remote) == 0 ? $"{local}（本地 + 远端）" : $"{local}（本地） / {remote}（远端）";
        return local is not null ? $"{local}（本地）" : $"{remote}（远端）";
    }

    private static string DescribeGit(ProjectRecord p)
    {
        if (p.RepositoryRoot is null)
            return p.Notices.Any(n => n.Contains("多个嵌套 Git 仓库", StringComparison.Ordinal)) ? "嵌套仓库不明确" : "不是 Git 仓库";
        if (p.GitDirty is null) return string.IsNullOrWhiteSpace(p.GitError) ? "Git 状态不可用" : "Git 不可用：" + PathUtil.Shorten(p.GitError!, 70);
        var branch = string.IsNullOrWhiteSpace(p.GitBranch) ? "未知分支" : p.GitBranch!;
        return p.GitDirty == true ? $"{branch} · 有 {p.GitChangedCount} 项改动" : $"{branch} · 干净";
    }

    private static string DisplayPath(ProjectRecord p, string path)
    {
        try
        {
            return PathUtil.IsInsideDirectory(path, p.ProjectRoot) ? PathUtil.RelativePath(p.ProjectRoot, path) : path;
        }
        catch { return path; }
    }

    // ---------------------------------------------------------------- section & tabs
    private void ShowSection(UiSection section)
    {
        _activeSection = section;
        ProjectsView.Visibility = section == UiSection.Projects ? Visibility.Visible : Visibility.Collapsed;
        RunsView.Visibility = section == UiSection.Runs ? Visibility.Visible : Visibility.Collapsed;
        SettingsView.Visibility = section == UiSection.Settings ? Visibility.Visible : Visibility.Collapsed;
        NavProjectsButton.Tag = section == UiSection.Projects ? "Selected" : null;
        NavRunsButton.Tag = section == UiSection.Runs ? "Selected" : null;
        NavSettingsButton.Tag = section == UiSection.Settings ? "Selected" : null;
        HeaderContext.Text = section switch
        {
            UiSection.Runs => "本机运行记录 · 已打码日志",
            UiSection.Settings => "本机设置 · 仅本机数据目录",
            _ => "本地 · 只读优先",
        };
        if (section == UiSection.Runs) UpdateRunsView();
        if (section == UiSection.Settings) RefreshSettingsUi();
    }

    private void NavProjectsButton_Click(object sender, RoutedEventArgs e) => ShowSection(UiSection.Projects);
    private void NavRunsButton_Click(object sender, RoutedEventArgs e) => ShowSection(UiSection.Runs);
    private void NavSettingsButton_Click(object sender, RoutedEventArgs e) => ShowSection(UiSection.Settings);

    private void OverviewPublishButton_Click(object sender, RoutedEventArgs e)
    {
        if (_selected is null) return;
        TabPublish.IsChecked = true;
        ShowDetailTab(DetailTab.Publish);
    }

    private void OverviewPreflightButton_Click(object sender, RoutedEventArgs e)
    {
        if (_selected is null) return;
        TabPreflight.IsChecked = true;
        ShowDetailTab(DetailTab.Preflight);
    }

    private void DetailTab_Click(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;
        if (sender == TabPreflight) ShowDetailTab(DetailTab.Preflight);
        else if (sender == TabPublish) ShowDetailTab(DetailTab.Publish);
        else ShowDetailTab(DetailTab.Overview);
    }

    private void ShowDetailTab(DetailTab tab)
    {
        _activeTab = tab;
        TabOverview.IsChecked = tab == DetailTab.Overview;
        TabPreflight.IsChecked = tab == DetailTab.Preflight;
        TabPublish.IsChecked = tab == DetailTab.Publish;
        OverviewPanel.Visibility = tab == DetailTab.Overview ? Visibility.Visible : Visibility.Collapsed;
        PreflightPanel.Visibility = tab == DetailTab.Preflight ? Visibility.Visible : Visibility.Collapsed;
        PublishPanel.Visibility = tab == DetailTab.Publish ? Visibility.Visible : Visibility.Collapsed;
        if (tab == DetailTab.Preflight && _selected is not null) _ = RunPreflightAsync();
        if (tab == DetailTab.Publish) RenderPublishView();
    }

    // ---------------------------------------------------------------- project actions
    private void AddProjectButton_Click(object sender, RoutedEventArgs e)
    {
        if (_runBusy) return;
        var dialog = new OpenFolderDialog
        {
            Title = "添加项目目录（只登记，不复制、不写入）",
            Multiselect = false,
        };
        if (_selected is not null) dialog.InitialDirectory = _selected.ProjectRoot;
        else if (_config.ScanRoots.FirstOrDefault() is { } root) dialog.InitialDirectory = root;
        if (dialog.ShowDialog(this) != true) return;
        var path = PathUtil.NormalizeDirectory(dialog.FolderName);
        if (!Directory.Exists(path))
        {
            ConfirmDialog.Alert(this, "目录不存在", "没有找到所选目录：" + path);
            return;
        }
        if (!_config.ExtraProjectPaths.Any(p => PathUtil.EqualsPath(p, path)))
            _config.ExtraProjectPaths.Add(path);
        _config.IgnoredPaths.RemoveAll(p => PathUtil.EqualsPath(p, path));
        _config.RemovedPaths.RemoveAll(p => PathUtil.EqualsPath(p, path));
        SaveConfigOrWarn();
        _ = RefreshCatalogAndSelectAsync(path);
    }

    private async Task RefreshCatalogAndSelectAsync(string? selectPath)
    {
        await RefreshCatalogAsync();
        if (selectPath is null) return;
        var match = _rows.FirstOrDefault(r => PathUtil.EqualsPath(r.Record.ProjectRoot, selectPath));
        if (match is not null)
        {
            _suppressSelection = true;
            ProjectList.SelectedItem = match;
            _suppressSelection = false;
            ProjectList.ScrollIntoView(match);
            SelectProject(match.Record);
        }
    }

    private void IgnoreProjectButton_Click(object sender, RoutedEventArgs e)
    {
        if (_selected is null || _runBusy) return;
        var p = _selected;
        if (!ConfirmDialog.Show(this, "忽略这个目录？",
                "只从 ReleaseDeck 的看板隐藏，不删除、不移动、不改写项目里的任何文件。可随时在“设置 → 已移除 / 已忽略目录”恢复。",
                "忽略目录", new[] { p.ProjectRoot }))
            return;
        if (!_config.IgnoredPaths.Any(x => PathUtil.EqualsPath(x, p.ProjectRoot)))
            _config.IgnoredPaths.Add(p.ProjectRoot);
        SaveConfigOrWarn();
        _ = RefreshCatalogAsync();
    }

    private void RemoveProjectButton_Click(object sender, RoutedEventArgs e)
    {
        if (_selected is null || _runBusy) return;
        var p = _selected;
        if (!ConfirmDialog.Show(this, "从看板移除这个项目？",
                "只记住“已移除”，不删除项目目录，也不改动其中的文件。仍会出现在“设置 → 已移除 / 已忽略目录”，可一键恢复。",
                "从看板移除", new[] { p.ProjectRoot }))
            return;
        if (!_config.RemovedPaths.Any(x => PathUtil.EqualsPath(x, p.ProjectRoot)))
            _config.RemovedPaths.Add(p.ProjectRoot);
        SaveConfigOrWarn();
        _ = RefreshCatalogAsync();
    }

    private void PolicyButton_Click(object sender, RoutedEventArgs e)
    {
        if (_selected is null || _runBusy) return;
        EditPolicyForSelected();
    }

    private void EditPolicyForSelected()
    {
        if (_selected is null) return;
        var existing = _config.FindPolicy(_selected.ProjectRoot);
        var editor = new PolicyEditorWindow(_selected, existing) { Owner = this };
        if (editor.ShowDialog() != true || editor.ResultPolicy is null) return;
        var policy = editor.ResultPolicy;
        var key = _config.Projects.Keys.FirstOrDefault(k => PathUtil.EqualsPath(k, _selected.ProjectRoot));
        if (key is not null) _config.Projects.Remove(key);
        _config.Projects[PathUtil.NormalizeDirectory(_selected.ProjectRoot)] = policy;
        SaveConfigOrWarn();
        _ = RefreshCatalogAndSelectAsync(_selected.ProjectRoot);
    }

    private void SaveConfigOrWarn()
    {
        try { _configStore.Save(_config); }
        catch (Exception ex)
        {
            ConfirmDialog.Alert(this, "设置未能保存", _sanitizer.Sanitize(ex.Message));
        }
    }

    private async void RefreshRemoteButton_Click(object sender, RoutedEventArgs e)
    {
        if (_selected is null || _runBusy) return;
        var project = _selected;
        if (project.GitHubRepository is null)
        {
            ConfirmDialog.Alert(this, "没有可用的 GitHub 仓库", "git origin 中没有识别到 GitHub 仓库；可在“发布设置”中填写 owner/name。");
            return;
        }
        RefreshRemoteButton.IsEnabled = false;
        RefreshRemoteButton.Content = "读取中…";
        try
        {
            var snapshot = await _github.FetchSnapshotAsync(project.GitHubRepository);
            _remoteCache.Repos[project.GitHubRepository] = snapshot;
            _remoteStore.Save(_remoteCache);
            ApplyRemoteCacheToCatalog();
            try { _catalogStore.Save(_catalog); } catch { }
            _allRows = _catalog.Projects.Select(p => new ProjectRowVm(p)).ToList();
            ApplyProjectFilter(project.Id, autoSelect: true);
            UpdateSidebar();
        }
        catch (Exception ex)
        {
            ConfirmDialog.Alert(this, "读取远端 Release 失败",
                "没有改动任何远端内容。请确认 gh 已登录且网络/仓库可访问。\n" + _sanitizer.Sanitize(ex.Message));
        }
        finally
        {
            RefreshRemoteButton.Content = "刷新远端";
            RefreshRemoteButton.IsEnabled = _selected?.GitHubRepository is not null && !_runBusy;
        }
    }
}
