using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ReleaseDeck.Core;

namespace ReleaseDeck.App;

public partial class MainWindow
{
    private readonly TaskCompletionSource<bool> _initialScanTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>
    /// Diagnostic mode used by --snapshot. It runs after the real window is shown and exercises the
    /// same code paths as a user selecting a project, opening preflight, settings and history.
    /// </summary>
    internal async Task RunAutomationSnapshotsAsync(string directory)
    {
        await _initialScanTcs.Task;
        Directory.CreateDirectory(directory);
        await WaitForUiAsync(160);

        ProjectRowVm? pick = null;
        if (!string.IsNullOrWhiteSpace(_options.SnapshotProject))
            pick = _rows.FirstOrDefault(r => r.Name.Equals(_options.SnapshotProject, StringComparison.OrdinalIgnoreCase));
        pick ??= _rows.FirstOrDefault(r => r.Name.Equals("LiquidWidget", StringComparison.OrdinalIgnoreCase));
        pick ??= _rows.FirstOrDefault(r => r.NeedsAttention) ?? _rows.FirstOrDefault();
        if (pick is not null)
        {
            _suppressSelection = true;
            ProjectList.SelectedItem = pick;
            _suppressSelection = false;
            ProjectList.ScrollIntoView(pick);
            SelectProject(pick.Record);
        }
        await WaitForUiAsync();
        await CaptureWindowAsync(Path.Combine(directory, "01-overview.png"));

        EvidenceExpander.IsExpanded = true;
        OperationsExpander.IsExpanded = true;
        await WaitForUiAsync();
        await CaptureWindowAsync(Path.Combine(directory, "01b-overview-details.png"));
        EvidenceExpander.IsExpanded = false;
        OperationsExpander.IsExpanded = false;
        await WaitForUiAsync(30);

        ShowDetailTab(DetailTab.Preflight);
        if (_selected is not null)
            await RunPreflightAsync();
        await WaitForUiAsync();
        await CaptureWindowAsync(Path.Combine(directory, "02-preflight.png"));

        ShowDetailTab(DetailTab.Publish);
        await WaitForUiAsync();
        await CaptureWindowAsync(Path.Combine(directory, "03-publish.png"));

        ShowSection(UiSection.Settings);
        await WaitForUiAsync();
        await CaptureWindowAsync(Path.Combine(directory, "04-settings.png"));
        SettingsView.ScrollToVerticalOffset(410);
        await WaitForUiAsync();
        await CaptureWindowAsync(Path.Combine(directory, "05-settings-more.png"));
        SettingsView.ScrollToVerticalOffset(860);
        await WaitForUiAsync();
        await CaptureWindowAsync(Path.Combine(directory, "06-settings-scan.png"));

        ShowSection(UiSection.Runs);
        await WaitForUiAsync();
        await CaptureWindowAsync(Path.Combine(directory, "07-runs.png"));

        if (_selected is not null)
        {
            var confirm = new ConfirmDialog();
            confirm.TitleText.Text = "最终确认 · 上传草稿 Release";
            confirm.MessageText.Text = "这是远端写入前的最终确认。确认只会创建草稿并上传上述资产，不会直接公开 Release，也不会改动本地文件。";
            confirm.ConfirmButton.Content = "上传到草稿并核对";
            confirm.CancelButton.Content = "暂不上传";
            confirm.DetailsScroller.Visibility = Visibility.Visible;
            var sampleLines = new[]
            {
                "仓库：JudeKwong/WinIslands", "Tag：v3.4.0（--verify-tag；不创建、不推送 tag）", "标题：WinIslands 3.4.0", "",
                "远端全量资产（3 项）：", "  · WinIslands-3.4.0-win-x64.exe   73.2 MB", "  · WinIslands-3.4.0-windows-portable.zip   71.8 MB", "  · SHA256SUMS.txt   1 KB", "",
                "ReleaseDeck 不会改动或删除这些本地文件。",
            };
            foreach (var line in sampleLines)
                confirm.DetailsPanel.Children.Add(new TextBlock { Text = line, FontSize = 12.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 6), Foreground = (Brush)FindResource("InkMuted") });
            await CaptureDialogAsync(confirm, Path.Combine(directory, "08-dialog-confirm.png"));

            var samplePolicy = new ProjectPolicy
            {
                Repository = _selected.GitHubRepository ?? "owner/project",
                ChangelogPath = "CHANGELOG.md",
            };
            var policy = new PolicyEditorWindow(_selected, samplePolicy);
            await CaptureDialogAsync(policy, Path.Combine(directory, "09-dialog-policy.png"));
            var selectedVersion = _selected.Version.Adopted;
            if (selectedVersion is not null)
            {
                var releaseDirectory = Path.Combine(_selected.ProjectRoot, _selected.ReleaseFolder, selectedVersion.ToString());
                var picked = SafeFileWalker.EnumerateFiles(releaseDirectory, 64, new HashSet<string>(StringComparer.OrdinalIgnoreCase))
                    .OrderBy(f => f, StringComparer.OrdinalIgnoreCase).Take(2)
                    .Select(f => PathUtil.RelativePath(releaseDirectory, f).Replace('\\', '/')).ToList();
                if (picked.Count > 0)
                {
                    var picker = new PolicyEditorWindow(_selected, new ProjectPolicy
                    {
                        Repository = _selected.GitHubRepository ?? "owner/project",
                        ChangelogPath = "CHANGELOG.md",
                        RemoteAssets = picked,
                    });
                    await CaptureDialogAsync(picker, Path.Combine(directory, "09b-dialog-policy-picker.png"));
                }
            }

            var sampleVersion = new ReleaseVersion(1, 2, 3);
            var sampleDraft = new ChangelogDraft
            {
                TargetPath = Path.Combine(_selected.ProjectRoot, "CHANGELOG.md"),
                FileExists = true,
                OriginalContent = "# Changelog\n\nIntro line.\n\n## 1.2.2 · 2026-12-01\n\n- previous change\n",
                NewSection = "## 1.2.3 · 2026-12-26\n\n- 请把本行替换为本次版本的主要变更（ReleaseDeck 只生成草稿，写入前由你确认）。",
                Newline = "\n",
                ReferenceCommits = new() { "a1b2c3d\tui: refine glass rim highlight", "e4f5a6b\tdocs: describe release checks" },
            };
            sampleDraft.ProposedContent = ChangelogService.ComposeProposed(sampleDraft, sampleDraft.NewSection, sampleVersion);
            var changelog = new ChangelogDialog(sampleDraft, sampleVersion, _selected);
            await CaptureDialogAsync(changelog, Path.Combine(directory, "10-dialog-changelog.png"));

        }

