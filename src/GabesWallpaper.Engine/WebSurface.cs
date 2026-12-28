using System.Drawing;
using System.Globalization;
using GabesWallpaper.Core;
using Microsoft.Web.WebView2.Core;
using SkiaSharp;
using static GabesWallpaper.Engine.Native;

namespace GabesWallpaper.Engine;

internal sealed class WebSurface : Surface
{
    private const int MaxRestarts = 3;

    private PlayerMessage? _request;
    private WallpaperSettings _settings = new();
    private WebSandbox? _sandbox;
    private ScreenBitmap? _still;
    private MouseFeed? _mouse;
    private bool _paused;
    private bool _changingPause;
    private bool _shown;
    private bool _disposed;
    private int _restarts;

    public WebSurface(WallpaperWindow window) : base(window) => window.Resized += Fit;

    public override void Load(PlayerMessage request)
    {
        _request = request;
        _settings = request.Settings!;
        _paused = request.Paused;
        if (WebSandbox.RuntimeVersion() is null)
        {
            RaiseFailed("Web wallpapers need Microsoft's WebView2 Runtime, which isn't installed. Run the Gabe's Wallpaper installer again to add it.");
            return;
        }

        _ = StartAsync();
    }

    public override void Apply(WallpaperSettings settings)
    {
        var previous = _settings;
        _settings = settings;
        if (previous.AllowNetwork != settings.AllowNetwork)
        {
            // network access is fixed at browser start, so start another
            Restart();
            return;
        }

        if (_sandbox is { } sandbox)
        {
            sandbox.View.IsMuted = settings.Muted;
            _ = Quietly(sandbox.View.ExecuteScriptAsync(PageScripts.Apply(settings)));
            UpdateMouse();
        }
    }

    public override void SetPaused(bool paused)
    {
        _paused = paused;
        UpdateMouse();
        if (!_changingPause)
        {
            _ = ChangePauseAsync();
        }
    }

    public override string? Describe() => _sandbox is not { } sandbox ? null
        : $"suspended={sandbox.View.IsSuspended} visible={sandbox.Controller.IsVisible} muted={sandbox.View.IsMuted} "
            + $"scale={sandbox.Controller.RasterizationScale} bounds={sandbox.Controller.Bounds} browser={sandbox.View.BrowserProcessId}";

    public override void Dispose()
    {
        _disposed = true;
        _mouse?.Dispose();
        _sandbox?.Dispose();
        _still?.Dispose();
    }

    private async Task StartAsync()
    {
        try
        {
            var request = _request!;
            var profile = Path.Combine(AppPaths.Default.Cache, "Web", _settings.AllowNetwork ? "online" : "offline");
            var sandbox = await WebSandbox.CreateAsync(Window.Handle, profile, request.Id!, request.Content!, request.Entry!, _settings.AllowNetwork);
            if (_disposed)
            {
                sandbox.Dispose();
                return;
            }

            _sandbox = sandbox;
            sandbox.Controller.ShouldDetectMonitorScaleChanges = false;
            Fit();
            sandbox.View.IsMuted = _settings.Muted;
            await sandbox.View.AddScriptToExecuteOnDocumentCreatedAsync(PageScripts.Setup);
            sandbox.View.DOMContentLoaded += (_, _) => _ = Quietly(sandbox.View.ExecuteScriptAsync(PageScripts.Apply(_settings)));
            sandbox.View.ProcessFailed += OnProcessFailed;
            sandbox.PageLoaded += async e =>
            {
                if (_shown)
                {
                    return;
                }

                if (!e.IsSuccess)
                {
                    RaiseFailed($"This web page couldn't be opened ({e.WebErrorStatus}).");
                    return;
                }

                // let it draw something before fading in
                _shown = true;
                await Task.Delay(300);
                if (_disposed)
                {
                    return;
                }

                RaiseReady();
                UpdateMouse();
                if (_paused)
                {
                    await Task.Delay(700);
                    SetPaused(_paused);
                }
            };
            sandbox.Start();
        }
        catch (Exception e)
        {
            Log.Error("The web page couldn't start", e);
            RaiseFailed("This web page couldn't be opened.");
        }
    }

    private void Fit()
    {
        if (_sandbox is { } sandbox)
        {
            sandbox.Controller.RasterizationScale = Desktop.PrimaryScale();
            sandbox.Controller.Bounds = new Rectangle(0, 0, Window.Width, Window.Height);
        }
    }

