using System.Runtime.InteropServices;
using GabesWallpaper.Core;
using static GabesWallpaper.Engine.Native;

namespace GabesWallpaper.Engine;

internal static unsafe class Desktop
{
    private const uint SpawnWorker = 0x052C;

    // null while Explorer is down or still building the desktop
    public static DesktopLayout? Prepare()
    {
        var windows = new ExplorerWindows();
        if (windows.Progman == 0)
        {
            return null;
        }

        // undocumented but everyone uses it, newer builds want the 0xD/1 form
        const uint abortIfHung = 0x0002;
        SendMessageTimeout(windows.Progman, SpawnWorker, 0xD, 0x1, abortIfHung, 1000, out _);
        if (DesktopLayout.Detect(windows) is { } layout)
        {
            return layout;
        }

        SendMessageTimeout(windows.Progman, SpawnWorker, 0, 0, abortIfHung, 1000, out _);
        return DesktopLayout.Detect(windows);
    }

    public static void RestoreWallpaper()
    {
        var windows = new ExplorerWindows();
        var layout = DesktopLayout.Detect(windows);
        if (layout is { Kind: DesktopLayoutKind.Raised })
        {
            // DWM already shows the wallpaper window again, a repaint is enough
            RedrawWindow(layout.Parent, 0, 0, RDW_INVALIDATE | RDW_ERASE | RDW_ALLCHILDREN);
            return;
        }

        if (layout is not null)
        {
            RedrawWindow(layout.Parent, 0, 0, RDW_INVALIDATE | RDW_ERASE | RDW_ALLCHILDREN);
        }

        // older desktops can hang on to our last frame until the wallpaper is reloaded
        SystemParametersInfo(SPI_SETDESKWALLPAPER, 0, 0, 0);
    }

    public static nint PrimaryMonitor => MonitorFromPoint(default, MONITOR_DEFAULTTOPRIMARY);

    public static (RECT Monitor, RECT Work) PrimaryBounds()
    {
        var info = new MONITORINFO { Size = (uint)sizeof(MONITORINFO) };
        GetMonitorInfo(PrimaryMonitor, ref info);
        return (info.Monitor, info.Work);
    }

    public static double PrimaryScale()
    {
        return GetDpiForMonitor(PrimaryMonitor, 0, out var dpi, out _) == 0 && dpi > 0 ? dpi / 96.0 : 1.0;
    }

    private sealed class ExplorerWindows : IDesktopWindows
    {
        [ThreadStatic]
        private static List<nint>? _found;

        public nint Progman
        {
            get
            {
                // not FindWindow, that can return a look-alike
                var shell = GetShellWindow();
                return shell != 0 && ClassNameOf(shell) == "Progman" ? shell : FindWindowEx(0, 0, "Progman", null);
            }
        }

        public IReadOnlyList<nint> VisibleDesktopWindows
        {
            get
            {
                _found = [];
                EnumWindows(&Collect, 0);
                var result = _found;
                _found = null;
                return result;
            }
        }

        public nint FindChild(nint parent, string className) => FindWindowEx(parent, 0, className, null);

        public bool IsComposedDirectly(nint window) => ((uint)GetWindowLongPtr(window, GWL_EXSTYLE) & WS_EX_NOREDIRECTIONBITMAP) != 0;

        [UnmanagedCallersOnly]
        private static int Collect(nint hwnd, nint param)
        {
            if (IsWindowVisible(hwnd) && ClassNameOf(hwnd) is "WorkerW" or "Progman" && GetWindowRect(hwnd, out var rect) && rect.Width > 0)
            {
                _found?.Add(hwnd);
            }

            return 1;
        }
    }
}
