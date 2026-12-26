using System.Drawing;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Windows;
using ReleaseDeck.Core;

namespace ReleaseDeck.App;

/// <summary>
/// Uses the Windows notification-area balloon API. Windows 10/11 surface these through the
/// system notification UI; no installer, shortcut or extra global dependency is required.
/// </summary>
public sealed class DesktopNotificationService : IDisposable
{
    private readonly System.Windows.Forms.NotifyIcon _notifyIcon;
    private readonly Icon _icon;
    private bool _disposed;

    public DesktopNotificationService()
    {
        Icon? extracted = null;
        try
        {
            var exe = Environment.ProcessPath;
            if (!string.IsNullOrWhiteSpace(exe))
                extracted = Icon.ExtractAssociatedIcon(exe);
        }
        catch { }
        _icon = extracted ?? SystemIcons.Application;
        _notifyIcon = new System.Windows.Forms.NotifyIcon
        {
            Icon = _icon,
            Text = "ReleaseDeck 发布台",
            Visible = false,
        };
        _notifyIcon.BalloonTipClosed += (_, _) => { if (!_disposed) _notifyIcon.Visible = false; };
        _notifyIcon.BalloonTipClicked += (_, _) => { if (!_disposed) _notifyIcon.Visible = false; };
    }

    public void Show(string title, string body, bool isError)
    {
        if (_disposed) return;
        void ShowOnUi()
        {
            if (_disposed) return;
            _notifyIcon.BalloonTipTitle = PathUtil.Shorten(title, 63);
            _notifyIcon.BalloonTipText = PathUtil.Shorten(body, 250);
            _notifyIcon.BalloonTipIcon = isError
                ? System.Windows.Forms.ToolTipIcon.Error
                : System.Windows.Forms.ToolTipIcon.Info;
            _notifyIcon.Visible = true;
            _notifyIcon.ShowBalloonTip(9000);
        }
        var app = Application.Current;
        if (app?.Dispatcher is not null && !app.Dispatcher.CheckAccess())
            app.Dispatcher.BeginInvoke(ShowOnUi);
        else
            ShowOnUi();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
        if (!ReferenceEquals(_icon, SystemIcons.Application)) _icon.Dispose();
    }
}

public sealed class WinIslandClient : IDisposable
{
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(2.5) };

    public async Task<(bool Ok, string Message)> PushAsync(
        NotificationConfig config,
        string title,
        string body,
        bool isError,
        string id,
        CancellationToken cancellationToken = default)
    {
        if (!config.WinIslandEnabled)
            return (false, "WinIslands 推送未开启");
        if (config.WinIslandPort is < 1 or > 65535)
            return (false, "WinIslands 端口无效");
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, $"http://127.0.0.1:{config.WinIslandPort}/v1/island/push");
            var payload = new
            {
                id,
                title = PathUtil.Shorten(title, 80),
                body = PathUtil.Shorten(body, 260),
                type = isError ? "error" : "success",
                duration_seconds = 20,
                priority = isError ? "high" : "normal",
                theme = "dark",
            };
            request.Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");
            var envName = string.IsNullOrWhiteSpace(config.WinIslandTokenEnvironmentVariable)
                ? "RELEASEDECK_WINISLANDS_TOKEN"
                : config.WinIslandTokenEnvironmentVariable;
            var token = Environment.GetEnvironmentVariable(envName);
            if (!string.IsNullOrWhiteSpace(token))
                request.Headers.TryAddWithoutValidation("X-WinIslands-Token", token.Trim());

            using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (response.IsSuccessStatusCode)
                return (true, "已推送到 WinIslands");
            return (false, $"WinIslands 返回 HTTP {(int)response.StatusCode}；不影响发布结果");
        }
        catch (OperationCanceledException)
        {
            return (false, "WinIslands 推送超时；不影响发布结果");
        }
        catch (Exception)
        {
            return (false, "WinIslands 未响应（可能未运行或端口不同）；不影响发布结果");
        }
    }

    public async Task<(bool Ok, string Message)> CheckHealthAsync(NotificationConfig config, CancellationToken cancellationToken = default)
    {
        if (config.WinIslandPort is < 1 or > 65535)
            return (false, "端口无效");
        try
        {
            using var response = await _http.GetAsync($"http://127.0.0.1:{config.WinIslandPort}/v1/health", cancellationToken).ConfigureAwait(false);
            return response.IsSuccessStatusCode
                ? (true, "WinIslands 本机接口可用")
                : (false, $"WinIslands 返回 HTTP {(int)response.StatusCode}");
        }
        catch
        {
            return (false, "WinIslands 未响应（端口可能不同或未运行）");
        }
    }

    public void Dispose() => _http.Dispose();
}

public sealed record NotificationOutcome(bool WindowsShown, bool IslandAttempted, bool IslandOk, string IslandMessage);

public sealed class NotificationCoordinator : IDisposable
{
    private readonly DesktopNotificationService _windows = new();
    private readonly WinIslandClient _island = new();

    public async Task<NotificationOutcome> NotifyAsync(AppConfig config, string title, string body, bool isError, string id, CancellationToken cancellationToken = default)
    {
        var windows = false;
        if (config.Notifications.WindowsToastEnabled)
        {
            try
            {
                _windows.Show(title, body, isError);
                windows = true;
            }
            catch { windows = false; }
        }
        if (!config.Notifications.WinIslandEnabled)
            return new NotificationOutcome(windows, false, false, "WinIslands 推送未开启");

        // Do not block a release pipeline on an optional notification; use a short, local timeout.
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromMilliseconds(2800));
            var result = await _island.PushAsync(config.Notifications, title, body, isError, id, timeout.Token).ConfigureAwait(false);
            return new NotificationOutcome(windows, true, result.Ok, result.Message);
        }
        catch { }
        return new NotificationOutcome(windows, true, false, "WinIslands 推送未完成；不影响发布结果");
    }

    public async Task<(bool Ok, string Message)> CheckIslandAsync(NotificationConfig config, CancellationToken cancellationToken = default)
        => await _island.CheckHealthAsync(config, cancellationToken).ConfigureAwait(false);

    public void Dispose()
    {
        _windows.Dispose();
        _island.Dispose();
    }
}
