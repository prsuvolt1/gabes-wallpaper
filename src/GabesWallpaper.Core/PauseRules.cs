namespace GabesWallpaper.Core;

[Flags]
public enum PauseReasons
{
    None = 0,
    User = 1,
    Fullscreen = 2,
    Maximized = 4,
    Locked = 8,
    DisplayOff = 16,
    Battery = 32,
}

public readonly record struct PixelRect(int Left, int Top, int Right, int Bottom)
{
    public int Width => Right - Left;
    public int Height => Bottom - Top;

    // a couple of pixels of slack for rounding
    public bool Covers(PixelRect other, int tolerance = 2) =>
        Left <= other.Left + tolerance && Top <= other.Top + tolerance
        && Right >= other.Right - tolerance && Bottom >= other.Bottom - tolerance;
}

// Bounds is without the invisible resize border.
// IsOverlay = click-through or see-through, like game overlays.
public readonly record struct WindowInfo(PixelRect Bounds, bool IsMaximized, bool IsOverlay);

public readonly record struct SystemState(
    bool PausedByUser, bool FullscreenApp, bool MaximizedApp, bool Locked, bool DisplayOff, bool OnBattery);

public static class PauseRules
{
    public static PauseReasons Evaluate(in SystemState state, AppSettings settings)
    {
        var reasons = PauseReasons.None;
        if (state.PausedByUser)
        {
            reasons |= PauseReasons.User;
        }

        if (state.FullscreenApp && settings.PauseOnFullscreen)
        {
            reasons |= PauseReasons.Fullscreen;
        }

        if (state.MaximizedApp && settings.PauseOnMaximized)
        {
            reasons |= PauseReasons.Maximized;
        }

        if (state.Locked && settings.PauseOnLock)
        {
            reasons |= PauseReasons.Locked;
        }

        if (state.DisplayOff && settings.PauseOnDisplayOff)
        {
            reasons |= PauseReasons.DisplayOff;
        }

        if (state.OnBattery && settings.PauseOnBattery)
        {
            reasons |= PauseReasons.Battery;
        }

        return reasons;
    }

    public static (bool Fullscreen, bool Maximized) FindCover(IEnumerable<WindowInfo> windows, PixelRect monitor, PixelRect workArea)
    {
        var fullscreen = false;
        var maximized = false;
        foreach (var window in windows)
        {
            if (window.IsOverlay)
            {
                continue;
            }

            if (window.IsMaximized && window.Bounds.Covers(workArea))
            {
                // with an auto-hide taskbar a maximised window covers everything too
                maximized = true;
            }
            else if (window.Bounds.Covers(monitor))
            {
                fullscreen = true;
            }
        }

        return (fullscreen, maximized);
    }

    public static string Describe(PauseReasons reasons) => reasons switch
    {
        PauseReasons.None => "Playing",
        _ when reasons.HasFlag(PauseReasons.User) => "Paused",
        _ when reasons.HasFlag(PauseReasons.Locked) => "Paused while the PC is locked",
        _ when reasons.HasFlag(PauseReasons.DisplayOff) => "Paused while the display is off",
        _ when reasons.HasFlag(PauseReasons.Fullscreen) => "Paused while an app is fullscreen",
        _ when reasons.HasFlag(PauseReasons.Maximized) => "Paused while a window is maximised",
        _ => "Paused on battery",
    };
}

public static class Rotation
{
    public static List<WallpaperItem> Scope(LibraryData library, AppSettings settings) =>
        settings.ShuffleEnabled && settings.ShuffleFolderId is { } folder && library.Folders.Any(f => f.Id == folder)
            ? [.. library.Items.Where(i => i.FolderId == folder)]
            : library.Items;

    // shuffle on: random but not the current one, off: next in library order
    public static WallpaperItem? Next(LibraryData library, AppSettings settings, Random random)
    {
        var scope = Scope(library, settings);
        if (settings.ShuffleEnabled)
        {
            var others = scope.Where(i => i.Id != settings.ActiveId).ToList();
            return others.Count > 0 ? others[random.Next(others.Count)] : scope.FirstOrDefault();
        }

        var ordered = DisplayOrder(scope).ToList();
        var current = ordered.FindIndex(i => i.Id == settings.ActiveId);
        return ordered.Count == 0 ? null : ordered[(current + 1) % ordered.Count];
    }

    public static IEnumerable<WallpaperItem> DisplayOrder(IEnumerable<WallpaperItem> items) =>
        items.OrderByDescending(i => i.AddedAt).ThenBy(i => i.Id, StringComparer.Ordinal);
}
