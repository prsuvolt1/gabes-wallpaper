using GabesWallpaper.Core;
using static GabesWallpaper.Engine.Native;

namespace GabesWallpaper.Engine;

// Sits behind the icons on the primary monitor. Starts invisible, fades in once there's a picture.
internal sealed class WallpaperWindow : NativeWindow
{
    private const nuint FadeTimer = 1;
    private const nuint WatchTimer = 2;
    private const int FadeSteps = 14;
    private const uint WatchInterval = 2000;

    private readonly DesktopLayout _layout;
    private int _fadeStep;
    private bool _closing;

    public WallpaperWindow(DesktopLayout layout)
    {
        _layout = layout;
        var bounds = BoundsInParent();

        // layered for the fade, and the new desktop composes its layers that way
        Create(
            "Gabe's Wallpaper",
            WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW | WS_EX_TRANSPARENT | WS_EX_LAYERED,
            WS_CHILD | WS_CLIPCHILDREN | WS_CLIPSIBLINGS,
            bounds.Left, bounds.Top, bounds.Width, bounds.Height, layout.Parent);
        SetLayeredWindowAttributes(Handle, 0, 0, LWA_ALPHA);
        Place();
        SetTimer(Handle, WatchTimer, WatchInterval, 0);
    }

    public int Width { get; private set; }
    public int Height { get; private set; }

    public Action<nint, RECT>? Paint { get; set; }

    public event Action? Resized;
    public event Action? FadedIn;

    // Explorer took the desktop down with us in it
    public event Action? HostLost;

    public void FadeIn()
    {
        _fadeStep = 0;
        SetTimer(Handle, FadeTimer, 16, 0);
    }

    public void Place()
    {
        if (Handle == 0)
        {
            return;
        }

        var bounds = BoundsInParent();
        SetWindowPos(Handle, _layout.PlaceBelow, bounds.Left, bounds.Top, bounds.Width, bounds.Height,
            SWP_NOACTIVATE | SWP_NOOWNERZORDER | SWP_SHOWWINDOW);

        if (Width != bounds.Width || Height != bounds.Height)
        {
            Width = bounds.Width;
            Height = bounds.Height;
            Resized?.Invoke();
        }
    }

    public void Close()
    {
        _closing = true;
        Dispose();
    }

    protected override nint? OnMessage(uint message, nuint wParam, nint lParam)
    {
        switch (message)
        {
            case WM_NCHITTEST:
                return HTTRANSPARENT;

            case WM_MOUSEACTIVATE:
                return MA_NOACTIVATE;

            case WM_ERASEBKGND:
                return 1;

            case WM_PAINT:
                var hdc = BeginPaint(Handle, out var paint);
                GetClientRect(Handle, out var client);
                if (Paint is { } draw)
                {
                    draw(hdc, client);
                }
                else
                {
                    FillRect(hdc, client, GetStockObject(4 /* BLACK_BRUSH */));
                }

                EndPaint(Handle, paint);
                return 0;

            case WM_TIMER when wParam == FadeTimer:
                _fadeStep++;
                var progress = Math.Min(1.0, _fadeStep / (double)FadeSteps);
                SetLayeredWindowAttributes(Handle, 0, (byte)Math.Round(255 * (1 - Math.Pow(1 - progress, 2))), LWA_ALPHA);
                if (progress >= 1)
                {
                    KillTimer(Handle, FadeTimer);
                    FadedIn?.Invoke();
                }

                return 0;

            case WM_TIMER when wParam == WatchTimer:
                Watch();
                return 0;

            case WM_DESTROY when !_closing:
                Log.Info("The desktop window was destroyed.");
                HostLost?.Invoke();
                return null;
        }

        return null;
    }

    // Explorer shuffles its layers without telling anyone, so check now and then
    private void Watch()
    {
        if (!IsWindow(_layout.IconView) || GetAncestor(Handle, 1 /* GA_PARENT */) != _layout.Parent)
        {
            Log.Info("The desktop layout changed.");
            _closing = true;
            HostLost?.Invoke();
            return;
        }

        var bounds = BoundsInParent();
        GetWindowRect(Handle, out var current);
        MapWindowPoints(0, _layout.Parent, ref current, 2);
        var moved = current.Left != bounds.Left || current.Top != bounds.Top || current.Width != bounds.Width || current.Height != bounds.Height;
        if (moved || !IsInOrder())
        {
            Place();
        }
    }

    private bool IsInOrder()
    {
        // Wallpaper Engine or a second player mid-switch can share the layer. Only care that nothing of
        // Explorer's is between us and the icons.
        if (_layout.PlaceBelow == 0)
        {
            return true;
        }

        for (var above = GetWindow(Handle, GW_HWNDPREV); above != 0; above = GetWindow(above, GW_HWNDPREV))
        {
            if (above == _layout.PlaceBelow)
            {
                return true;
            }

            if (ClassNameOf(above) == DesktopLayout.WorkerClass)
            {
                return false;
            }
        }

        return false;
    }

    private RECT BoundsInParent()
    {
        var bounds = Desktop.PrimaryBounds().Monitor;
        MapWindowPoints(0, _layout.Parent, ref bounds, 2);
        return bounds;
    }
}
