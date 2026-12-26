using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using ReleaseDeck.Core;

namespace ReleaseDeck.App;

public partial class MainWindow
{
    private RunRecord? _currentRun;
    private ProjectRecord? _runProject;
    private ReleaseVersion? _runVersion;
    private ProjectPolicy? _runPolicy;
    private RunLogWriter? _runLogWriter;
    private bool _runBusy;
    private bool _stopRequested;
    private long? _pendingReleaseId;
    private List<PlannedAsset>? _pendingAssetPlan;
    private bool _awaitingCleanGitToPublish;
    private string? _releaseNotesSection;

    private void ResetPublishViewForSelection()
    {
        if (_runBusy) return;
        _currentRun = null;
        _runProject = null;
        _runVersion = null;
        _runPolicy = null;
        _pendingReleaseId = null;
        _pendingAssetPlan = null;
        _awaitingCleanGitToPublish = false;
        _releaseNotesSection = null;
        _stopRequested = false;
        PublishLogBox.Text = "";
        PublishLogHint.Text = "尚未开始 · 日志会保存在应用数据目录";
        RenderPublishView();
    }

    private void RenderPublishView()
    {
        if (StepList is null) return;
        var steps = _currentRun?.Steps ?? RunStore.CreateDefaultSteps();
        StepList.ItemsSource = steps.Select((step, i) => new StepRowVm(step, i)).ToList();
        if (_currentRun is null)
        {
            PublishSummary.Text = "预检、检查现有产物、日志、远端核对都有明确门禁；任何一步失败都会停下。";
            PublishInstructionTitle.Text = "尚未开始";
            PublishInstructionDetail.Text = "请先在“发布设置”中确认上传到哪里、上传哪些文件。ReleaseDeck 只使用 releases/<版本> 里已经打好的产物，不运行构建命令，也不删除本地文件。发布不会自动修改版本号、提交或推送代码。";
            PublishActionButton.Content = "开始发布";
            PublishActionButton.IsEnabled = !_runBusy;
            PublishActionButton.Visibility = Visibility.Visible;
            PublishCancelButton.Visibility = Visibility.Collapsed;
            PublishCancelButton.IsEnabled = false;
            return;
        }

        var run = _currentRun;
        PublishSummary.Text = run.Summary;
        PublishActionButton.Visibility = Visibility.Visible;
        if (_runBusy)
        {
            var running = run.Steps.FirstOrDefault(s => s.Status == PublishStepStatus.Running);
            PublishInstructionTitle.Text = "正在执行发布向导";
            PublishInstructionDetail.Text = (running is null ? "正在准备下一步…" : $"当前步骤：{running.Title} · {running.Summary}") +
                "  日志实时显示在下方；停止只会在上传进程自行退出后生效，不会结束任何进程。";
            PublishActionButton.Content = "执行中…";
            PublishActionButton.IsEnabled = false;
            PublishCancelButton.Visibility = Visibility.Visible;
            PublishCancelButton.IsEnabled = !_stopRequested;
            PublishLogHint.Text = "实时运行中 · 敏感值在显示和保存前打码";
            return;
        }
        PublishCancelButton.Visibility = Visibility.Collapsed;
        PublishCancelButton.IsEnabled = false;
        PublishActionButton.IsEnabled = true;
        if (_awaitingCleanGitToPublish)
        {
            PublishInstructionTitle.Text = "等待 Git 工作区干净后继续";
            PublishInstructionDetail.Text = "CHANGELOG 或已有的未提交改动让工作区不干净。请在外部 Git 客户端手动提交或还原那些改动（ReleaseDeck 不会自动提交、推送或修改版本），然后点下方按钮重新只读检查并继续正式发布。";
            PublishActionButton.Content = "检查 Git 并继续发布";
            PublishLogHint.Text = "已暂停 · 尚未上传任何远端内容";
            return;
        }
        if (_pendingReleaseId is not null)
        {
            PublishInstructionTitle.Text = "草稿已上传并核对，等待正式发布确认";
            PublishInstructionDetail.Text = "继续后只会正式发布已核对的同一个草稿 Release，并再次回读资产；不会重新上传，也不会改动本地文件。";
            PublishActionButton.Content = "继续正式发布";
            PublishLogHint.Text = "已暂停 · 远端只存在草稿 Release";
            return;
        }
        PublishInstructionTitle.Text = run.Outcome switch
        {
            RunOutcome.Succeeded => "本次发布已完成",
            RunOutcome.Warning => "本次发布完成，但有待处理项",
            RunOutcome.Failed => "本次发布失败，已停止",
            RunOutcome.Cancelled => "本次发布已取消",
            _ => "发布运行",
        };
        var detail = run.Summary;
        if (!string.IsNullOrWhiteSpace(run.Error)) detail += "\n" + run.Error;
        PublishInstructionDetail.Text = detail + "\n运行记录和已打码日志可在左侧“发布记录”中查看；点击下方按钮会开始一次新的运行。";
        PublishActionButton.Content = "开始新的发布";
        PublishLogHint.Text = "已结束 · 日志保存在应用数据目录";
    }

    private void SetRunBusy(bool busy)
    {
        _runBusy = busy;
        ProjectList.IsEnabled = !busy;
        AddProjectButton.IsEnabled = !busy;
        AddScanRootButton.IsEnabled = !busy;
        HeaderRefreshButton.IsEnabled = !busy && !_scanning;
        RescanButton.IsEnabled = !busy && !_scanning;
        PreflightRefreshButton.IsEnabled = !busy;
        PolicyButton.IsEnabled = !busy && _selected is not null;
        IgnoreProjectButton.IsEnabled = !busy && _selected is not null;
        RemoveProjectButton.IsEnabled = !busy && _selected is not null;
        RefreshRemoteButton.IsEnabled = !busy && _selected?.GitHubRepository is not null;
        PublishCancelButton.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        PublishCancelButton.IsEnabled = busy && !_stopRequested;
    }

    private void SaveRun(RunRecord run)
    {
        try { _runStore.Save(run); }
        catch (Exception ex) { AppendLog("警告：运行记录未能保存到应用数据目录：" + _sanitizer.Sanitize(ex.Message)); }
    }

    private void BeginStep(RunRecord run, PublishStepKind kind, string summary)
    {
        var step = run.Step(kind);
        step.Status = PublishStepStatus.Running;
        step.Summary = summary;
        step.StartedAtUtc = DateTimeOffset.UtcNow;
        step.FinishedAtUtc = null;
        SaveRun(run);
        RenderPublishView();
    }

