using System.Text;
using System.Text.RegularExpressions;

namespace GabesWallpaper.Core;

public sealed record SourceFile(string FullPath, string RelativePath, long Size);

public sealed record ImportSource
{
    public required string Path { get; init; }
    public required WallpaperKind Kind { get; init; }
    public required bool IsFolder { get; init; }
    public required string SuggestedName { get; init; }

    // relative to the content folder, forward slashes
    public required string Entry { get; init; }

    // only set when a folder has several pages and no index.html
    public IReadOnlyList<string> EntryChoices { get; init; } = [];

    public required IReadOnlyList<SourceFile> Files { get; init; }

    public IReadOnlyList<string> SkippedFiles { get; init; } = [];

    // single html file that links to files next to it
    public bool UsesNeighbouringFiles { get; init; }

    public long TotalBytes => Files.Sum(f => f.Size);
}

public static partial class ImportInspector
{
    public const int MaxFiles = 20_000;

    public static ImportSource Inspect(string path, string libraryDirectory)
    {
        try
        {
            path = Path.GetFullPath(path);
            if (Directory.Exists(path))
            {
                return InspectFolder(path, libraryDirectory);
            }

            if (File.Exists(path))
            {
                return InspectFile(path);
            }

            throw new UserFacingException($"'{Path.GetFileName(path)}' can't be found. It may have been moved or deleted.");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Security.SecurityException)
        {
            throw new UserFacingException(ReadFailure(path, e), e);
        }
    }

    internal static string ReadFailure(string path, Exception e)
    {
        var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
        const int sharingViolation = unchecked((int)0x80070020);
        const int lockViolation = unchecked((int)0x80070021);
        return e switch
        {
            UnauthorizedAccessException or System.Security.SecurityException =>
                $"Windows won't let this app read '{name}'. Check that you have permission to open it.",
            FileNotFoundException or DirectoryNotFoundException =>
                $"'{name}' can't be found. It may have been moved or deleted.",
            IOException { HResult: sharingViolation or lockViolation } =>
                $"'{name}' is being used by another program. Close it there, then try again.",
            _ => $"'{name}' couldn't be read. ({e.Message})",
        };
    }

    private static ImportSource InspectFile(string path)
    {
        var fileName = Path.GetFileName(path);
        var header = FileTypes.ReadHeader(path);

        if (FileTypes.HasProgramExtension(path) || FileTypes.LooksLikeProgram(header))
        {
            throw new UserFacingException($"'{fileName}' is a program or script. Programs can't be used as wallpapers.");
        }

        if (!FileTypes.TryFromExtension(path, out var kind))
        {
            throw new UserFacingException(
                $"'{fileName}' isn't a supported type. Use an image (jpg, png, webp, bmp), a GIF, a video (mp4, webm, mkv, mov, avi) or an HTML page.");
        }

        if (header.Length == 0)
        {
            throw new UserFacingException($"'{fileName}' is empty.");
        }

        var usesNeighbours = false;
        if (kind == WallpaperKind.Html)
        {
            if (!FileTypes.LooksLikeText(header))
            {
                throw new UserFacingException($"'{fileName}' doesn't look like a web page.");
            }

            usesNeighbours = RefersToNeighbours(path);
        }
        else
        {
            // go by content, a GIF saved as .jpg should still animate
            kind = FileTypes.Sniff(header) ?? throw new UserFacingException(
                $"'{fileName}' is damaged, or isn't really {(kind == WallpaperKind.Video ? "a video" : "an image")}.");
        }

        var safeName = SafeFileName(fileName);
        return new ImportSource
        {
            Path = path,
            Kind = kind,
            IsFolder = false,
            SuggestedName = NameRules.Suggest(path),
            Entry = safeName,
            Files = [new SourceFile(path, safeName, new FileInfo(path).Length)],
            UsesNeighbouringFiles = usesNeighbours,
        };
    }

