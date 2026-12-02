using System.Net;
using System.Runtime.InteropServices;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using UnityAssetExplorer.Core.Preview;

namespace UnityAssetExplorer.App.Ui;

/// <summary>
/// Native WebView2/Chromium video preview. The generated page only styles Chromium's own video
/// controls (full-window, no overflow menu, no download/PiP); the app adds no playback controls.
/// </summary>
internal sealed class VideoViewer : UserControl
{
    private const string VirtualHost = "uae.video";
    private const string ViewerFile = "preview.html";
    // Navigation is only a display handshake: the media file may be released once Chromium has
    // left the page. A browser that never reports completion must not hold content forever.
    private const int NavigationHandshakeTimeoutMs = 2000;
    private readonly WebView2 _web = new() { Dock = DockStyle.Fill, DefaultBackgroundColor = Color.Black };
    private readonly Label _message = new()
    {
        Dock = DockStyle.Fill,
        TextAlign = ContentAlignment.MiddleCenter,
        ForeColor = Color.White,
        BackColor = Color.Black,
        Visible = false,
    };
    private Task? _initialization;
    private TaskCompletionSource? _navigation;
    private int _generation;

    public VideoViewer()
    {
        BackColor = Color.Black;
        _web.CreationProperties = new CoreWebView2CreationProperties
        {
            UserDataFolder = Path.Combine(Path.GetTempPath(), "UnityAssetExplorer", "webview2"),
        };
        Controls.Add(_web);
        Controls.Add(_message);
    }

    /// <summary>
    /// Completes when the page has left its current media URL (or the handshake timed out), so the
    /// owner can dispose the media file without racing a live Chromium read.
    /// </summary>
    public Task WhenIdleAsync() => _navigation?.Task ?? Task.CompletedTask;

    public void Clear()
    {
        _generation++;
        _message.Visible = false;
        var completion = BeginNavigation();
        var web = _web.CoreWebView2;
        if (web is null)
        {
            completion.TrySetResult();
            return;
        }

        WatchNavigation(web, completion);
        try
        {
            web.Navigate("about:blank");
        }
        catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException or COMException)
        {
            completion.TrySetResult();
        }
    }

    public void SetVideo(VideoPreviewData data)
    {
        ArgumentNullException.ThrowIfNull(data);
        var generation = ++_generation;
        var completion = BeginNavigation();
        _ = NavigateWhenReadyAsync(generation, data.Path, completion);
    }

    private async Task NavigateWhenReadyAsync(int generation, string path, TaskCompletionSource completion)
    {
        try
        {
            _initialization ??= InitializeWebViewAsync();
            await _initialization.ConfigureAwait(true);
            if (IsDisposed || generation != _generation || _web.CoreWebView2 is null)
            {
                completion.TrySetResult();
                return;
            }

            var directory = Path.GetDirectoryName(path)
                ?? throw new InvalidDataException(AppI18n.T("app.video.noDirectory"));
            var viewer = Path.Combine(directory, ViewerFile);
            var page = BuildPage(Uri.EscapeDataString(Path.GetFileName(path)));
            // The viewer page is tiny; keep the file write off the UI thread anyway.
            await Task.Run(() => File.WriteAllText(viewer, page)).ConfigureAwait(true);
            if (IsDisposed || generation != _generation || _web.CoreWebView2 is null)
            {
                completion.TrySetResult();
                return;
            }

            var web = _web.CoreWebView2;
            WatchNavigation(web, completion);
            _message.Visible = false;
            web.SetVirtualHostNameToFolderMapping(VirtualHost, directory,
                CoreWebView2HostResourceAccessKind.Allow);
            web.Navigate($"https://{VirtualHost}/{ViewerFile}");
        }
        catch (Exception ex)
        {
            completion.TrySetResult();
            if (!IsDisposed && generation == _generation) ShowError(AppI18n.T("app.video.failed", ex.Message));
        }
    }

    private async Task InitializeWebViewAsync()
    {
        var environment = await CoreWebView2Environment.CreateAsync(null,
            Path.Combine(Path.GetTempPath(), "UnityAssetExplorer", "webview2"),
            new CoreWebView2EnvironmentOptions("--autoplay-policy=no-user-gesture-required"));
        await _web.EnsureCoreWebView2Async(environment);
        _web.CoreWebView2.Settings.AreDevToolsEnabled = false;
        _web.CoreWebView2.Settings.AreDefaultContextMenusEnabled = false;
        _web.CoreWebView2.Settings.IsStatusBarEnabled = false;
        _web.CoreWebView2.Settings.IsZoomControlEnabled = false;
        _web.CoreWebView2.Settings.AreBrowserAcceleratorKeysEnabled = false;
    }

    /// <summary>Starts a new navigation observation and releases the previous one.</summary>
    private TaskCompletionSource BeginNavigation()
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var previous = _navigation;
        _navigation = completion;
        previous?.TrySetResult();
        _ = CompleteAfterTimeoutAsync(completion);
        return completion;
    }

    private static void WatchNavigation(CoreWebView2 web, TaskCompletionSource completion)
    {
        void Handler(object? sender, CoreWebView2NavigationCompletedEventArgs args)
        {
            web.NavigationCompleted -= Handler;
            completion.TrySetResult();
        }

        web.NavigationCompleted += Handler;
    }

    private static async Task CompleteAfterTimeoutAsync(TaskCompletionSource completion)
    {
        await Task.Delay(NavigationHandshakeTimeoutMs).ConfigureAwait(false);
        completion.TrySetResult();
    }

    private void CompleteNavigation()
    {
        var pending = _navigation;
        _navigation = null;
        pending?.TrySetResult();
    }

    private void ShowError(string message)
    {
        _message.Text = message;
        _message.Visible = true;
        _message.BringToFront();
    }

    private static string BuildPage(string encodedFile) =>
        "<!doctype html><html><head><meta charset=\"utf-8\"><style>" +
        "html,body{margin:0;padding:0;width:100%;height:100%;background:#000;overflow:hidden}" +
        "video{width:100vw;height:100vh;object-fit:contain;background:#000;outline:none}" +
        "video::-webkit-media-controls-overflow-button{display:none!important}" +
        "video::-internal-media-controls-overflow-button{display:none!important}" +
        "</style></head><body><video src=\"" + WebUtility.HtmlEncode(encodedFile) +
        "\" controls autoplay playsinline disablepictureinpicture " +
        "controlslist=\"nodownload noplaybackrate noremoteplayback\"></video></body></html>";

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _generation++;
            CompleteNavigation();
            _web.Dispose();
            _message.Dispose();
        }
        base.Dispose(disposing);
    }
}