    private void FinishStep(RunRecord run, PublishStepKind kind, PublishStepStatus status, string summary)
    {
        var step = run.Step(kind);
        step.StartedAtUtc ??= DateTimeOffset.UtcNow;
        step.Status = status;
        step.Summary = summary;
        step.FinishedAtUtc = DateTimeOffset.UtcNow;
        SaveRun(run);
        RenderPublishView();
    }

    private void OpenRunLog(RunRecord run)
    {
        CloseRunLog();
        try { _runLogWriter = new RunLogWriter(_runStore.GetLogPath(run)); }
        catch (Exception ex) { PublishLogHint.Text = "日志文件不可写：" + _sanitizer.Sanitize(ex.Message); }
    }

    private void CloseRunLog()
    {
        try { _runLogWriter?.Dispose(); } catch { }
        _runLogWriter = null;
    }

    private void AppendLog(string text)
    {
        var safe = _sanitizer.Sanitize(text);
        var line = new LogLine(DateTimeOffset.Now, "info", safe);
        try { _runLogWriter?.Append(line); } catch { }
        void Apply()
        {
            PublishLogBox.AppendText($"[{line.Timestamp:HH:mm:ss}] {safe}\r\n");
            PublishLogBox.ScrollToEnd();
        }
        if (!Dispatcher.CheckAccess()) Dispatcher.BeginInvoke(Apply);
        else Apply();
    }

