namespace GabesWallpaper.Core;

public interface IDesktopWindows
{
    nint Progman { get; }

    IReadOnlyList<nint> VisibleDesktopWindows { get; }

    nint FindChild(nint parent, string className);

    // WS_EX_NOREDIRECTIONBITMAP, only set on the newer desktop
    bool IsComposedDirectly(nint window);
}

public enum DesktopLayoutKind
{
    // Win11 24H2+: icons and wallpaper are both children of Progman
    Raised,

    // Win10 / older Win11: icons in one WorkerW, wallpaper goes in the one behind it
    SplitWorkers,

    // icons still in Progman, empty WorkerW behind it
    WorkerBehindProgman,
}

// PlaceBelow is the sibling we have to sit right under, 0 = top
public sealed record DesktopLayout(DesktopLayoutKind Kind, nint Parent, nint IconView, nint PlaceBelow)
{
    public const string IconViewClass = "SHELLDLL_DefView";
    public const string WorkerClass = "WorkerW";

    // Goes by the windows that exist, not the Windows version. The same build can have either layout.
    // null = no usable layer yet
    public static DesktopLayout? Detect(IDesktopWindows windows)
    {
        var progman = windows.Progman;
        if (progman == 0)
        {
            return null;
        }

        var iconsInProgman = windows.FindChild(progman, IconViewClass);
        if (iconsInProgman != 0 && (windows.IsComposedDirectly(progman) || windows.FindChild(progman, WorkerClass) != 0))
        {
            return new DesktopLayout(DesktopLayoutKind.Raised, progman, iconsInProgman, iconsInProgman);
        }

        // on both older layouts it's the first empty WorkerW behind the icons
        nint icons = 0;
        foreach (var window in windows.VisibleDesktopWindows)
        {
            var iconView = windows.FindChild(window, IconViewClass);
            if (iconView != 0)
            {
                icons = iconView;
            }
            else if (icons != 0 && window != progman)
            {
                var kind = icons == iconsInProgman ? DesktopLayoutKind.WorkerBehindProgman : DesktopLayoutKind.SplitWorkers;
                return new DesktopLayout(kind, window, icons, 0);
            }
        }

        return null;
    }
}
