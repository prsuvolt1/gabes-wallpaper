using System.Runtime.InteropServices;
using GabesWallpaper.Core;
using static GabesWallpaper.Engine.Native;

namespace GabesWallpaper.Engine;

// hidden window that hears about anything that should pause or move the wallpaper
internal sealed unsafe class SystemMonitor : NativeWindow
{
    private const nuint PollTimer = 1;
    private const nuint SettleTimer = 2;
    private const uint PollInterval = 1000;
    private const uint SettleDelay = 150;

    private static readonly Guid ConsoleDisplayState = new("6fe69556-704a-47a0-8f24-c28d936fda47");
    private static SystemMonitor? _current;

    private readonly uint _taskbarCreated = RegisterWindowMessage("TaskbarCreated");
    private readonly List<nint> _hooks = [];
    private bool _fullscreen;
    private bool _maximized;
    private bool _locked;
    private bool _displayOff;
    private bool _onBattery;

    public SystemMonitor()
    {
        _current = this;

        // has to be a real top-level window, message-only ones don't get broadcasts
        Create("Gabe's Wallpaper monitor", WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE, WS_POPUP, 0, 0, 0, 0, 0);
        WTSRegisterSessionNotification(Handle, 0);
        RegisterPowerSettingNotification(Handle, ConsoleDisplayState, 0);

        Hook(EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND);
        Hook(EVENT_SYSTEM_MOVESIZEEND, EVENT_SYSTEM_MOVESIZEEND);
        Hook(EVENT_SYSTEM_MINIMIZESTART, EVENT_SYSTEM_MINIMIZEEND);

        ReadPower();
        ReadCover();
        SetTimer(Handle, PollTimer, PollInterval, 0);
    }

    public event Action? Changed;

    // about once a second while the screen is on and unlocked
    public event Action? Tick;

    public event Action? DisplayChanged;
    public event Action? ExplorerStarted;
    public event Action? SessionEnding;

    public Func<uint, nuint, nint, bool>? TrayHandler { get; set; }

    public SystemState State(bool pausedByUser) => new(pausedByUser, _fullscreen, _maximized, _locked, _displayOff, _onBattery);

    public override void Dispose()
    {
        foreach (var hook in _hooks)
        {
            UnhookWinEvent(hook);
        }

        _current = null;
        base.Dispose();
    }

    protected override nint? OnMessage(uint message, nuint wParam, nint lParam)
    {
        if (message == _taskbarCreated)
        {
            ExplorerStarted?.Invoke();
            return 0;
        }

        switch (message)
        {
            case WM_TIMER when wParam == PollTimer:
                ReadCover();
                Tick?.Invoke();
                return 0;

            case WM_TIMER when wParam == SettleTimer:
                KillTimer(Handle, SettleTimer);
                ReadCover();
                return 0;

            case WM_DISPLAYCHANGE:
                DisplayChanged?.Invoke();
                Settle();
                return null;

            case WM_WTSSESSION_CHANGE:
                const int consoleDisconnect = 2, remoteDisconnect = 4, consoleConnect = 1, remoteConnect = 3, lockSession = 7, unlockSession = 8;
                switch ((int)wParam)
                {
                    case lockSession or consoleDisconnect or remoteDisconnect:
                        SetAwake(locked: true, _displayOff);
                        break;
                    case unlockSession or consoleConnect or remoteConnect:
                        SetAwake(locked: false, _displayOff);
                        break;
                }

                return 0;

            case WM_POWERBROADCAST:
                const uint statusChange = 0x000A, resumed = 0x0012, settingChange = 0x8013;
                if (wParam == settingChange && lParam != 0)
                {
                    var setting = (POWERBROADCAST_SETTING*)lParam;
                    if (setting->Setting == ConsoleDisplayState)
                    {
                        SetAwake(_locked, displayOff: setting->Data == 0);
                    }
                }
                else if (wParam is statusChange or resumed)
                {
                    ReadPower();
                }

                return 1;

            case WM_ENDSESSION when wParam != 0:
                SessionEnding?.Invoke();
                return 0;
        }

        return TrayHandler?.Invoke(message, wParam, lParam) == true ? 0 : null;
    }

