using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using ReleaseDeck.Core;

namespace ReleaseDeck.App;

public partial class MainWindow
{
    private PreflightReport? _preflight;
    private List<RunRowVm> _runRows = new();
    private bool _suppressRunsSelection;
    private string? _runsSelectedId;

    // ---------------------------------------------------------------- settings
    private void RefreshSettingsUi()
    {
        if (ScanRootsPanel is null) return;
        _settingsGeneration++;
        GlassEnabledToggle.IsChecked = _config.Appearance.GlassEnabled;
        GlassNatural.IsChecked = _config.Appearance.GlassStyle == GlassStyle.Natural;
        GlassSubtle.IsChecked = _config.Appearance.GlassStyle == GlassStyle.Subtle;
        GlassCrystal.IsChecked = _config.Appearance.GlassStyle == GlassStyle.Crystal;
        WindowsNotificationToggle.IsChecked = _config.Notifications.WindowsToastEnabled;
        WinIslandNotificationToggle.IsChecked = _config.Notifications.WinIslandEnabled;
        WinIslandPortBox.Text = _config.Notifications.WinIslandPort.ToString();
        WinIslandTokenEnvText.Text = "Token 环境变量：" + _config.Notifications.WinIslandTokenEnvironmentVariable;
        DataDirectoryText.Text = _configStore.BaseDirectory;
        DataDirectoryIntro.Text = "设置、缓存、运行记录和日志都只保存在本机。";
        UpdateAppearanceDescription();
        BuildScanRootsPanel();
        BuildIgnoredPanel();
    }

    private void UpdateAppearanceDescription()
    {
        if (GlassDescription is null) return;
        var text = GlassRecipes.Describe(_config.Appearance.GlassStyle);
        if (_sessionGlassDisabled)
            text += " 本次启动传入了 --no-glass，真实折射已临时停用（用于截图或排障），配置未被改写。";
        else if (!_config.Appearance.GlassEnabled)
            text += " 当前使用不透明外观，窗口可正常出现在截图和录屏中。";
        else if (_glassFallback)
            text += " 当前系统拒绝了窗口抓屏排除或抓屏失败，ReleaseDeck 已自动回退为不透明外观。";
        else if (_glassRequested)
            text += " 当前整窗正在使用真实桌面折射。";
        GlassDescription.Text = text;
    }

