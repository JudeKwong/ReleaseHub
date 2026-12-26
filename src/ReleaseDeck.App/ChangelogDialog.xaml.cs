using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using ReleaseDeck.Core;

namespace ReleaseDeck.App;

public partial class ChangelogDialog : Window
{
    private readonly ChangelogDraft _draft;
    private readonly ReleaseVersion _version;
    private readonly string _previewContent;

    public ChangelogDialog(ChangelogDraft draft, ReleaseVersion version, ProjectRecord project)
    {
        InitializeComponent();
        _draft = draft;
        _version = version;
        TargetText.Text = "目标文件  " + draft.TargetPath;
        InfoText.Text = draft.FileExists
            ? "将在文件顶部标题之后插入一个新版本段并保留全部历史；这不是全文件替换。保存前会再次确认文件在预览后没有被其他程序修改。"
            : "目标文件尚不存在；确认后才会新建它。";
        InfoText.Text += " ReleaseDeck 不会修改版本号，也不会自动提交。";
        SectionBox.Text = draft.NewSection;
        CommitsText.Text = draft.ReferenceCommits.Count == 0
            ? "没有可用的 Git 提交参考（项目无 Git 或无提交）。请直接填写变更。"
            : string.Join("\n", draft.ReferenceCommits.Select(c => "· " + c));
        if (draft.PreviousTag is not null)
            CommitsText.Text = $"范围（{draft.PreviousTag}..HEAD）：\n" + CommitsText.Text;
        _previewContent = draft.OriginalContent;
        UpdatePreview();
        Loaded += (_, _) => SectionBox.Focus();
    }

    public string EditedSection { get; private set; } = "";

    private void UpdatePreview()
    {
        try
        {
            var proposed = ChangelogService.ComposeProposed(_draft, SectionBox.Text, _version);
            var clipped = proposed.Length > 14000 ? proposed[..14000] + "\n…（预览只显示前 14000 字符；写入内容完整保留）" : proposed;
            PreviewBox.Text = clipped.Length == 0 ? "（空）" : clipped;
            ConfirmButton.IsEnabled = true;
            StatusText.Text = _draft.FileExists
                ? "确认后：仅向目标 CHANGELOG 插入上方内容（UTF-8；保留现有换行风格）。"
                : "确认后：新建目标 CHANGELOG 并写入上方内容（UTF-8）。";
            StatusText.Foreground = (System.Windows.Media.Brush)FindResource("InkMuted");
        }
        catch (Exception ex)
        {
            PreviewBox.Text = "预览不可用：" + ex.Message;
            ConfirmButton.IsEnabled = false;
            StatusText.Text = ex.Message;
            StatusText.Foreground = (System.Windows.Media.Brush)FindResource("Danger");
        }
    }

    private void SectionBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (IsInitialized) UpdatePreview();
    }

    private void ConfirmButton_Click(object sender, RoutedEventArgs e)
    {
        if (!ConfirmButton.IsEnabled) return;
        EditedSection = SectionBox.Text;
        DialogResult = true;
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
    }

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
