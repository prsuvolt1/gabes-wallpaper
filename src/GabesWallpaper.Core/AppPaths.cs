namespace GabesWallpaper.Core;

public sealed class AppPaths
{
    // tests point this at a temp folder
    public const string OverrideVariable = "GABES_WALLPAPER_DATA";

    public AppPaths(string root) => Root = Path.GetFullPath(root);

    public static AppPaths Default { get; } = new(
        Environment.GetEnvironmentVariable(OverrideVariable) is { Length: > 0 } custom
            ? custom
            : Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.Create),
                "GabesWallpaper"));

    public string Root { get; }
    public string SettingsFile => Path.Combine(Root, "settings.json");
    public string LinksFile => Path.Combine(Root, "links.json");
    public string Library => Path.Combine(Root, "Library");
    public string LibraryFile => Path.Combine(Library, "library.json");
    public string Staging => Path.Combine(Library, ".importing");
    public string Cache => Path.Combine(Root, "Cache");
    public string Logs => Path.Combine(Root, "Logs");

    public string ItemDirectory(WallpaperItem item) => Path.Combine(Library, item.Directory);
    public string ContentDirectory(WallpaperItem item) => Path.Combine(ItemDirectory(item), "content");
    public string EntryFile(WallpaperItem item) => Path.GetFullPath(Path.Combine(ContentDirectory(item), item.Entry));
    public string Thumbnail(WallpaperItem item) => Path.Combine(ItemDirectory(item), "thumb.jpg");

    // library.json can be edited by hand, so check its paths before opening or deleting anything
    public bool IsContained(WallpaperItem item)
    {
        if (string.IsNullOrWhiteSpace(item.Directory) || string.IsNullOrWhiteSpace(item.Entry)
            || item.Directory.IndexOfAny(['/', '\\', ':']) >= 0 || item.Directory is "." or ".."
            || item.Directory.StartsWith('.') || Path.IsPathRooted(item.Entry))
        {
            return false;
        }

        try
        {
            return IsInside(ContentDirectory(item), EntryFile(item));
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    public static bool IsInside(string directory, string path)
    {
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory)) + Path.DirectorySeparatorChar;
        return Path.GetFullPath(path).StartsWith(root, StringComparison.OrdinalIgnoreCase);
    }
}
