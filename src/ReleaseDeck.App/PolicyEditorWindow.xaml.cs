using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using ReleaseDeck.Core;

namespace ReleaseDeck.App;

public partial class PolicyEditorWindow : Window
{
    private readonly ProjectRecord _project;
    private readonly List<(string RelativePath, CheckBox Box)> _uploadFiles = new();
    private readonly string? _releaseDirectory;

    public PolicyEditorWindow(ProjectRecord project, ProjectPolicy policy)
    {
        InitializeComponent();
        _project = project;
        var clone = JsonSerializer.Deserialize<ProjectPolicy>(JsonSerializer.Serialize(policy, JsonDefaults.Options), JsonDefaults.Options) ?? new ProjectPolicy();
        TitleText.Text = $"发布设置 · {project.Name}";
        SubtitleText.Text = "只保存在本机，不写入项目。ReleaseDeck 不运行构建命令，也不删除本地文件；只需确认：上传到哪里、上传哪些文件。";

        RepoBox.Text = !string.IsNullOrWhiteSpace(clone.Repository) ? clone.Repository : (project.GitHubRepository ?? "");
        RepoHintText.Text = string.IsNullOrWhiteSpace(project.DetectedGitHubRepository)
            ? "没有从 Git 自动识别到 GitHub。留空表示只做本地发布；要上传时填写 owner/name。"
            : $"已从 Git 自动识别：{project.DetectedGitHubRepository}，通常不用改。只有正式版会询问上传，复用本机 gh 登录。";

        DisplayNameBox.Text = clone.DisplayName ?? "";
        TagTemplateBox.Text = clone.TagTemplate;
        ReleaseFolderBox.Text = clone.ReleaseFolder;
        ChangelogPathBox.Text = clone.ChangelogPath ?? "";
        HeadingBox.Text = clone.ChangelogHeadingTemplate;
        WebsiteStatusBox.Text = clone.WebsiteStatus ?? "";
        StoreStatusBox.Text = clone.StoreStatus ?? "";
        AmoStatusBox.Text = clone.AmoStatus ?? "";
        AdvancedExpander.IsExpanded = false;

        _releaseDirectory = ResolveReleaseDirectory(project, clone.ReleaseFolder, project.Version.Adopted?.ToString());
        var remote = clone.RemoteAssets.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p.Trim()).ToList();
        var uploadAll = remote.Count == 0 || (remote.Count == 1 && remote[0] == "**");
        UploadAllRadio.IsChecked = uploadAll;
        UploadPartialRadio.IsChecked = !uploadAll;
        LoadUploadFileChoices(remote, uploadAll);
        UpdateUploadScopeUi();

