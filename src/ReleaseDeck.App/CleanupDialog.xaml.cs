using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using ReleaseDeck.Core;

namespace ReleaseDeck.App;

public partial class CleanupDialog : Window
{
    private readonly List<(CheckBox Box, CleanupCandidate Candidate)> _boxes = new();

    public CleanupDialog(CleanupPlan plan, bool remoteVerified)
    {
        InitializeComponent();
        WarningText.Text = remoteVerified
            ? "下列文件不在 LocalKeep 中，正式版的远端资产已核对通过。只有你勾选的项才会被移入回收站；默认全部不勾选。"
            : "Beta / RC 仅本地保存，没有远端副本。下列文件都是本次运行产生且不在 LocalKeep 中；清理后只能从回收站恢复。默认全部不勾选。";
        DirectoryText.Text = "版本目录  " + plan.ReleaseDirectory;
        var notes = new List<string>();
        if (!string.IsNullOrWhiteSpace(plan.Note)) notes.Add(plan.Note);
        notes.AddRange(plan.Warnings);
        notes.Add("保留规则 LocalKeep：" + string.Join("、", plan.KeepPatterns));
        NotesText.Text = string.Join("  ", notes);
        foreach (var candidate in plan.Candidates)
        {
            var check = new CheckBox { Style = (Style)FindResource("CheckBoxList"), Tag = candidate, Margin = new Thickness(0, 0, 0, 7) };
            var content = new StackPanel();
            var top = new Grid();
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            top.Children.Add(new TextBlock
            {
                Text = candidate.RelativePath,
                FontFamily = (FontFamily)FindResource("MonoFont"),
                FontSize = 12.2,
                Foreground = (Brush)FindResource("Ink"),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 12, 0),
            });
            var size = new TextBlock
            {
                Text = FormatSize(candidate.Size),
                FontSize = 11.5,
                Foreground = (Brush)FindResource("InkMuted"),
                VerticalAlignment = VerticalAlignment.Top,
            };
            Grid.SetColumn(size, 1);
            top.Children.Add(size);
            content.Children.Add(top);
            content.Children.Add(new TextBlock
            {
                Text = candidate.Reason,
                FontSize = 11,
                Foreground = (Brush)FindResource("InkFaint"),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 4, 0, 0),
            });
            check.Content = content;
            check.Checked += (_, _) => UpdateConfirmButton();
            check.Unchecked += (_, _) => UpdateConfirmButton();
            var wrapper = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(0x55, 0x0D, 0x10, 0x15)),
                BorderBrush = (Brush)FindResource("HairlineSoft"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(12, 10, 12, 10),
                Margin = new Thickness(0, 0, 0, 7),
                Child = check,
            };
            CandidatePanel.Children.Add(wrapper);
            _boxes.Add((check, candidate));
        }
        UpdateConfirmButton();
    }

    public List<CleanupCandidate> SelectedCandidates { get; private set; } = new();

    private void UpdateConfirmButton()
    {
        var count = _boxes.Count(pair => pair.Box.IsChecked == true);
        ConfirmButton.IsEnabled = count > 0;
        ConfirmButton.Content = $"移入回收站 ({count})";
    }

    private void ConfirmButton_Click(object sender, RoutedEventArgs e)
    {
        SelectedCandidates = _boxes.Where(pair => pair.Box.IsChecked == true).Select(pair => pair.Candidate).ToList();
        if (SelectedCandidates.Count == 0) return;
        DialogResult = true;
    }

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

    private static string FormatSize(long bytes)
    {
        if (bytes < 1024) return bytes + " B";
        if (bytes < 1024 * 1024) return (bytes / 1024d).ToString("0.#", CultureInfo.InvariantCulture) + " KB";
        if (bytes < 1024d * 1024 * 1024) return (bytes / 1024d / 1024d).ToString("0.##", CultureInfo.InvariantCulture) + " MB";
        return (bytes / 1024d / 1024d / 1024d).ToString("0.##", CultureInfo.InvariantCulture) + " GB";
    }
}
