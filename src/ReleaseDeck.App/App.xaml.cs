using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Threading;
using ReleaseDeck.Core;

namespace ReleaseDeck.App;

public partial class App : Application
{
    private StartupOptions? _options;
    private LogSanitizer _sanitizer = new();

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        _options = StartupOptions.Parse(e.Args);
        if (_options.SnapshotDirectory is not null)
            _options.GlassDisabled = true; // WPF bitmap rendering cannot see the captured desktop backdrop.
        if (_options.NotifyProbeResultPath is not null)
            _options.GlassDisabled = true; // Notification diagnostics should not appear as a glass window in logs/screenshots.
        if (_options.UiPipelineResultPath is not null)
        {
            UiAutomation.Enabled = true;
            UiAutomation.CleanupSelectAll = true;
            UiAutomation.CleanupTestPath = _options.UiCleanTestUntrackedPath;
            _options.GlassDisabled = true; // Keep the diagnostic run non-intrusive and screenshot-safe.
        }
        _sanitizer = new LogSanitizer();
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += (_, args) => WriteAppLog("未处理异常", args.ExceptionObject?.ToString() ?? "未知错误");

        try
        {
            var window = new MainWindow(_options);
            MainWindow = window;
            window.Show();
            if (_options.SnapshotDirectory is not null)
                _ = CaptureSnapshotsAsync(window, _options.SnapshotDirectory);
            else if (_options.NotifyProbeResultPath is not null)
                _ = NotifyProbeAsync(window, _options.NotifyProbeResultPath);
            else if (_options.UiPipelineResultPath is not null)
                _ = PipelineTestAsync(window, _options.UiPipelineResultPath!);
            else if (_options.AutoExitSeconds > 0)
                _ = AutoExitProbeAsync(window, _options.AutoExitSeconds);
        }
        catch (Exception ex)
        {
            WriteAppLog("启动失败", ex.ToString());
            MessageBox.Show("ReleaseDeck 启动失败：\n" + ex.Message + "\n\n详情已写入应用数据目录的 logs/app.log。",
                "ReleaseDeck 发布台", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    private async Task NotifyProbeAsync(MainWindow window, string resultPath)
    {
        try
        {
            await window.RunNotificationProbeAsync(resultPath);
        }
        catch (Exception ex)
        {
            WriteAppLog("通知探针失败", ex.ToString());
            try { File.WriteAllText(resultPath, "{\"crashed\":true,\"error\":" + System.Text.Json.JsonSerializer.Serialize(ex.Message) + "}"); } catch { }
        }
        finally
        {
            try { window.CloseForAutomation(); } catch { }
        }
    }

    private async Task PipelineTestAsync(MainWindow window, string resultPath)
    {
        try
        {
            await window.RunAutomatedPipelineAsync(resultPath);
        }
        catch (Exception ex)
        {
            WriteAppLog("界面流水线测试失败", ex.ToString());
            try { File.WriteAllText(resultPath, "{\"crashed\":true,\"error\":" + System.Text.Json.JsonSerializer.Serialize(ex.Message) + "}"); } catch { }
        }
        finally
        {
            try { window.CloseForAutomation(); } catch { }
        }
    }

    private async Task AutoExitProbeAsync(MainWindow window, int seconds)
    {
        try
        {
            await window.RunLiveProbeAsync(seconds);
        }
        catch (Exception ex)
        {
            WriteAppLog("实时探针失败", ex.ToString());
        }
        finally
        {
            try { window.Close(); } catch { }
        }
    }

    private async Task CaptureSnapshotsAsync(MainWindow window, string directory)
    {
        try
        {
            await window.RunAutomationSnapshotsAsync(directory);
        }
        catch (Exception ex)
        {
            WriteAppLog("界面快照失败", ex.ToString());
        }
        finally
        {
            try { window.Close(); } catch { }
        }
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        WriteAppLog("界面未处理异常", e.Exception.ToString());
        e.Handled = true;
        MessageBox.Show("ReleaseDeck 遇到未处理的界面错误：\n" + _sanitizer.Sanitize(e.Exception.Message) +
                        "\n\n已写入 logs/app.log；当前操作可能没有完成，请检查运行记录后再继续。",
            "ReleaseDeck 发布台", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    private void WriteAppLog(string title, string text)
    {
        try
        {
            var dir = Path.Combine(_options?.DataDirectory ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ReleaseDeck"), "logs");
            Directory.CreateDirectory(dir);
            var safe = _sanitizer.Sanitize(text);
            File.AppendAllText(Path.Combine(dir, "app.log"),
                $"[{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz}] {title}\n{safe}\n\n", new UTF8Encoding(false));
        }
        catch
        {
            // Error logging must never crash the application.
        }
    }
}