    private void SetAwake(bool locked, bool displayOff)
    {
        if (locked == _locked && displayOff == _displayOff)
        {
            return;
        }

        _locked = locked;
        _displayOff = displayOff;
        if (locked || displayOff)
        {
            // nobody's looking
            KillTimer(Handle, PollTimer);
        }
        else
        {
            SetTimer(Handle, PollTimer, PollInterval, 0);
            Settle();
        }

        Changed?.Invoke();
    }

    private void ReadPower()
    {
        var onBattery = GetSystemPowerStatus(out var status) && status.ACLineStatus == 0;
        if (onBattery != _onBattery)
        {
            _onBattery = onBattery;
            Changed?.Invoke();
        }
    }

    private void Settle() => SetTimer(Handle, SettleTimer, SettleDelay, 0);

    private void ReadCover()
    {
        var (monitor, work) = Desktop.PrimaryBounds();
        var (fullscreen, maximized) = PauseRules.FindCover(VisibleWindows(), Convert(monitor), Convert(work));

        const int runningFullscreenGame = 3;
        fullscreen |= SHQueryUserNotificationState(out var state) == 0 && state == runningFullscreenGame;
        if (fullscreen != _fullscreen || maximized != _maximized)
        {
            _fullscreen = fullscreen;
            _maximized = maximized;
            Changed?.Invoke();
        }
    }

    private static PixelRect Convert(RECT rect) => new(rect.Left, rect.Top, rect.Right, rect.Bottom);

    [ThreadStatic]
    private static List<WindowInfo>? _windows;

    private static List<WindowInfo> VisibleWindows()
    {
        _windows ??= new List<WindowInfo>(64);
        _windows.Clear();
        EnumWindows(&Collect, 0);
        return _windows;
    }

    [UnmanagedCallersOnly]
    private static int Collect(nint hwnd, nint param)
    {
        if (!IsWindowVisible(hwnd) || IsIconic(hwnd))
        {
            return 1;
        }

        // cloaked = another virtual desktop or a suspended app
        int cloaked;
        if (DwmGetWindowAttribute(hwnd, DWMWA_CLOAKED, &cloaked, sizeof(int)) == 0 && cloaked != 0)
        {
            return 1;
        }

        RECT bounds;
        if (DwmGetWindowAttribute(hwnd, DWMWA_EXTENDED_FRAME_BOUNDS, &bounds, sizeof(RECT)) != 0 && !GetWindowRect(hwnd, out bounds))
        {
            return 1;
        }

        // size check first, keeps the poll cheap
        if (bounds.Width < 600 || bounds.Height < 400)
        {
            return 1;
        }

        if (ClassNameOf(hwnd) is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd" or "XamlExplorerHostIslandWindow"
            or "Windows.UI.Core.CoreWindow" or "ForegroundStaging" or "MultitaskingViewFrame")
        {
            return 1;
        }

        var style = (uint)GetWindowLongPtr(hwnd, GWL_EXSTYLE);
        var overlay = (style & (WS_EX_TRANSPARENT | WS_EX_NOACTIVATE)) != 0
            || (style & (WS_EX_LAYERED | WS_EX_TOOLWINDOW)) == (WS_EX_LAYERED | WS_EX_TOOLWINDOW)
            || ((style & WS_EX_LAYERED) != 0 && GetLayeredWindowAttributes(hwnd, out _, out var alpha, out var flags)
                && (flags & LWA_ALPHA) != 0 && alpha < 250);
        _windows!.Add(new WindowInfo(Convert(bounds), IsZoomed(hwnd), overlay));
        return 1;
    }

    private void Hook(uint min, uint max)
    {
        const uint outOfContext = 0, skipOwnProcess = 2;
        var hook = SetWinEventHook(min, max, 0, &OnWinEvent, 0, 0, outOfContext | skipOwnProcess);
        if (hook != 0)
        {
            _hooks.Add(hook);
        }
    }

    [UnmanagedCallersOnly]
    private static void OnWinEvent(nint hook, uint e, nint hwnd, int objectId, int childId, uint thread, uint time) => _current?.Settle();
}
