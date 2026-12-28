using static GabesWallpaper.Engine.Native;

namespace GabesWallpaper.Engine;

internal enum TrayCommand { None, Open, Pause, Mute, Next, Quit }

internal readonly record struct TrayState(string Tooltip, bool HasWallpaper, bool PausedByUser, bool CanMute, bool Muted, bool CanGoNext);

internal sealed unsafe class TrayIcon : IDisposable
{
    private const uint Callback = WM_APP + 10;
    private const uint AddIcon = 0, ModifyIcon = 1, DeleteIcon = 2, SetVersion = 4;
    private const uint HasMessage = 1, HasIcon = 2, HasTip = 4, HasInfo = 16, ShowTip = 128;

    private readonly SystemMonitor _owner;
    private readonly Action<TrayCommand> _onCommand;
    private nint _icon;
    private TrayState _state = new("Gabe's Wallpaper", false, false, false, false, false);

    public TrayIcon(SystemMonitor owner, Action<TrayCommand> onCommand)
    {
        _owner = owner;
        _onCommand = onCommand;
        owner.TrayHandler = OnMessage;

        // dark menus, undocumented so it may not be there
        try
        {
            _ = SetPreferredAppMode(1);
        }
        catch (EntryPointNotFoundException)
        {
        }

        Add();
    }

    // needed again after Explorer restarts
    public void Add()
    {
        LoadIcon();
        var data = Describe();
        Shell_NotifyIcon(AddIcon, data);
        data.Version = 4;
        Shell_NotifyIcon(SetVersion, data);
    }

    public void Update(TrayState state)
    {
        if (state != _state)
        {
            _state = state;
            Shell_NotifyIcon(ModifyIcon, Describe());
        }
    }

    public void Notify(string title, string text)
    {
        var data = Describe();
        data.Flags |= HasInfo;
        Copy(title, data.InfoTitle, 64);
        Copy(text, data.Info, 256);
        data.InfoFlags = 0x10 /* no sound */;
        Shell_NotifyIcon(ModifyIcon, data);
    }

    public void Dispose()
    {
        Shell_NotifyIcon(DeleteIcon, Describe());
        _owner.TrayHandler = null;
    }

    private void LoadIcon()
    {
        const int smallIconWidth = 49, applicationIcon = 32512;
        const uint isIcon = 1, shared = 0x8000;
        var dpi = (uint)Math.Round(Desktop.PrimaryScale() * 96);
        var size = GetSystemMetricsForDpi(smallIconWidth, dpi);
        _icon = LoadImage(GetModuleHandle(0), applicationIcon, isIcon, size, size, 0);
        if (_icon == 0)
        {
            _icon = LoadImage(0, applicationIcon, isIcon, 0, 0, shared | 0x40);
        }
    }

    private NOTIFYICONDATAW Describe()
    {
        var data = new NOTIFYICONDATAW
        {
            Size = (uint)sizeof(NOTIFYICONDATAW),
            Hwnd = _owner.Handle,
            Id = 1,
            Flags = HasMessage | HasIcon | HasTip | ShowTip,
            CallbackMessage = Callback,
            Icon = _icon,
        };
        Copy(_state.Tooltip, data.Tip, 128);
        return data;
    }

    private static void Copy(string text, char* target, int capacity)
    {
        var length = Math.Min(text.Length, capacity - 1);
        text.AsSpan(0, length).CopyTo(new Span<char>(target, capacity));
        target[length] = '\0';
    }

    private bool OnMessage(uint message, nuint wParam, nint lParam)
    {
        if (message != Callback)
        {
            return false;
        }

        switch ((uint)(lParam & 0xFFFF))
        {
            case WM_USER or WM_USER + 1: // picked with mouse or keyboard
                _onCommand(TrayCommand.Open);
                break;
            case WM_CONTEXTMENU:
                ShowMenu((short)(wParam & 0xFFFF), (short)((wParam >> 16) & 0xFFFF));
                break;
        }

        return true;
    }

    private void ShowMenu(int x, int y)
    {
        const uint text = 0, grayed = 1, isChecked = 8, separator = 0x800;
        const uint returnCommand = 0x100, rightButton = 2, bottomAlign = 0x20;

        var menu = CreatePopupMenu();
        AppendMenu(menu, text, (nuint)TrayCommand.Open, "Open Gabe's Wallpaper");
        SetMenuDefaultItem(menu, (uint)TrayCommand.Open, 0);
        AppendMenu(menu, separator, 0, null);
        AppendMenu(menu, text | (_state.HasWallpaper ? 0 : grayed), (nuint)TrayCommand.Pause, _state.PausedByUser ? "Resume" : "Pause");
        AppendMenu(menu, text | (_state.CanMute ? 0 : grayed) | (_state is { CanMute: true, Muted: true } ? isChecked : 0), (nuint)TrayCommand.Mute, "Mute");
        AppendMenu(menu, text | (_state.CanGoNext ? 0 : grayed), (nuint)TrayCommand.Next, "Next wallpaper");
        AppendMenu(menu, separator, 0, null);
        AppendMenu(menu, text, (nuint)TrayCommand.Quit, "Quit");

        // otherwise the menu won't close when you click away
        SetForegroundWindow(_owner.Handle);
        var command = (TrayCommand)TrackPopupMenuEx(menu, returnCommand | rightButton | bottomAlign, x, y, _owner.Handle, 0);
        PostMessage(_owner.Handle, 0, 0, 0);
        DestroyMenu(menu);
        if (command != TrayCommand.None)
        {
            _onCommand(command);
        }
    }
}