        ShowSection(UiSection.Projects);
        ShowDetailTab(DetailTab.Overview);
        SettingsView.ScrollToVerticalOffset(0);
        await WaitForUiAsync();
        File.WriteAllText(Path.Combine(directory, "snapshot-info.txt"),
            $"project={_selected?.Name}\nversion={_selected?.Version.Adopted}\nrows={_rows.Count}\nallRows={_allRows.Count}\n");
    }

    private async Task WaitForUiAsync(int extraDelayMs = 60)
    {
        await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        if (extraDelayMs > 0) await Task.Delay(extraDelayMs);
        await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Render);
    }

    private async Task CaptureWindowAsync(string path)
    {
        await WaitForUiAsync(0);
        WindowRoot.UpdateLayout();
        var dpi = VisualTreeHelper.GetDpi(WindowRoot);
        var width = Math.Max(1, (int)Math.Round(WindowRoot.ActualWidth * dpi.DpiScaleX));
        var height = Math.Max(1, (int)Math.Round(WindowRoot.ActualHeight * dpi.DpiScaleY));
        var bitmap = new RenderTargetBitmap(width, height, 96 * dpi.DpiScaleX, 96 * dpi.DpiScaleY, PixelFormats.Pbgra32);
        bitmap.Render(WindowRoot);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        await using var file = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read);
        encoder.Save(file);
        WriteTextDiagnostics(WindowRoot, path);
    }

    private async Task CaptureDialogAsync(Window dialog, string path)
    {
        dialog.Owner = this;
        dialog.ShowInTaskbar = false;
        dialog.ShowActivated = false;
        dialog.WindowStartupLocation = WindowStartupLocation.Manual;
        dialog.Left = Left + 70;
        dialog.Top = Top + 45;
        dialog.Show();
        await WaitForUiAsync(90);
        if (dialog.Content is FrameworkElement root)
        {
            root.UpdateLayout();
            var dpi = VisualTreeHelper.GetDpi(root);
            var width = Math.Max(1, (int)Math.Round(root.ActualWidth * dpi.DpiScaleX));
            var height = Math.Max(1, (int)Math.Round(root.ActualHeight * dpi.DpiScaleY));
            var bitmap = new RenderTargetBitmap(width, height, 96 * dpi.DpiScaleX, 96 * dpi.DpiScaleY, PixelFormats.Pbgra32);
            bitmap.Render(root);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            await using var file = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read);
            encoder.Save(file);
            WriteTextDiagnostics(root, path);
        }
        dialog.Close();
        await WaitForUiAsync(30);
    }

    private static void WriteTextDiagnostics(FrameworkElement root, string pngPath)
    {
        try
        {
            var lines = new List<string>();
            foreach (var box in FindVisuals<TextBox>(root))
            {
                var host = FindVisuals<ScrollViewer>(box).FirstOrDefault(v => v.Name == "PART_ContentHost");
                var view = host is null ? null : FindVisuals<FrameworkElement>(host).FirstOrDefault(v => v.GetType().Name == "TextBoxView");
                var text = (box.Text ?? "").Replace("\r", " ").Replace("\n", " ");
                if (text.Length > 64) text = text[..64] + "…";
                lines.Add($"{box.Name}|text={text}|actual={box.ActualWidth:0.#}x{box.ActualHeight:0.#}|visible={box.IsVisible}|padding={box.Padding}|host={(host is null ? "null" : $"{host.ActualWidth:0.#}x{host.ActualHeight:0.#}")}|view={(view is null ? "null" : $"{view.ActualWidth:0.#}x{view.ActualHeight:0.#},clip={view.Clip}")}");
            }
            File.WriteAllLines(Path.ChangeExtension(pngPath, ".textboxes.txt"), lines, new UTF8Encoding(false));
        }
        catch { /* diagnostics must never break a snapshot */ }
    }

    private static IEnumerable<T> FindVisuals<T>(DependencyObject root) where T : DependencyObject
    {
        if (root is T typed) yield return typed;
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            foreach (var nested in FindVisuals<T>(child)) yield return nested;
        }
    }

    internal async Task RunLiveProbeAsync(int seconds)
    {
        await _initialScanTcs.Task;
        await Task.Delay(TimeSpan.FromSeconds(seconds));
        var lines = new[]
        {
            "time=" + DateTimeOffset.Now.ToString("O"),
            "glassConfigEnabled=" + _config.Appearance.GlassEnabled,
            "glassStyle=" + _config.Appearance.GlassStyle,
            "sessionGlassDisabled=" + _sessionGlassDisabled,
            "glassRequested=" + _glassRequested,
            "glassFallback=" + _glassFallback,
            "glassIsActive=" + Glass.IsActive,
            "glassHasFailed=" + Glass.HasFailed,
            "windowState=" + WindowState,
            "windowActual=" + $"{(int)WindowRoot.ActualWidth}x{(int)WindowRoot.ActualHeight}",
            "renderTier=" + (System.Windows.Media.RenderCapability.Tier >> 16),
            "selected=" + (_selected?.Name ?? "(none)"),
            "projects=" + _allRows.Count,
            "rows=" + _rows.Count,
        };
        var dir = _configStore.LogsDirectory;
        Directory.CreateDirectory(dir);
        File.WriteAllLines(Path.Combine(dir, "live-probe.txt"), lines);
    }

    /// <summary>
    /// Diagnostic --ui-pipeline-test entry. Modal dialogs are represented by UiAutomation, but
    /// everything else is the real WPF orchestration and the real Core services.
    /// </summary>
    internal async Task RunAutomatedPipelineAsync(string resultPath)
    {
        await _initialScanTcs.Task;
        await WaitForUiAsync(100);
        Directory.CreateDirectory(Path.GetDirectoryName(resultPath)!);
        object? result = null;
        ProjectRowVm? pick = _options.UiPipelineProject is null
            ? _rows.FirstOrDefault()
            : _rows.FirstOrDefault(r => r.Name.Equals(_options.UiPipelineProject, StringComparison.OrdinalIgnoreCase));
        if (pick is null)
        {
            result = new { ok = false, error = "project not found in scanned rows", wanted = _options.UiPipelineProject, available = _rows.Select(r => r.Name).ToArray() };
            File.WriteAllText(resultPath, JsonSerializer.Serialize(result, JsonDefaults.Options), new UTF8Encoding(false));
            return;
        }
        _suppressSelection = true;
        ProjectList.SelectedItem = pick;
        _suppressSelection = false;
        SelectProject(pick.Record);
        await WaitForUiAsync();
        ShowSection(UiSection.Projects);
        TabPublish.IsChecked = true;
        ShowDetailTab(DetailTab.Publish);
        await WaitForUiAsync();

        Exception? failure = null;
        try
        {
            await StartPublishAsync();
            // Test-only simulation of the user removing a fixture-created untracked artifact
            // after the clean-Git pause. Only the named QA artifact inside the selected fixture
            // is ever touched; production flows never set this path or delete files here.
            if (_awaitingCleanGitToPublish && !string.IsNullOrWhiteSpace(UiAutomation.CleanupTestPath))
            {
                var cleanPath = Path.GetFullPath(UiAutomation.CleanupTestPath);
                if (Path.GetFileName(cleanPath).Equals("stray-build.tmp", StringComparison.OrdinalIgnoreCase) &&
                    PathUtil.IsInsideDirectory(cleanPath, pick.Record.ProjectRoot) && File.Exists(cleanPath))
                {
                    File.Delete(cleanPath);
                    await ResumeFormalRemoteAsync();
                }
            }
        }
        catch (Exception ex)
        {
            failure = ex;
            await HandleUnexpectedPublishErrorAsync(ex);
        }

        var run = _currentRun;
        var releaseDir = run is null ? null : Path.Combine(run.ProjectRoot, _config.FindPolicy(run.ProjectRoot).ReleaseFolder, run.Version);
        string[] releaseFiles = Array.Empty<string>();
        if (releaseDir is not null && Directory.Exists(releaseDir))
        {
            releaseFiles = Directory.EnumerateFiles(releaseDir, "*", SearchOption.AllDirectories)
                .Select(p => Path.GetRelativePath(releaseDir, p).Replace('\\', '/'))
                .OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToArray();
        }
        result = new
        {
            ok = failure is null && run is not null && run.Outcome is RunOutcome.Succeeded or RunOutcome.Warning,
            project = pick.Record.Name,
            projectRoot = pick.Record.ProjectRoot,
            version = pick.Record.Version.Adopted?.ToString(),
            runId = run?.Id,
            outcome = run?.Outcome.ToString(),
            summary = run?.Summary,
            error = run?.Error,
            repo = run?.Repo,
            tag = run?.Tag,
            releaseUrl = run?.ReleaseUrl,
            steps = run?.Steps.Select(s => new { kind = s.Kind.ToString(), status = s.Status.ToString(), summary = s.Summary }).ToArray(),
            logFile = run is null ? null : _runStore.GetLogPath(run),
            releaseFiles,
            pendingReleaseId = _pendingReleaseId,
            awaitingCleanGit = _awaitingCleanGitToPublish,
            thrown = failure?.ToString(),
        };
        File.WriteAllText(resultPath, JsonSerializer.Serialize(result, JsonDefaults.Options), new UTF8Encoding(false));
    }

    internal async Task RunNotificationProbeAsync(string resultPath)
    {
        await _initialScanTcs.Task;
        await WaitForUiAsync(80);
        var outcome = await _notifications.NotifyAsync(
            _config,
            "ReleaseDeck notify probe",
            "Local notification and WinIslands endpoint test. No secrets.",
            isError: false,
            id: "releasedeck-notify-probe");
        await Task.Delay(400);
        Directory.CreateDirectory(Path.GetDirectoryName(resultPath)!);
        File.WriteAllText(resultPath, JsonSerializer.Serialize(new
        {
            windowsEnabled = _config.Notifications.WindowsToastEnabled,
            winIslandEnabled = _config.Notifications.WinIslandEnabled,
            winIslandPort = _config.Notifications.WinIslandPort,
            windowsShown = outcome.WindowsShown,
            islandAttempted = outcome.IslandAttempted,
            islandOk = outcome.IslandOk,
            islandMessage = outcome.IslandMessage,
            glassFallback = _glassFallback,
        }, JsonDefaults.Options), new UTF8Encoding(false));
    }
}