    private void GlassEnabledToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;
        _config.Appearance.GlassEnabled = GlassEnabledToggle.IsChecked == true;
        SaveConfigOrWarn();
        ApplyGlassSettings();
        UpdateAppearanceDescription();
    }

    private void GlassStyle_Click(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;
        _config.Appearance.GlassStyle = sender == GlassSubtle ? GlassStyle.Subtle
            : sender == GlassCrystal ? GlassStyle.Crystal
            : GlassStyle.Natural;
        SaveConfigOrWarn();
        ApplyGlassSettings();
        UpdateAppearanceDescription();
    }

    private bool SaveNotificationSettingsFromControls()
    {
        if (!int.TryParse(WinIslandPortBox.Text.Trim(), out var port) || port is < 1 or > 65535)
        {
            NotificationSettingsStatus.Text = "端口必须是 1–65535 的整数；未保存通知设置。";
            NotificationSettingsStatus.Foreground = (Brush)FindResource("Danger");
            return false;
        }
        _config.Notifications.WindowsToastEnabled = WindowsNotificationToggle.IsChecked == true;
        _config.Notifications.WinIslandEnabled = WinIslandNotificationToggle.IsChecked == true;
        _config.Notifications.WinIslandPort = port;
        SaveConfigOrWarn();
        return true;
    }

    private void SaveNotificationsButton_Click(object sender, RoutedEventArgs e)
    {
        if (!SaveNotificationSettingsFromControls()) return;
        RefreshSettingsUi();
        NotificationSettingsStatus.Foreground = (Brush)FindResource("InkMuted");
        NotificationSettingsStatus.Text = "通知设置已保存到本机配置。";
    }

    private async void TestNotificationButton_Click(object sender, RoutedEventArgs e)
    {
        if (!SaveNotificationSettingsFromControls()) return;
        NotificationSettingsStatus.Foreground = (Brush)FindResource("InkMuted");
        if (!_config.Notifications.WindowsToastEnabled && !_config.Notifications.WinIslandEnabled)
        {
            NotificationSettingsStatus.Text = "Windows 通知与 WinIslands 推送都处于关闭状态，没有发送。";
            return;
        }
        NotificationSettingsStatus.Text = "正在发送测试通知…";
        try
        {
            var result = await _notifications.NotifyAsync(
                _config,
                "ReleaseDeck 测试通知",
                "通知链路测试：真正完成、失败或有待处理项时，ReleaseDeck 会在本机提醒你。",
                isError: false,
                id: "releasedeck-test-" + DateTimeOffset.Now.ToUnixTimeSeconds());
            var parts = new List<string>();
            parts.Add(result.WindowsShown ? "Windows 通知：已提交给系统通知区" : "Windows 通知：未发送（已关闭或不可用）");
            parts.Add(result.IslandAttempted ? $"WinIslands：{result.IslandMessage}" : "WinIslands：未开启");
            NotificationSettingsStatus.Text = string.Join("  ·  ", parts);
        }
        catch (Exception ex)
        {
            NotificationSettingsStatus.Text = "测试通知失败（不影响发布）：" + _sanitizer.Sanitize(ex.Message);
        }
    }

    private async void CheckIslandButton_Click(object sender, RoutedEventArgs e)
    {
        if (!SaveNotificationSettingsFromControls()) return;
        NotificationSettingsStatus.Foreground = (Brush)FindResource("InkMuted");
        NotificationSettingsStatus.Text = "正在检查 WinIslands 本机接口…";
        var result = await _notifications.CheckIslandAsync(_config.Notifications);
        NotificationSettingsStatus.Text = result.Message + (result.Ok ? "。" : "。请确认 WinIslands 已运行、上岛 API 已启用，端口与这里一致。");
    }

    private async void CheckGhButton_Click(object sender, RoutedEventArgs e)
    {
        CheckGhButton.IsEnabled = false;
        GhStatusText.Text = "正在检查本机 gh CLI…";
        try
        {
            var result = await _github.GetAuthStatusAsync(_sanitizer);
            GhStatusText.Text = (result.LoggedIn ? "gh 可用且已登录。\n" : "gh 未就绪或未登录。\n") + result.Message;
        }
        catch (Exception ex)
        {
            GhStatusText.Text = "无法运行 gh：" + _sanitizer.Sanitize(ex.Message);
        }
        finally
        {
            CheckGhButton.IsEnabled = true;
        }
    }

    private void OpenDataFolderButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(_configStore.BaseDirectory);
            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = "\"" + _configStore.BaseDirectory + "\"",
                UseShellExecute = true,
            });
        }
        catch (Exception ex)
        {
            ConfirmDialog.Alert(this, "无法打开数据目录", _sanitizer.Sanitize(ex.Message));
        }
    }

    private void BuildScanRootsPanel()
    {
        ScanRootsPanel.Children.Clear();
        if (_config.ScanRoots.Count == 0)
        {
            ScanRootsPanel.Children.Add(new TextBlock
            {
                Text = "尚未配置扫描根目录。",
                Style = (Style)FindResource("Body"),
            });
            return;
        }
        foreach (var root in _config.ScanRoots.ToList())
        {
            var row = new Grid { Margin = new Thickness(0, 0, 0, 6) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(new TextBlock
            {
                Text = root,
                FontFamily = (FontFamily)FindResource("MonoFont"),
                FontSize = 11.5,
                Foreground = (Brush)FindResource("InkMuted"),
                TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 12, 0),
            });
            var remove = new Button
            {
                Style = (Style)FindResource("BtnGhost"),
                Content = "移除扫描根",
                FontSize = 11.5,
                Padding = new Thickness(8, 4, 8, 4),
                MinHeight = 0,
            };
            remove.IsEnabled = !_runBusy;
            Grid.SetColumn(remove, 1);
            var captured = root;
            remove.Click += async (_, _) =>
            {
                if (_runBusy) return;
                if (!ConfirmDialog.Show(this, "移除扫描根目录？",
                        "只是不再扫描这个根目录，不会删除、移动或改写其中任何项目文件。已配置的项目策略与运行记录会保留。",
                        "移除扫描根", new[] { captured }))
                    return;
                _config.ScanRoots.RemoveAll(p => PathUtil.EqualsPath(p, captured));
                SaveConfigOrWarn();
                RefreshSettingsUi();
                await RefreshCatalogAsync();
            };
            row.Children.Add(remove);
            ScanRootsPanel.Children.Add(row);
        }
    }

    private void BuildIgnoredPanel()
    {
        IgnoredList.Children.Clear();
        if (_config.RemovedPaths.Count == 0 && _config.IgnoredPaths.Count == 0)
        {
            IgnoredList.Children.Add(new TextBlock
            {
                Text = "没有已移除或已忽略的目录。",
                Style = (Style)FindResource("Body"),
            });
            return;
        }
        foreach (var path in _config.RemovedPaths.ToList())
            AddIgnoredRow("已移除", path, () => _config.RemovedPaths.RemoveAll(p => PathUtil.EqualsPath(p, path)));
        foreach (var path in _config.IgnoredPaths.ToList())
            AddIgnoredRow("已忽略", path, () => _config.IgnoredPaths.RemoveAll(p => PathUtil.EqualsPath(p, path)));
    }

    private void AddIgnoredRow(string kind, string path, Action restore)
    {
        var row = new Border
        {
            Background = UiBrushes.Get("#4D0D1015"),
            BorderBrush = (Brush)FindResource("HairlineSoft"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(9),
            Padding = new Thickness(11, 8, 9, 8),
            Margin = new Thickness(0, 0, 0, 6),
        };
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var badge = new Border
        {
            Background = UiBrushes.Get("#1EFFFFFF"),
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(6, 2, 6, 2),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 9, 0),
            Child = new TextBlock { Text = kind, FontSize = 10.5, Foreground = (Brush)FindResource("InkMuted") },
        };
        grid.Children.Add(badge);
        var text = new TextBlock
        {
            Text = path,
            Style = (Style)FindResource("Mono"),
            FontSize = 11,
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 10, 0),
        };
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);
        var restoreButton = new Button
        {
            Style = (Style)FindResource("BtnGhost"),
            Content = "恢复",
            FontSize = 11.5,
            Padding = new Thickness(8, 4, 8, 4),
            MinHeight = 0,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(restoreButton, 2);
        restoreButton.Click += async (_, _) =>
        {
            if (_runBusy) return;
            restore();
            SaveConfigOrWarn();
            RefreshSettingsUi();
            await RefreshCatalogAsync();
        };
        grid.Children.Add(restoreButton);
        row.Child = grid;
        IgnoredList.Children.Add(row);
    }

    private async void AddScanRootButton_Click(object sender, RoutedEventArgs e)
    {
        if (_runBusy) return;
        var dialog = new OpenFolderDialog
        {
            Title = "添加扫描根目录（只读）",
            Multiselect = false,
        };
        if (_config.ScanRoots.FirstOrDefault() is { } root) dialog.InitialDirectory = root;
        if (dialog.ShowDialog(this) != true) return;
        var path = PathUtil.NormalizeDirectory(dialog.FolderName);
        if (!Directory.Exists(path)) return;
        if (!_config.ScanRoots.Any(p => PathUtil.EqualsPath(p, path)))
            _config.ScanRoots.Add(path);
        SaveConfigOrWarn();
        RefreshSettingsUi();
        await RefreshCatalogAsync();
    }

    private async void RescanButton_Click(object sender, RoutedEventArgs e)
    {
        await RefreshCatalogAsync();
    }

    // ---------------------------------------------------------------- preflight
    private async void PreflightRefreshButton_Click(object sender, RoutedEventArgs e)
    {
        await RunPreflightAsync();
    }

    private async Task RunPreflightAsync()
    {
        if (_selected is null) return;
        var requested = _selected;
        _preflightCts?.Cancel();
        _preflightCts = new CancellationTokenSource();
        var token = _preflightCts.Token;
        var generation = ++_preflightGeneration;
        PreflightRefreshButton.IsEnabled = false;
        PreflightTitle.Text = "只读预检 · " + requested.Name;
        PreflightSummary.Text = "正在只读刷新版本、Git、releases 与疑似密钥；不会向项目写入文件…";
        PreflightList.ItemsSource = Array.Empty<FindingRowVm>();
        try
        {
            var fresh = await _scanner.ScanProjectAsync(requested.ProjectRoot, _config, _remoteCache, token);
            if (generation != _preflightGeneration) return;
            var index = _catalog.Projects.FindIndex(p => p.Id == fresh.Id);
            if (index >= 0) _catalog.Projects[index] = fresh;
            else _catalog.Projects.Add(fresh);
            try { _catalogStore.Save(_catalog); } catch { }
            _allRows = _catalog.Projects.Select(p => new ProjectRowVm(p)).ToList();
            _suspendAutoPreflight = true;
            try { ApplyProjectFilter(fresh.Id, autoSelect: true); }
            finally { _suspendAutoPreflight = false; }
            UpdateSidebar();
            if (_selected is null) return;
            if (_selected.Id != fresh.Id)
            {
                _ = RunPreflightAsync();
                return;
            }
            var project = _selected;
            var report = await _preflightService.RunAsync(project, _config, token);
            if (generation != _preflightGeneration || _selected?.Id != project.Id) return;
            _preflight = report;
            RenderPreflight(report, project);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            if (generation != _preflightGeneration) return;
            PreflightSummary.Text = "预检未能完成：" + _sanitizer.Sanitize(ex.Message);
        }
        finally
        {
            if (generation == _preflightGeneration) PreflightRefreshButton.IsEnabled = true;
        }
    }

    private void RenderPreflight(PreflightReport report, ProjectRecord project)
    {
        var total = report.Findings.Count;
        PreflightTitle.Text = "只读预检 · " + project.Name + (report.Version is null ? "" : " · " + report.Version);
        PreflightSummary.Text = $"阻断 {report.ErrorCount}  ·  注意 {report.WarningCount}  ·  通过 {report.PassCount}  ·  共 {total} 项  ·  只读检查，未修改任何项目文件";
        var rows = report.Findings.Where(f => f.Severity != PreflightSeverity.Pass)
            .Select(f => new FindingRowVm(f, project.ProjectRoot)).ToList();
        PreflightList.ItemsSource = rows;
        if (rows.Count == 0)
            PreflightSummary.Text += "  ·  全部通过。";
    }

    // ---------------------------------------------------------------- run history
    private void RunsRefreshButton_Click(object sender, RoutedEventArgs e) => UpdateRunsView();

    private void UpdateRunsView()
    {
        _runRows = _runStore.LoadAll().Select(r => new RunRowVm(r)).ToList();
        _suppressRunsSelection = true;
        RunsList.ItemsSource = _runRows;
        RunRowVm? chosen = null;
        if (_runRows.Count > 0)
        {
            chosen = _runRows.FirstOrDefault(r => r.Record.Id == _runsSelectedId) ?? _runRows[0];
            RunsList.SelectedItem = chosen;
        }
        else
        {
            RunsList.SelectedItem = null;
        }
        _suppressRunsSelection = false;
        if (chosen is null)
        {
            RunDetailTitle.Text = "还没有发布记录";
            RunDetailSubtitle.Text = "完成一次发布向导后，这里会保存步骤结果与打码日志；记录只存在本机应用数据目录。";
            RunStepsList.ItemsSource = null;
            RunLogBox.Text = "";
            _runsSelectedId = null;
            return;
        }
        ShowRunDetail(chosen.Record);
    }

    private void RunsList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressRunsSelection) return;
        if (RunsList.SelectedItem is RunRowVm row) ShowRunDetail(row.Record);
    }

    private void ShowRunDetail(RunRecord record)
    {
        _runsSelectedId = record.Id;
        RunDetailTitle.Text = $"{record.ProjectName}  {record.Version}  ·  {RunOutcomeLabel(record.Outcome)}";
        var subtitle = new List<string>();
        subtitle.Add(record.Summary);
        var repo = record.Repo is null ? null : $"{record.Repo} {record.Tag}";
        if (repo is not null) subtitle.Add(repo);
        if (!string.IsNullOrWhiteSpace(record.ReleaseUrl)) subtitle.Add(record.ReleaseUrl!);
        if (!string.IsNullOrWhiteSpace(record.Error)) subtitle.Add(record.Error!);
        RunDetailSubtitle.Text = string.Join("\n", subtitle.Where(s => !string.IsNullOrWhiteSpace(s)));
        RunStepsList.ItemsSource = record.Steps.Select((step, i) => new StepRowVm(step, i)).ToList();
        RunLogBox.Text = _runStore.ReadLog(record);
        RunLogBox.ScrollToEnd();
    }

    private static string RunOutcomeLabel(RunOutcome outcome) => outcome switch
    {
        RunOutcome.Succeeded => "完成",
        RunOutcome.Warning => "完成，有待处理项",
        RunOutcome.Failed => "失败",
        RunOutcome.Cancelled => "已取消",
        RunOutcome.CleanupPending => "已发布 / 已完成，清理待处理",
        _ => "运行中",
    };
}