    // Pause = show a snapshot, then suspend the browser. Looks the same, nothing runs.
    private async Task ChangePauseAsync()
    {
        _changingPause = true;
        try
        {
            while (_sandbox is { } sandbox && _shown && !_disposed && sandbox.Controller.IsVisible == _paused)
            {
                if (_paused)
                {
                    await TakeStillAsync(sandbox);
                    if (!_paused || _disposed)
                    {
                        continue;
                    }

                    sandbox.Controller.IsVisible = false;
                    sandbox.View.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Low;
                    if (!await sandbox.View.TrySuspendAsync())
                    {
                        Log.Info("WebView2 declined to suspend; it stays hidden, which also stops drawing.");
                    }
                }
                else
                {
                    if (sandbox.View.IsSuspended)
                    {
                        sandbox.View.Resume();
                    }

                    sandbox.View.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Normal;
                    sandbox.Controller.IsVisible = true;
                }
            }
        }
        catch (Exception e)
        {
            Log.Error("The web page couldn't change its paused state", e);
        }
        finally
        {
            _changingPause = false;
        }
    }

    private async Task TakeStillAsync(WebSandbox sandbox)
    {
        try
        {
            using var stream = new MemoryStream();
            await sandbox.View.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, stream);
            stream.Position = 0;
            using var image = SKImage.FromEncodedData(stream);
            if (image is null || _disposed)
            {
                return;
            }

            var still = new ScreenBitmap(Window.Width, Window.Height);
            still.Draw(canvas => canvas.DrawImage(image, new SKRect(0, 0, still.Width, still.Height), new SKSamplingOptions(SKFilterMode.Linear)));
            _still?.Dispose();
            _still = still;
            Window.Paint = still.CopyTo;
            InvalidateRect(Window.Handle, 0, false);
        }
        catch (Exception e)
        {
            Log.Error("The paused picture couldn't be taken", e);
        }
    }

    private void UpdateMouse()
    {
        var wanted = _settings.MouseInput && !_paused && _shown && !_disposed;
        if (wanted && _mouse is null)
        {
            _mouse = new MouseFeed(_sandbox!);
        }
        else if (!wanted)
        {
            _mouse?.Dispose();
            _mouse = null;
        }
    }

    private void OnProcessFailed(object? sender, CoreWebView2ProcessFailedEventArgs e)
    {
        Log.Error($"WebView2 process failed: {e.ProcessFailedKind} {e.Reason}");
        if (e.ProcessFailedKind is CoreWebView2ProcessFailedKind.BrowserProcessExited or CoreWebView2ProcessFailedKind.RenderProcessExited
            or CoreWebView2ProcessFailedKind.RenderProcessUnresponsive)
        {
            if (++_restarts > MaxRestarts)
            {
                RaiseFailed("This web page keeps crashing, so it was stopped.");
                return;
            }

            Restart();
        }
    }

    private void Restart()
    {
        _mouse?.Dispose();
        _mouse = null;
        _shown = false;
        try
        {
            _sandbox?.Dispose();
        }
        catch (Exception e)
        {
            Log.Error("The old web view couldn't close", e);
        }

        _sandbox = null;
        _ = StartAsync();
    }

    private static async Task Quietly(Task task)
    {
        try
        {
            await task;
        }
        catch (Exception e)
        {
            Log.Error("A page script couldn't run", e);
        }
    }

    // position only, never clicks or keys
    private sealed class MouseFeed : IDisposable
    {
        private readonly WebSandbox _sandbox;
        private readonly Timer _timer;
        private readonly SynchronizationContext _ui = SynchronizationContext.Current!;
        private POINT _last;
        private bool _busy;
        private volatile bool _disposed;

        public MouseFeed(WebSandbox sandbox)
        {
            _sandbox = sandbox;
            _timer = new Timer(_ => _ui.Post(_ => Send(), null), null, 0, 16);
        }

        public void Dispose()
        {
            _disposed = true;
            _timer.Dispose();
        }

        private async void Send()
        {
            if (_disposed || _busy || !GetCursorPos(out var point) || (point.X == _last.X && point.Y == _last.Y))
            {
                return;
            }

            var monitor = Desktop.PrimaryBounds().Monitor;
            if (point.X < monitor.Left || point.X >= monitor.Right || point.Y < monitor.Top || point.Y >= monitor.Bottom)
            {
                return;
            }

            _last = point;
            _busy = true;
            try
            {
                var scale = _sandbox.Controller.RasterizationScale;
                var parameters = string.Create(CultureInfo.InvariantCulture,
                    $$"""{"type":"mouseMoved","x":{{(point.X - monitor.Left) / scale:0.#}},"y":{{(point.Y - monitor.Top) / scale:0.#}}}""");
                await _sandbox.View.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent", parameters);
            }
            catch (Exception e)
            {
                if (!_disposed)
                {
                    Log.Error("The pointer position couldn't be sent", e);
                    Dispose();
                }
            }
            finally
            {
                _busy = false;
            }
        }
    }
}