        StatusText.Text = "不会在这里上传或改写项目；只保存设置。";
    }

    public ProjectPolicy? ResultPolicy { get; private set; }

    private void UploadScope_Click(object sender, RoutedEventArgs e)
    {
        if (IsInitialized) UpdateUploadScopeUi();
    }

    private void UpdateUploadScopeUi()
    {
        var pick = UploadPartialRadio.IsChecked == true;
        UploadPartialPanel.Visibility = pick ? Visibility.Visible : Visibility.Collapsed;
        UploadHelpText.Text = pick
            ? "只上传下面勾选的文件；之后新加入目录的文件不会自动包含。上传前仍会列出完整清单让你确认。"
            : "上传版本目录里的全部文件；之后新加入目录的产物也会一起上传。上传前仍会列出完整清单让你确认。";
    }

    private void LoadUploadFileChoices(List<string> remotePatterns, bool uploadAll)
    {
        _uploadFiles.Clear();
        UploadFileList.Children.Clear();
        UploadFileEmptyText.Visibility = Visibility.Collapsed;

        if (_releaseDirectory is null || !Directory.Exists(_releaseDirectory))
        {
            UploadFileHintText.Text = "";
            UploadFileEmptyText.Text = _releaseDirectory is null
                ? "当前版本尚未确定，无法列出要上传的文件。请先统一版本证据。"
                : $"还没有现成的版本目录：{_releaseDirectory}。请先把成品放进去，再重新打开发布设置选择文件；或者选择“全部产物（推荐）”。";
            UploadFileEmptyText.Visibility = Visibility.Visible;
            return;
        }

        List<string> files;
        try
        {
            files = SafeFileWalker.EnumerateFiles(_releaseDirectory, 64, new HashSet<string>(StringComparer.OrdinalIgnoreCase))
                .OrderBy(f => PathUtil.RelativePath(_releaseDirectory, f), StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        catch
        {
            UploadFileHintText.Text = "";
            UploadFileEmptyText.Text = "无法读取这个版本目录里的文件；请检查路径和访问权限。";
            UploadFileEmptyText.Visibility = Visibility.Visible;
            return;
        }

        if (files.Count == 0)
        {
            UploadFileHintText.Text = "";
            UploadFileEmptyText.Text = $"版本目录 {_releaseDirectory} 里还没有文件。请先把成品放进去。";
            UploadFileEmptyText.Visibility = Visibility.Visible;
            return;
        }

        var version = _project.Version.Adopted;
        var expanded = version is null ? new List<string>() : GlobSet.ExpandVersion(remotePatterns, version);
        var selected = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!uploadAll && expanded.Count > 0)
        {
            foreach (var file in files)
            {
                var relative = PathUtil.RelativePath(_releaseDirectory, file).Replace('\\', '/');
                if (GlobSet.IsMatch(expanded, relative)) selected.Add(relative);
            }
        }

        var shown = 0;
        foreach (var file in files.Take(300))
        {
            var relative = PathUtil.RelativePath(_releaseDirectory, file).Replace('\\', '/');
            long size = 0;
            try { size = new FileInfo(file).Length; } catch { }
            var text = new TextBlock
            {
                Text = relative + "   ·   " + FormatSize(size),
                FontSize = 12.5,
                TextWrapping = TextWrapping.Wrap,
                Foreground = (Brush)FindResource("Ink"),
            };
            var box = new CheckBox
            {
                Style = (Style)FindResource("CheckBoxList"),
                IsChecked = uploadAll || selected.Contains(relative),
                Content = text,
                Margin = new Thickness(0, 0, 0, 7),
                Tag = relative,
            };
            _uploadFiles.Add((relative, box));
            UploadFileList.Children.Add(box);
            shown++;
        }

        UploadFileHintText.Text = uploadAll
            ? "已全部勾选；取消勾选不想上传的文件即可。"
            : "只勾选想上传的文件；不想上传的取消勾选。";
        if (files.Count > shown)
            UploadFileHintText.Text += $" 文件较多，这里只列出前 {shown} 个；要全部上传请选择“全部产物（推荐）”。";
    }

    private static string FormatSize(long bytes)
    {
        if (bytes >= 1024L * 1024 * 1024) return $"{bytes / (1024.0 * 1024 * 1024):0.##} GB";
        if (bytes >= 1024L * 1024) return $"{bytes / (1024.0 * 1024):0.##} MB";
        if (bytes >= 1024) return $"{bytes / 1024.0:0.#} KB";
        return $"{bytes} B";
    }

    private static string? ResolveReleaseDirectory(ProjectRecord project, string? releaseFolder, string? version)
    {
        if (string.IsNullOrWhiteSpace(version)) return null;
        var folder = (string.IsNullOrWhiteSpace(releaseFolder) ? project.ReleaseFolder : releaseFolder).Replace('\\', '/').Trim('/');
        if (folder.Length == 0 || Path.IsPathRooted(folder) || folder.Contains(':') || folder.Split('/').Any(s => s == ".."))
            return null;
        try
        {
            var root = Path.GetFullPath(project.ProjectRoot);
            var directory = Path.GetFullPath(Path.Combine(root, folder, version));
            var prefix = root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            return directory.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ? directory : null;
        }
        catch
        {
            return null;
        }
    }

    private void SaveButton_Click(object sender, RoutedEventArgs e)
    {
        var repo = RepoBox.Text.Trim();
        if (repo.Length > 0 && !GitHubSlug.IsValid(repo))
        {
            ShowError("GitHub 仓库要写成 owner/name，例如 JudeKwong/ReleaseDeck。");
            return;
        }

        var pickFiles = UploadPartialRadio.IsChecked == true;
        var remoteAssets = pickFiles
            ? _uploadFiles.Where(entry => entry.Box.IsChecked == true).Select(entry => entry.RelativePath).ToList()
            : new List<string>();
        if (pickFiles && remoteAssets.Count == 0)
        {
            ShowError("已选择“自己选文件”，请至少勾选一个要上传的文件；或者切回“全部产物（推荐）”。");
            return;
        }
        if (remoteAssets.Any(path => Path.IsPathRooted(path) || path.StartsWith("/", StringComparison.Ordinal) || path.Split('/').Any(s => s == "..")))
        {
            ShowError("文件选择只能来自当前版本目录；请重新打开设置再选择。");
            return;
        }

        var tag = TagTemplateBox.Text.Trim();
        if (tag.Length == 0 || !tag.Contains("{version}", StringComparison.Ordinal))
        {
            ShowError("“版本标签格式”必须包含 {version}，例如 v{version}。一般不用修改。");
            return;
        }
        var releaseFolder = ReleaseFolderBox.Text.Trim().Replace('\\', '/');
        if (releaseFolder.Length == 0 || Path.IsPathRooted(releaseFolder) || releaseFolder.Split('/').Any(s => s == "..") || releaseFolder.Contains(':'))
        {
            ShowError("“发布文件夹”必须是项目根内的相对路径，不能包含 .. 或盘符。");
            return;
        }

        ResultPolicy = new ProjectPolicy
        {
            DisplayName = NullIfWhite(DisplayNameBox.Text),
            Repository = NullIfWhite(repo),
            TagTemplate = tag,
            ReleaseFolder = releaseFolder,
            ChangelogPath = NullIfWhite(ChangelogPathBox.Text),
            ChangelogHeadingTemplate = string.IsNullOrWhiteSpace(HeadingBox.Text) ? "## {version} · {date}" : HeadingBox.Text.Trim(),
            RemoteAssets = remoteAssets,
            WebsiteStatus = NullIfWhite(WebsiteStatusBox.Text),
            StoreStatus = NullIfWhite(StoreStatusBox.Text),
            AmoStatus = NullIfWhite(AmoStatusBox.Text),
        };
        DialogResult = true;
    }

    private void ShowError(string message)
    {
        StatusText.Text = message;
        StatusText.Foreground = (Brush)FindResource("Danger");
    }

    private static string? NullIfWhite(string text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    private void CancelButton_Click(object sender, RoutedEventArgs e) => DialogResult = false;

    private void HeaderDrag_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed) DragMove();
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            DialogResult = false;
            e.Handled = true;
        }
    }
}