    private void PublishCancelButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_runBusy || _stopRequested) return;
        _stopRequested = true;
        PublishCancelButton.IsEnabled = false;
        AppendLog("已请求停止：ReleaseDeck 不会结束当前或任何其他进程；当前命令自行退出后不再启动后续步骤。");
        PublishInstructionDetail.Text += "  已请求停止：等待当前命令自行退出，不会结束任何进程。";
    }

    private async void PublishActionButton_Click(object sender, RoutedEventArgs e)
    {
        if (_runBusy) return;
        try
        {
            if (_awaitingCleanGitToPublish)
                await ResumeFormalRemoteAsync();
            else if (_pendingReleaseId is long)
                await PublishPendingReleaseAsync();
            else
                await StartPublishAsync();
        }
        catch (Exception ex)
        {
            await HandleUnexpectedPublishErrorAsync(ex);
        }
    }

    private async Task HandleUnexpectedPublishErrorAsync(Exception ex)
    {
        var message = _sanitizer.Sanitize(ex.Message);
        if (_currentRun is not null && _runBusy)
        {
            var running = _currentRun.Steps.FirstOrDefault(s => s.Status == PublishStepStatus.Running);
            if (running is not null)
                FinishStep(_currentRun, running.Kind, PublishStepStatus.Failed, "未预期错误：" + PathUtil.Shorten(message, 120));
            await FinalizeRunAsync(_currentRun, RunOutcome.Failed, "未预期错误：" + PathUtil.Shorten(message, 160), message, notify: true);
            return;
        }
        SetRunBusy(false);
        RenderPublishView();
        ConfirmDialog.Alert(this, "发布向导没有继续", message);
    }

    private static ProjectPolicy ClonePolicy(ProjectPolicy policy) =>
        JsonSerializer.Deserialize<ProjectPolicy>(JsonSerializer.Serialize(policy, JsonDefaults.Options), JsonDefaults.Options) ?? new ProjectPolicy();

    private string? ValidateRunConfiguration(ProjectRecord project, ProjectPolicy policy, ReleaseVersion version)
    {
        var issues = new List<string>();
        if (string.IsNullOrWhiteSpace(policy.TagTemplate) || !policy.TagTemplate.Contains("{version}", StringComparison.Ordinal))
            issues.Add("Tag 模板必须包含 {version}");
        var folder = policy.ReleaseFolder.Replace('\\', '/');
        if (string.IsNullOrWhiteSpace(folder) || Path.IsPathRooted(folder) || folder.Split('/').Any(s => s == ".."))
            issues.Add("Release 目录必须是项目内相对路径");
        try
        {
            if (ChangelogService.ResolveTargetPath(project, policy) is null)
                issues.Add("找不到 CHANGELOG.md，且策略未指定 Changelog 路径");
        }
        catch (Exception ex)
        {
            issues.Add("CHANGELOG 路径无效：" + ex.Message);
        }
        return issues.Count == 0 ? null : "请先完善发布设置：\n· " + string.Join("\n· ", issues);
    }

    private async Task StartPublishAsync()
    {
        if (_selected is null)
        {
            ConfirmDialog.Alert(this, "请选择项目", "从左侧列表选择一个项目，再开始发布向导。");
            return;
        }
        var selected = _selected;
        var policyFound = _config.TryFindPolicy(selected.ProjectRoot, out var initialPolicy);
        if (!policyFound)
        {
            ConfirmDialog.Alert(this, "还没有发布设置", "请先点“发布设置…”，确认上传的仓库、上传全部还是指定文件，以及本地保留规则。ReleaseDeck 只使用 releases/<版本> 里现成的产物，不运行构建命令。");
            return;
        }
        SetRunBusy(true);
        PublishInstructionTitle.Text = "正在读取最新项目状态…";
        PublishInstructionDetail.Text = "只读刷新版本、Git、发布目录与远端缓存，不修改任何项目文件。";
        ProjectRecord fresh;
        try
        {
            fresh = await _scanner.ScanProjectAsync(selected.ProjectRoot, _config, _remoteCache);
        }
        catch (Exception ex)
        {
            SetRunBusy(false);
            RenderPublishView();
            ConfirmDialog.Alert(this, "无法读取最新项目状态", _sanitizer.Sanitize(ex.Message));
            return;
        }

        // Keep the catalog current for the freshly read project.
        var existingIndex = _catalog.Projects.FindIndex(p => p.Id == fresh.Id);
        if (existingIndex >= 0) _catalog.Projects[existingIndex] = fresh;
        else _catalog.Projects.Add(fresh);
        try { _catalogStore.Save(_catalog); } catch { }
        _allRows = _catalog.Projects.Select(p => new ProjectRowVm(p)).ToList();
        ApplyProjectFilter(fresh.Id, autoSelect: true);

        var version = fresh.Version.Adopted;
        var configError = version is null ? "当前版本无法确定；请先统一版本证据。" : ValidateRunConfiguration(fresh, initialPolicy, version);
        if (configError is not null)
        {
            SetRunBusy(false);
            RenderPublishView();
            ConfirmDialog.Alert(this, "还不能开始发布", configError);
            return;
        }

        var policy = ClonePolicy(initialPolicy);
        var tag = policy.TagTemplate.Replace("{version}", version!.ToString(), StringComparison.OrdinalIgnoreCase);
        var run = _runStore.Create(fresh, version, fresh.GitHubRepository, tag);
        _currentRun = run;
        _runProject = fresh;
        _runVersion = version;
        _runPolicy = policy;
        _pendingReleaseId = null;
        _pendingAssetPlan = null;
        _awaitingCleanGitToPublish = false;
        _releaseNotesSection = null;
        _stopRequested = false;
        PublishLogBox.Clear();
        OpenRunLog(run);
        AppendLog("发布运行已开始：" + run.Id);
        AppendLog($"{fresh.Name} · {version} · {(version.IsPrerelease ? "本地迭代（不上传远端）" : "正式版")}");
        AppendLog("本次只检查现有产物、预览更新日志并发布；不会运行构建命令，也不会删除本地文件。");
        RunHealthCheckBeforeWrite(fresh, policy, version);
        RenderPublishView();

        if (!await RunPreflightStepAsync(run, fresh))
        {
            await FinalizeRunAsync(run, RunOutcome.Failed, "预检存在阻断项，向导已在写入前停止。", "预检未通过；见上方预检页或日志。", notify: true);
            return;
        }

        var releaseDir = EffectiveReleaseDirectory(fresh, policy, version);
        BeginStep(run, PublishStepKind.PrepareArtifacts, "检查 releases 里已生成的产物…");
        if (!Directory.Exists(releaseDir))
        {
            FinishStep(run, PublishStepKind.PrepareArtifacts, PublishStepStatus.Failed, "找不到版本目录；请先生成产物");
            var message = $"没有找到已生成的版本目录：{releaseDir}。请先用你习惯的工具完成构建 / 打包，把成品放到这里再重新开始；ReleaseDeck 不运行构建命令。";
            AppendLog(message);
            await FinalizeRunAsync(run, RunOutcome.Failed, "没有找到现成产物；未写 CHANGELOG、未上传。", message, notify: true);
            return;
        }
        var existingFiles = SafeFileWalker.EnumerateFiles(releaseDir, 64, new HashSet<string>(StringComparer.OrdinalIgnoreCase)).ToList();
        if (existingFiles.Count == 0)
        {
            FinishStep(run, PublishStepKind.PrepareArtifacts, PublishStepStatus.Failed, "版本目录为空；请先生成产物");
            var message = $"版本目录是空的：{releaseDir}。请先生成产物后再开始；ReleaseDeck 不运行构建或打包命令。";
            AppendLog(message);
            await FinalizeRunAsync(run, RunOutcome.Failed, "版本目录为空；没有可发布的内容。", message, notify: true);
            return;
        }
        AppendLog($"检查现有产物：{releaseDir} 中找到 {existingFiles.Count} 个文件；不会运行构建或打包命令。");
        FinishStep(run, PublishStepKind.PrepareArtifacts, PublishStepStatus.Done,
            $"找到 {existingFiles.Count} 个现成文件；不运行构建或打包");

        // Changelog: always preview before writing.
        BeginStep(run, PublishStepKind.Changelog, "生成更新日志草稿与写入预览…");
        ChangelogDraft draft;
        try
        {
            draft = await _changelog.PrepareAsync(fresh, policy, version);
        }
        catch (Exception ex)
        {
            FinishStep(run, PublishStepKind.Changelog, PublishStepStatus.Failed, "无法生成 CHANGELOG 草稿");
            await FinalizeRunAsync(run, RunOutcome.Failed, "无法准备更新日志：" + _sanitizer.Sanitize(ex.Message), _sanitizer.Sanitize(ex.Message), notify: true);
            return;
        }
        if (draft.AlreadyHasVersion)
        {
            _releaseNotesSection = draft.ExistingVersionSection;
            AppendLog($"CHANGELOG 已包含 {version} 的版本段，未重复写入：{draft.TargetPath}");
            FinishStep(run, PublishStepKind.Changelog, PublishStepStatus.Done, $"CHANGELOG 已包含 {version}，未重复写入");
        }
        else
        {
            AppendLog("已生成 CHANGELOG 预览，等待你编辑并确认写入：" + draft.TargetPath);
            var editedSection = ShowChangelogDialog(draft, version, fresh);
            if (editedSection is null)
            {
                FinishStep(run, PublishStepKind.Changelog, PublishStepStatus.Cancelled, "已取消写入；CHANGELOG 未修改");
                await FinalizeRunAsync(run, RunOutcome.Cancelled, "已取消：CHANGELOG 未写入，未上传。", null, notify: false);
                return;
            }
            try
            {
                await _changelog.WriteAsync(draft, editedSection, version, _runStore.GetRunDirectory(run.Id));
                _releaseNotesSection = editedSection;
                AppendLog($"已写入 CHANGELOG：{draft.TargetPath}");
                FinishStep(run, PublishStepKind.Changelog, PublishStepStatus.Done, "已按预览确认写入 CHANGELOG");
            }
            catch (Exception ex)
            {
                FinishStep(run, PublishStepKind.Changelog, PublishStepStatus.Failed, "CHANGELOG 写入失败");
                await FinalizeRunAsync(run, RunOutcome.Failed, "CHANGELOG 写入失败：" + _sanitizer.Sanitize(ex.Message), _sanitizer.Sanitize(ex.Message), notify: true);
                return;
            }
        }

        if (version.IsPrerelease)
        {
            FinishStep(run, PublishStepKind.GitHubRelease, PublishStepStatus.Skipped, "Beta / RC 按规则只保留本地，不上传");
            FinishStep(run, PublishStepKind.VerifyRemote, PublishStepStatus.Skipped, "仅正式版需要核对远端资产");
            AppendLog("Beta / RC：已跳过 GitHub Release 与远端资产核对。");
            await FinalizeRunAsync(run, RunOutcome.Succeeded,
                "本地 Beta / RC 流程完成（未上传；本地产物未改动）。", null, notify: true);
            return;
        }

        // CHANGELOG is a real repository file. Writing it may make Git dirty, and ReleaseDeck
        // must not commit or push on the user's behalf. Pause with a clear manual step instead
        // of immediately failing the remote gate.
        if (fresh.RepositoryRoot is not null)
        {
            GitProbeResult? probe = null;
            try { probe = await ReadOnlyGit.ProbeAsync(fresh.RepositoryRoot); }
            catch { /* the remote gate below reports an unknown Git state */ }
            if (probe is { StatusAvailable: true, Dirty: true })
            {
                PauseForCleanGit(run, probe.ChangedCount);
                return;
            }
        }

        await RunFormalRemoteStageAsync(run, fresh, policy, version);
    }

    private void PauseForCleanGit(RunRecord run, int changedCount)
    {
        _awaitingCleanGitToPublish = true;
        var step = run.Step(PublishStepKind.GitHubRelease);
        step.Status = PublishStepStatus.Blocked;
        step.Summary = "等待 Git 工作区干净；ReleaseDeck 不自动提交或推送";
        step.FinishedAtUtc = DateTimeOffset.UtcNow;
        run.Outcome = RunOutcome.InProgress;
        run.Summary = "已暂停：Git 工作区不干净。请手动提交或还原改动，然后点“检查 Git 并继续发布”。";
        run.FinishedAtUtc = null;
        SaveRun(run);
        AppendLog($"已暂停：Git 工作区有 {changedCount} 项改动（通常来自刚写入的 CHANGELOG）。");
        AppendLog("ReleaseDeck 不会自动提交、推送或改版本号。请在外部 Git 客户端提交/还原改动，再点“检查 Git 并继续发布”；当前没有任何远端写入。");
        CloseRunLog();
        SetRunBusy(false);
        RenderPublishView();
    }

    private async Task ResumeFormalRemoteAsync()
    {
        if (_currentRun is null || _runProject is null || _runVersion is null || _runPolicy is null) return;
        var run = _currentRun;
        SetRunBusy(true);
        OpenRunLog(run);
        AppendLog("继续正式发布：重新只读检查 Git 工作区与版本…");
        RenderPublishView();
        ProjectRecord fresh;
        try { fresh = await _scanner.ScanProjectAsync(_runProject.ProjectRoot, _config, _remoteCache); }
        catch (Exception ex)
        {
            await FinalizeRunAsync(run, RunOutcome.Failed, "重新读取项目失败，未上传。", _sanitizer.Sanitize(ex.Message), notify: true);
            return;
        }
        if (fresh.Version.Adopted is null || !fresh.Version.Adopted.Equals(_runVersion))
        {
            _awaitingCleanGitToPublish = false;
            FinishStep(run, PublishStepKind.GitHubRelease, PublishStepStatus.Failed, "版本在暂停期间发生变化，未继续发布");
            await FinalizeRunAsync(run, RunOutcome.Failed, "恢复发布时发现版本已变化；未上传，请重新开始一次发布。", "运行版本与当前扫描版本不一致。", notify: true);
            return;
        }
        _runProject = fresh;
        if (fresh.GitDirty == true)
        {
            var step = run.Step(PublishStepKind.GitHubRelease);
            step.Status = PublishStepStatus.Blocked;
            step.Summary = $"仍在等待 Git 工作区干净（{fresh.GitChangedCount} 项改动）；未上传";
            step.FinishedAtUtc = DateTimeOffset.UtcNow;
            SaveRun(run);
            AppendLog($"Git 工作区仍有 {fresh.GitChangedCount} 项改动；已保持暂停，没有上传任何远端内容。");
            CloseRunLog();
            SetRunBusy(false);
            RenderPublishView();
            ConfirmDialog.Alert(this, "Git 工作区仍不干净",
                $"仍有 {fresh.GitChangedCount} 项改动（或新产生了改动）。请在外部 Git 客户端提交或还原后再点“检查 Git 并继续发布”。ReleaseDeck 不会自动提交、推送或结束任何进程。");
            return;
        }
        _awaitingCleanGitToPublish = false;
        await RunFormalRemoteStageAsync(run, fresh, _runPolicy, _runVersion);
    }

    private string? ShowChangelogDialog(ChangelogDraft draft, ReleaseVersion version, ProjectRecord project)
    {
        if (UiAutomation.Enabled)
            return draft.NewSection;
        var dialog = new ChangelogDialog(draft, version, project) { Owner = this };
        return dialog.ShowDialog() == true ? dialog.EditedSection : null;
    }

    private static string EffectiveReleaseDirectory(ProjectRecord project, ProjectPolicy policy, ReleaseVersion version)
    {
        var folder = string.IsNullOrWhiteSpace(policy.ReleaseFolder) ? project.ReleaseFolder : policy.ReleaseFolder;
        return PathUtil.NormalizeDirectory(Path.Combine(project.ProjectRoot, folder, version.ToString()));
    }

    private void RunHealthCheckBeforeWrite(ProjectRecord fresh, ProjectPolicy policy, ReleaseVersion version)
    {
        AppendLog("发布前检查（只使用现有产物，不运行构建或打包命令）：");
        AppendLog("  · 上传范围：" +
                  (policy.RemoteAssets.Count == 0 ? "版本目录全部文件" : "指定文件 + " + policy.RemoteAssets.Count + " 条规则"));
        AppendLog("  · Tag 模板：" + policy.TagTemplate.Replace("{version}", version.ToString(), StringComparison.OrdinalIgnoreCase));
        AppendLog("  · 版本号不会被自动修改；代码不会被自动提交或推送。");
    }

    private async Task<bool> RunPreflightStepAsync(RunRecord run, ProjectRecord project)
    {
        BeginStep(run, PublishStepKind.Preflight, "正在只读预检…");
        PreflightReport report;
        try
        {
            report = await _preflightService.RunAsync(project, _config);
        }
        catch (Exception ex)
        {
            FinishStep(run, PublishStepKind.Preflight, PublishStepStatus.Failed, "预检执行失败");
            AppendLog("预检执行失败：" + _sanitizer.Sanitize(ex.Message));
            return false;
        }
        _preflight = report;
        if (_selected?.Id == project.Id)
            RenderPreflight(report, project);
        AppendLog($"预检汇总：阻断 {report.ErrorCount} · 注意 {report.WarningCount} · 通过 {report.PassCount}");
        foreach (var error in report.Findings.Where(f => f.Severity == PreflightSeverity.Error).Take(12))
            AppendLog("  [阻断] " + error.Title + (error.RelativePath is null ? "" : " · " + error.RelativePath));
        foreach (var warning in report.Findings.Where(f => f.Severity == PreflightSeverity.Warning).Take(8))
            AppendLog("  [注意] " + warning.Title);
        if (report.ErrorCount > 0)
        {
            FinishStep(run, PublishStepKind.Preflight, PublishStepStatus.Failed,
                $"只读预检未通过：{report.ErrorCount} 个阻断项，写入前已停止");
            return false;
        }
        FinishStep(run, PublishStepKind.Preflight, PublishStepStatus.Done,
            $"通过（{report.WarningCount} 个注意项）· 只读");
        return true;
    }

    // ---------------------------------------------------------------- remote stage
    private async Task RunFormalRemoteStageAsync(RunRecord run, ProjectRecord fresh, ProjectPolicy policy, ReleaseVersion version)
    {
        BeginStep(run, PublishStepKind.GitHubRelease, "检查远端 tag、已有 Release 与全量资产清单…");
        var prepError = await ValidateRemotePreconditionsAsync(run, fresh, policy, version);
        if (prepError is not null)
        {
            FinishStep(run, PublishStepKind.GitHubRelease, PublishStepStatus.Failed, PathUtil.Shorten(prepError, 120));
            AppendLog("远端前检查未通过：" + prepError);
            await FinalizeRunAsync(run, RunOutcome.Failed, "正式发布前检查未通过：" + PathUtil.Shorten(prepError, 180), prepError, notify: true);
            return;
        }

        var repo = fresh.GitHubRepository!;
        var tag = policy.TagTemplate.Replace("{version}", version.ToString(), StringComparison.OrdinalIgnoreCase);
        var plan = ReleaseAssetPlanner.Plan(EffectiveReleaseDirectory(fresh, policy, version), policy.RemoteAssets, version);
        if (!plan.IsValid)
        {
            var error = DescribeAssetPlanError(plan);
            FinishStep(run, PublishStepKind.GitHubRelease, PublishStepStatus.Failed, "全量资产清单不完整或冲突");
            AppendLog("资产清单检查未通过：" + error);
            await FinalizeRunAsync(run, RunOutcome.Failed, "全量资产清单检查未通过，未上传。", error, notify: true);
            return;
        }
        run.Assets = plan.Assets.Select(a => new RunAssetRecord { AssetName = a.AssetName, LocalPath = a.LocalPath, Size = a.Size }).ToList();

        var title = $"{fresh.Name} {version}";
        var notesFile = _runStore.GetNotesPath(run);
        var notes = _releaseNotesSection;
        if (string.IsNullOrWhiteSpace(notes))
        {
            try
            {
                var target = ChangelogService.ResolveTargetPath(fresh, policy);
                if (target is not null && File.Exists(target))
                    notes = ChangelogService.ExtractVersionSection(await File.ReadAllTextAsync(target, Encoding.UTF8), version);
            }
            catch { }
        }
        notes ??= $"## {title}\n\n- 正式版发布；资产清单由 ReleaseDeck 核对。";
        Directory.CreateDirectory(_runStore.GetRunDirectory(run.Id));
        await File.WriteAllTextAsync(notesFile, notes.EndsWith('\n') ? notes : notes + "\n", new UTF8Encoding(false));

        var lines = new List<string>
        {
            "仓库：" + repo,
            "Tag：" + tag + "   （使用 --verify-tag；不存在就失败，不创建或推送 tag / 代码）",
            "标题：" + title,
            $"本地提交：{(fresh.GitHeadCommit is { Length: >= 7 } h ? h[..7] : "—")}  ·  分支 {fresh.GitBranch ?? "—"}  ·  Git 工作区 {(fresh.GitDirty == false ? "干净" : "不干净/未知")}",
            "",
            $"远端全量资产（{plan.Assets.Count} 项）：",
        };
        lines.AddRange(plan.Assets.Select(a => $"  · {a.AssetName}   {FormatBytes(a.Size)}   ←   {DisplayPath(fresh, a.LocalPath)}"));
        lines.Add("");
        lines.AddRange(new[]
        {
            "执行顺序：确认后先创建草稿 Release 并上传全部资产 → 回读草稿核对缺失 / 多余 / 大小 → 再次确认正式发布 → 回读确认已发布且资产仍一致。",
            "任何核对不符都会停止，不继续发布；不自动删除远端草稿。ReleaseDeck 不会删除或改动你的本地文件。Token 不保存，gh 认证由本机 CLI 提供。",
        });

        if (!ConfirmDialog.Show(this, "最终确认 · 上传草稿 Release",
                "这是远端写入前的最终确认。确认只会创建草稿并上传上述资产，不会直接公开 Release，也不会改动本地文件。",
                "上传到草稿并核对", lines, danger: false, width: 760))
        {
            FinishStep(run, PublishStepKind.GitHubRelease, PublishStepStatus.Cancelled, "等待最终确认时取消；远端未写入");
            await FinalizeRunAsync(run, RunOutcome.Cancelled, "已取消：没有上传任何远端内容。", null, notify: false);
            return;
        }

        BeginStep(run, PublishStepKind.GitHubRelease, "正在创建草稿 Release 并上传全部资产…");
        AppendLog($"创建草稿 Release：{repo} · {tag} · {plan.Assets.Count} 个资产");
        var execution = await _github.CreateDraftReleaseAsync(
            repo, tag, title, notesFile, plan.Assets, _sanitizer,
            line => AppendLog($"[gh {(line.Stream == "err" ? "ERR" : "OUT")}] {line.Text}"));
        if (!execution.Started || execution.ExitCode != 0)
        {
            var reason = !execution.Started ? (execution.StartError ?? "gh 无法启动") : $"gh 退出码 {execution.ExitCode}";
            FinishStep(run, PublishStepKind.GitHubRelease, PublishStepStatus.Failed, "草稿上传失败：" + PathUtil.Shorten(reason, 110));
            AppendLog("草稿上传失败。远端可能残留部分草稿 Release；ReleaseDeck 不会自动删除或重传，也不会改动本地文件。");
            await TryLogRemoteStateAsync(repo, tag);
            await FinalizeRunAsync(run, RunOutcome.Failed, "草稿 Release 上传失败，未公开；远端可能残留草稿，请到 GitHub 人工核对。", reason, notify: true);
            return;
        }
        if (_stopRequested)
        {
            FinishStep(run, PublishStepKind.GitHubRelease, PublishStepStatus.Cancelled, "上传命令已自行退出；按请求停止，未核对/未公开");
            AppendLog("你已请求停止：上传命令已自行退出，ReleaseDeck 未核对草稿、未公开。远端可能已有草稿，请人工核对。");
            await FinalizeRunAsync(run, RunOutcome.Cancelled, "已请求停止：未公开 Release，远程可能残留草稿，请人工核对。", null, notify: false);
            return;
        }

        GitHubRelease? draft;
        try { draft = await _github.GetReleaseByTagAsync(repo, tag); }
        catch (Exception ex)
        {
            draft = null;
            AppendLog("上传后回读草稿失败：" + _sanitizer.Sanitize(ex.Message));
        }
        if (draft is null)
        {
            FinishStep(run, PublishStepKind.GitHubRelease, PublishStepStatus.Failed, "gh 返回成功，但回读不到草稿 Release");
            await FinalizeRunAsync(run, RunOutcome.Failed, "上传命令退出 0，但无法回读到草稿 Release；未公开。", "不存在可按 tag 查询的 Release。", notify: true);
            return;
        }
        if (!draft.Draft)
        {
            FinishStep(run, PublishStepKind.GitHubRelease, PublishStepStatus.Failed, "回读到的 Release 不是草稿，已停止");
            await FinalizeRunAsync(run, RunOutcome.Failed, "远端回读显示 Release 不是草稿（可能已由他人发布）；未继续。", "这不是由本次流程公开的 Release。", notify: true);
            return;
        }
        AppendLog($"草稿已创建：Release ID {draft.Id} · 回读 {draft.Assets.Count} 个远端资产");
        FinishStep(run, PublishStepKind.GitHubRelease, PublishStepStatus.Done, $"草稿已上传：{plan.Assets.Count} 个资产；等待回读核对");

        _pendingReleaseId = draft.Id;
        _pendingAssetPlan = plan.Assets.ToList();
        await VerifyAndConfirmPublishAsync(run, draft, repo, tag, title);
    }

    private async Task<string?> ValidateRemotePreconditionsAsync(RunRecord run, ProjectRecord fresh, ProjectPolicy policy, ReleaseVersion version)
    {
        if (fresh.GitDirty != false)
            return fresh.GitDirty == true
                ? $"Git 工作区有 {fresh.GitChangedCount} 项未提交改动；正式版必须干净。"
                : "无法确认 Git 工作区是否干净；正式版不能上传。";
        if (fresh.GitHubRepository is null || !GitHubSlug.IsValid(fresh.GitHubRepository))
            return "未识别到有效的 GitHub 仓库（owner/name）；请在发布设置中配置。";
        var repo = fresh.GitHubRepository;
        var tag = policy.TagTemplate.Replace("{version}", version.ToString(), StringComparison.OrdinalIgnoreCase);
        try
        {
            if (!await _github.TagExistsAsync(repo, tag))
                return $"远端 tag {tag} 不存在；ReleaseDeck 不自动创建或推送 tag。";
            var existing = await _github.GetReleaseByTagAsync(repo, tag);
            if (existing is not null)
                return existing.Draft
                    ? $"远端已存在草稿 Release（tag {tag}）；为避免覆盖，ReleaseDeck 不重传。请在 GitHub 处理后再试。"
                    : $"远端 tag {tag} 已有正式 Release；ReleaseDeck 不覆盖已发布版本。";
        }
        catch (Exception ex)
        {
            return "gh 远端检查失败：" + _sanitizer.Sanitize(ex.Message);
        }

        // Re-run the read-only gates immediately before any remote write.
        var report = await _preflightService.RunAsync(fresh, _config);
        _preflight = report;
        if (_selected?.Id == fresh.Id) RenderPreflight(report, fresh);
        AppendLog($"远端前再次预检：阻断 {report.ErrorCount} · 注意 {report.WarningCount}");
        if (report.ErrorCount > 0)
            return $"远端前预检存在 {report.ErrorCount} 个阻断项：" +
                   string.Join("；", report.Findings.Where(f => f.Severity == PreflightSeverity.Error).Take(3).Select(f => f.Title));
        return null;
    }

    private static string DescribeAssetPlanError(AssetPlan plan)
    {
        var parts = new List<string>();
        if (plan.MissingPatterns.Count > 0) parts.Add("未匹配到文件：" + string.Join("、", plan.MissingPatterns));
        if (plan.Collisions.Count > 0) parts.AddRange(plan.Collisions);
        if (plan.Errors.Count > 0) parts.AddRange(plan.Errors);
        return string.Join("；", parts);
    }

    private async Task VerifyAndConfirmPublishAsync(RunRecord run, GitHubRelease draft, string repo, string tag, string title)
    {
        var plan = _pendingAssetPlan;
        if (plan is null)
        {
            FinishStep(run, PublishStepKind.VerifyRemote, PublishStepStatus.Failed, "缺少本次上传的资产清单");
            await FinalizeRunAsync(run, RunOutcome.Failed, "内部错误：缺少资产清单，未公开。", "缺少本次上传的资产清单。", notify: true);
            return;
        }
        BeginStep(run, PublishStepKind.VerifyRemote, "回读草稿资产清单并比对…");
        var comparison = ReleaseAssetPlanner.Compare(plan, draft.Assets);
        if (!comparison.IsPerfect)
        {
            var detail = DescribeComparison(comparison);
            _pendingReleaseId = null;
            _pendingAssetPlan = null;
            FinishStep(run, PublishStepKind.VerifyRemote, PublishStepStatus.Failed, PathUtil.Shorten("草稿资产不符：" + detail, 120));
            AppendLog("草稿资产核对未通过：" + detail);
            await FinalizeRunAsync(run, RunOutcome.Failed, "草稿 Release 资产核对未通过，未公开。草稿仍保留在远端。", detail, notify: true);
            return;
        }
        AppendLog($"草稿核对通过：{plan.Count}/{plan.Count} 资产，无缺失、无多余、无大小不符。");
        FinishStep(run, PublishStepKind.VerifyRemote, PublishStepStatus.Running, "草稿资产核对通过，等待你确认正式发布");

        var decisionLines = new List<string>
        {
            "仓库：" + repo,
            "Tag：" + tag,
            "标题：" + title,
            "Release ID：" + draft.Id.ToString(CultureInfo.InvariantCulture),
            $"草稿资产：{plan.Count}/{plan.Count} 全部一致（无缺失、无多余、无大小不符）",
            "",
            "正式发布会把同一个草稿 Release 公开，随后 ReleaseDeck 会再次回读，确认 draft=false 且资产仍完全一致。",
            "此时不会重新上传，也不会改动或删除你的本地文件。",
        };
        if (!ConfirmDialog.Show(this, "确认正式发布这个 Release？",
                "草稿已经回读核对通过。你确认后才会公开，不会覆盖其他 Release。",
                "正式发布并再次核对", decisionLines, danger: false, width: 650))
        {
            FinishStep(run, PublishStepKind.VerifyRemote, PublishStepStatus.Blocked, "草稿已核对，等待正式发布确认");
            run.Summary = "草稿已上传并核对通过，等待你确认正式发布；可点“继续正式发布”。";
            SaveRun(run);
            AppendLog("已取消正式发布确认：Release 保持草稿；可稍后点“继续正式发布”。");
            CloseRunLog();
            SetRunBusy(false);
            RenderPublishView();
            return;
        }

        await PublishVerifiedDraftAsync(run, draft, repo, tag, plan);
    }

    private async Task PublishVerifiedDraftAsync(RunRecord run, GitHubRelease draft, string repo, string tag, List<PlannedAsset> plan)
    {
        BeginStep(run, PublishStepKind.VerifyRemote, "正在正式发布并回读核对…");
        AppendLog($"正式发布 Release ID {draft.Id}（{repo} · {tag}）");
        var execution = await _github.PublishDraftReleaseAsync(repo, draft.Id, _sanitizer,
            line => AppendLog($"[gh {(line.Stream == "err" ? "ERR" : "OUT")}] {line.Text}"));
        if (!execution.Started || execution.ExitCode != 0)
        {
            var reason = !execution.Started ? (execution.StartError ?? "gh 无法启动") : $"gh 退出码 {execution.ExitCode}";
            FinishStep(run, PublishStepKind.VerifyRemote, PublishStepStatus.Failed, "正式发布 API 失败；Release 仍是草稿");
            AppendLog("正式发布失败，草稿未被 ReleaseDeck 删除；可继续正式发布重试。");
            await FinalizeRunAsync(run, RunOutcome.Failed, "正式发布 API 失败，Release 仍是草稿；可继续正式发布重试。", reason, notify: true);
            return;
        }

        GitHubRelease? published;
        try { published = await _github.GetReleaseByTagAsync(repo, tag); }
        catch (Exception ex)
        {
            FinishStep(run, PublishStepKind.VerifyRemote, PublishStepStatus.Failed, "发布后回读失败");
            AppendLog("发布后回读失败：" + _sanitizer.Sanitize(ex.Message));
            await FinalizeRunAsync(run, RunOutcome.Failed, "正式发布 API 已返回成功，但发布后回读失败；无法确认远端状态；本地文件未改动。", _sanitizer.Sanitize(ex.Message), notify: true);
            return;
        }
        if (published is null || published.Draft)
        {
            FinishStep(run, PublishStepKind.VerifyRemote, PublishStepStatus.Failed, "回读仍为草稿或找不到 Release；未标记发布完成");
            AppendLog("发布后回读显示 Release 仍是草稿或不存在；请到 GitHub 人工核对。");
            await FinalizeRunAsync(run, RunOutcome.Failed, "发布后回读未确认 draft=false；本地文件未改动。", "Release 仍为草稿或回读不到。", notify: true);
            return;
        }
        var after = ReleaseAssetPlanner.Compare(plan, published.Assets);
        if (!after.IsPerfect)
        {
            var detail = DescribeComparison(after);
            FinishStep(run, PublishStepKind.VerifyRemote, PublishStepStatus.Failed, PathUtil.Shorten("发布后资产不一致：" + detail, 120));
            AppendLog("发布后资产核对失败：" + detail);
            _pendingReleaseId = null;
            _pendingAssetPlan = null;
            await FinalizeRunAsync(run, RunOutcome.Failed, "Release 已公开，但发布后回读资产不一致；请立即人工核对。本地文件未改动。", detail, notify: true);
            return;
        }

        _pendingReleaseId = null;
        _pendingAssetPlan = null;
        run.ReleaseUrl = published.HtmlUrl;
        run.Assets = plan.Select(a => new RunAssetRecord { AssetName = a.AssetName, LocalPath = a.LocalPath, Size = a.Size }).ToList();
        AppendLog($"正式发布并回读通过：{published.HtmlUrl ?? repo + " " + tag} · {plan.Count}/{plan.Count} 资产一致。");
        FinishStep(run, PublishStepKind.VerifyRemote, PublishStepStatus.Done,
            $"已发布并回读核对：{plan.Count}/{plan.Count} 资产，无缺失 / 多余 / 大小不符");
        await FinalizeRunAsync(run, RunOutcome.Succeeded,
            "正式版已发布并回读核对通过；本地产物未改动。", null, notify: true);
    }

    private async Task PublishPendingReleaseAsync()
    {
        if (_currentRun is null || _runProject is null || _runVersion is null || _runPolicy is null || _pendingReleaseId is not long releaseId)
        {
            _pendingReleaseId = null;
            RenderPublishView();
            return;
        }
        var run = _currentRun;
        var repo = run.Repo;
        var tag = run.Tag;
        if (repo is null || tag is null || _pendingAssetPlan is null)
        {
            _pendingReleaseId = null;
            RenderPublishView();
            return;
        }
        SetRunBusy(true);
        OpenRunLog(run);
        AppendLog("继续：正式发布已核对过的草稿 Release " + tag);
        RenderPublishView();
        GitHubRelease? draft;
        try { draft = await _github.GetReleaseByTagAsync(repo, tag); }
        catch (Exception ex)
        {
            await FinalizeRunAsync(run, RunOutcome.Failed, "继续发布时读取远端草稿失败，未改动远端。", _sanitizer.Sanitize(ex.Message), notify: true);
            return;
        }
        if (draft is null || draft.Id != releaseId || !draft.Draft)
        {
            FinishStep(run, PublishStepKind.VerifyRemote, PublishStepStatus.Failed, "远端草稿状态已变化，未继续发布");
            _pendingReleaseId = null;
            await FinalizeRunAsync(run, RunOutcome.Failed, "远端草稿已不存在、ID 改变或不再是草稿；请到 GitHub 人工核对。", "草稿状态与暂停时不一致。", notify: true);
            return;
        }
        var comparison = ReleaseAssetPlanner.Compare(_pendingAssetPlan, draft.Assets);
        if (!comparison.IsPerfect)
        {
            var detail = DescribeComparison(comparison);
            _pendingReleaseId = null;
            _pendingAssetPlan = null;
            FinishStep(run, PublishStepKind.VerifyRemote, PublishStepStatus.Failed, PathUtil.Shorten("草稿资产已变化：" + detail, 120));
            await FinalizeRunAsync(run, RunOutcome.Failed, "继续发布前发现草稿资产不再一致；未公开，本地文件未改动。", detail, notify: true);
            return;
        }
        var title = $"{_runProject.Name} {_runVersion}";
        var lines = new List<string>
        {
            "仓库：" + repo,
            "Tag：" + tag,
            "标题：" + title,
            $"草稿资产重新回读：{_pendingAssetPlan.Count}/{_pendingAssetPlan.Count} 一致",
            "",
            "确认后只会正式发布同一个草稿 Release；随后再次回读核对。不会重新上传，也不会改动本地文件。",
        };
        if (!ConfirmDialog.Show(this, "继续正式发布？", "草稿仍处于已核对状态。确认后公开，再回读资产。", "正式发布并再次核对", lines, width: 640))
        {
            AppendLog("仍未确认正式发布；Release 保持草稿。");
            CloseRunLog();
            SetRunBusy(false);
            RenderPublishView();
            return;
        }
        await PublishVerifiedDraftAsync(run, draft, repo, tag, _pendingAssetPlan);
    }

    private async Task TryLogRemoteStateAsync(string repo, string tag)
    {
        try
        {
            var release = await _github.GetReleaseByTagAsync(repo, tag);
            if (release is not null)
            {
                AppendLog($"远端当前状态：Release ID {release.Id} · draft={release.Draft} · 资产 {release.Assets.Count} 个。");
                foreach (var asset in release.Assets.Take(20))
                    AppendLog($"  · 远端已有 {asset.Name}（{FormatBytes(asset.Size)}）");
            }
            else
            {
                AppendLog("远端当前没有可按 tag 查询的 Release。");
            }
        }
        catch (Exception ex)
        {
            AppendLog("无法读取远端当前状态（不影响失败结论）：" + _sanitizer.Sanitize(ex.Message));
        }
    }

    private static string DescribeComparison(AssetComparison comparison)
    {
        var parts = new List<string>();
        if (comparison.Missing.Count > 0) parts.Add("缺失：" + string.Join("、", comparison.Missing));
        if (comparison.Extra.Count > 0) parts.Add("多余：" + string.Join("、", comparison.Extra));
        if (comparison.SizeMismatches.Count > 0) parts.Add("大小不符：" + string.Join("；", comparison.SizeMismatches));
        return parts.Count == 0 ? "无差异" : string.Join(" | ", parts);
    }

    // ---------------------------------------------------------------- finalise
    private async Task FinalizeRunAsync(RunRecord run, RunOutcome outcome, string summary, string? error, bool notify)
    {
        _awaitingCleanGitToPublish = false;
        run.Outcome = outcome;
        run.Summary = summary;
        run.Error = string.IsNullOrWhiteSpace(error) ? null : _sanitizer.Sanitize(error!);
        run.FinishedAtUtc = outcome is RunOutcome.InProgress or RunOutcome.CleanupPending ? null : DateTimeOffset.UtcNow;
        SaveRun(run);
        AppendLog("运行结束：" + summary + (run.Error is null ? "" : " · " + run.Error));
        CloseRunLog();
        SetRunBusy(false);
        RenderPublishView();
        UpdateRunsView();

        if (notify && outcome is RunOutcome.Succeeded or RunOutcome.Warning or RunOutcome.Failed)
        {
            var title = outcome switch
            {
                RunOutcome.Succeeded => "发布完成 · " + run.ProjectName + " " + run.Version,
                RunOutcome.Warning => "发布完成，有事项待处理 · " + run.ProjectName + " " + run.Version,
                _ => "发布失败 · " + run.ProjectName + " " + run.Version,
            };
            var body = _sanitizer.Sanitize(summary + (run.Error is null ? "" : " · " + run.Error));
            NotificationOutcome? result = null;
            try
            {
                result = await _notifications.NotifyAsync(_config, title, body, isError: outcome == RunOutcome.Failed,
                    id: "releasedeck-" + run.Id);
            }
            catch { }
            if (result is not null)
            {
                var hint = new List<string>();
                hint.Add(result.WindowsShown ? "Windows 通知已交给系统通知区" : "Windows 通知未发送");
                hint.Add(result.IslandAttempted ? result.IslandMessage : "WinIslands 未开启");
                PublishLogHint.Text = string.Join("  ·  ", hint);
            }
        }

        if (!run.IsPrerelease && run.Repo is not null && (outcome is RunOutcome.Succeeded or RunOutcome.Warning))
            await TryRefreshRemoteIndexAfterRunAsync(run);
    }

    private async Task TryRefreshRemoteIndexAfterRunAsync(RunRecord run)
    {
        if (run.Repo is null) return;
        try
        {
            var snapshot = await _github.FetchSnapshotAsync(run.Repo);
            _remoteCache.Repos[run.Repo] = snapshot;
            _remoteStore.Save(_remoteCache);
            ApplyRemoteCacheToCatalog();
            try { _catalogStore.Save(_catalog); } catch { }
            _allRows = _catalog.Projects.Select(p => new ProjectRowVm(p)).ToList();
            ApplyProjectFilter(_selected?.Id, autoSelect: false);
            UpdateSidebar();
        }
        catch (Exception ex)
        {
            PublishLogHint.Text = "远端索引刷新失败（不影响发布结论）：" + _sanitizer.Sanitize(ex.Message);
        }
    }

    private static string FormatBytes(long bytes)
    {
        if (bytes < 1024) return bytes + " B";
        if (bytes < 1024 * 1024) return (bytes / 1024d).ToString("0.#", CultureInfo.InvariantCulture) + " KB";
        if (bytes < 1024d * 1024 * 1024) return (bytes / 1024d / 1024d).ToString("0.##", CultureInfo.InvariantCulture) + " MB";
        return (bytes / 1024d / 1024d / 1024d).ToString("0.##", CultureInfo.InvariantCulture) + " GB";
    }
}