    private static ImportSource InspectFolder(string path, string libraryDirectory)
    {
        var name = new DirectoryInfo(path).Name;
        if (Path.GetPathRoot(path) is { } root
            && string.Equals(Path.TrimEndingDirectorySeparator(root), Path.TrimEndingDirectorySeparator(path), StringComparison.OrdinalIgnoreCase))
        {
            throw new UserFacingException("That's a whole drive. Pick the folder that holds the wallpaper's web page.");
        }

        var library = Path.GetFullPath(libraryDirectory);
        if (string.Equals(Path.TrimEndingDirectorySeparator(library), Path.TrimEndingDirectorySeparator(path), StringComparison.OrdinalIgnoreCase)
            || AppPaths.IsInside(path, library) || AppPaths.IsInside(library, path))
        {
            throw new UserFacingException("That folder is part of this app's own library, so it can't be imported again.");
        }

        var files = new List<SourceFile>();
        var skipped = new List<string>();
        Collect(new DirectoryInfo(path), "", files, skipped);

        var pages = files
            .Where(f => FileTypes.TryFromExtension(f.RelativePath, out var kind) && kind == WallpaperKind.Html)
            .Select(f => f.RelativePath)
            .OrderBy(p => p.Count(c => c == '/')).ThenBy(p => p, StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (pages.Count == 0)
        {
            throw new UserFacingException(
                $"'{name}' has no HTML page in it. To add pictures or videos, pick the files themselves instead of the folder.");
        }

        var depth = pages[0].Count(c => c == '/');
        var top = pages.Where(p => p.Count(c => c == '/') == depth).ToList();
        var index = top.FirstOrDefault(p => Path.GetFileNameWithoutExtension(p).Equals("index", StringComparison.OrdinalIgnoreCase));

        return new ImportSource
        {
            Path = path,
            Kind = WallpaperKind.Html,
            IsFolder = true,
            SuggestedName = NameRules.Suggest(path),
            Entry = index ?? top[0],
            EntryChoices = index is null && top.Count > 1 ? top : [],
            Files = files,
            SkippedFiles = skipped,
        };
    }

    private static void Collect(DirectoryInfo directory, string prefix, List<SourceFile> files, List<string> skipped)
    {
        foreach (var entry in directory.EnumerateFileSystemInfos())
        {
            var relative = prefix + entry.Name;

            // don't follow links out of the folder
            if (entry.LinkTarget is not null)
            {
                skipped.Add(relative);
                continue;
            }

            if (entry is DirectoryInfo child)
            {
                if (!child.Name.Equals(".git", StringComparison.OrdinalIgnoreCase))
                {
                    Collect(child, relative + "/", files, skipped);
                }

                continue;
            }

            if (entry.Name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)
                || entry.Name.Equals("thumbs.db", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (FileTypes.HasProgramExtension(entry.Name) || FileTypes.LooksLikeProgram(FileTypes.ReadHeader(entry.FullName, 16)))
            {
                skipped.Add(relative);
                continue;
            }

            files.Add(new SourceFile(entry.FullName, relative, ((FileInfo)entry).Length));
            if (files.Count > MaxFiles)
            {
                throw new UserFacingException(
                    $"That folder has more than {MaxFiles:N0} files, so it probably isn't just a wallpaper. Pick the folder that holds the web page.");
            }
        }
    }

    private static bool RefersToNeighbours(string page)
    {
        const int readLimit = 1024 * 1024;
        var header = FileTypes.ReadHeader(page, readLimit);
        var text = Encoding.UTF8.GetString(header);
        var folder = Path.GetDirectoryName(page)!;
        foreach (Match match in LocalReference().Matches(text))
        {
            var target = match.Groups["path"].Value.Split('?', '#')[0].Trim();
            if (target.Length == 0 || target.Contains(':') || target.StartsWith("//", StringComparison.Ordinal))
            {
                continue;
            }

            try
            {
                var full = Path.GetFullPath(Path.Combine(folder, Uri.UnescapeDataString(target).TrimStart('/')));
                if (File.Exists(full) && !string.Equals(full, page, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            catch (Exception e) when (e is ArgumentException or NotSupportedException or IOException)
            {
            }
        }

        return false;
    }

    // keep the name but swap out characters that break in a URL
    private static string SafeFileName(string name)
    {
        var safe = new StringBuilder(name.Length);
        foreach (var c in name)
        {
            safe.Append(c is '#' or '?' or '%' or '&' or '+' || char.IsControl(c) ? '_' : c);
        }

        return safe.ToString();
    }

    [GeneratedRegex("""(?:src|href|poster|data)\s*=\s*["'](?<path>[^"'<>]+)["']|url\(\s*["']?(?<path>[^"')]+)["']?\s*\)|(?:from|import)\s*\(?\s*["'](?<path>\.{1,2}/[^"']+)["']""", RegexOptions.IgnoreCase)]
    private static partial Regex LocalReference();
}
