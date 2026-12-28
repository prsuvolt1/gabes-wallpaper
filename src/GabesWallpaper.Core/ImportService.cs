namespace GabesWallpaper.Core;

public sealed record MediaInfo(int Width, int Height, double DurationSeconds);

public interface IThumbnailer
{
    Task<MediaInfo> CreateAsync(WallpaperKind kind, string contentDirectory, string entry, string thumbnailPath, CancellationToken cancellation);
}

public enum ImportStage { Copying, MakingThumbnail, Done }

public readonly record struct ImportProgress(ImportStage Stage, double Fraction);

public sealed class ImportService(LibraryService library, IThumbnailer thumbnailer, Func<string, long>? freeSpace = null)
{
    private const long SpareBytes = 200L * 1024 * 1024;
    private const int BufferSize = 1024 * 1024;

    private readonly Func<string, long> _freeSpace = freeSpace ?? (path => new DriveInfo(Path.GetPathRoot(path)!).AvailableFreeSpace);

    public ImportSource Inspect(string path) => ImportInspector.Inspect(path, library.Paths.Library);

    // All or nothing: the item is only added once the copy opens and has a thumbnail.
    public async Task<WallpaperItem> ImportAsync(
        ImportSource source,
        string name,
        string? folderId,
        WallpaperSettings settings,
        IProgress<ImportProgress>? progress = null,
        CancellationToken cancellation = default)
    {
        var cleaned = NameRules.Clean(name);
        if (cleaned.Length == 0)
        {
            cleaned = source.SuggestedName;
        }

        var paths = library.Paths;
        var id = LibraryService.NewId();
        var staging = Path.Combine(paths.Staging, id);
        var content = Path.Combine(staging, "content");
        var finalName = $"{NameRules.DirectorySlug(cleaned)}-{id}";
        var final = Path.Combine(paths.Library, finalName);

        try
        {
            Directory.CreateDirectory(content);
            var needed = source.TotalBytes;
            if (_freeSpace(paths.Library) < needed + SpareBytes)
            {
                throw new UserFacingException($"There isn't enough free space to import this. It needs about {FormatBytes(needed + SpareBytes)}.");
            }

            await Task.Run(() => CopyAsync(source, content, progress, cancellation), cancellation).ConfigureAwait(false);

            progress?.Report(new ImportProgress(ImportStage.MakingThumbnail, 1));
            var info = await thumbnailer
                .CreateAsync(source.Kind, content, source.Entry, Path.Combine(staging, "thumb.jpg"), cancellation)
                .ConfigureAwait(false);
            cancellation.ThrowIfCancellationRequested();

            await MoveAsync(staging, final, cancellation).ConfigureAwait(false);
            WallpaperItem item;
            try
            {
                item = library.Add(new WallpaperItem
                {
                    Id = id,
                    Name = cleaned,
                    Kind = source.Kind,
                    Directory = finalName,
                    Entry = source.Entry,
                    FolderId = folderId,
                    AddedAt = DateTimeOffset.Now,
                    SizeBytes = needed,
                    Width = info.Width,
                    Height = info.Height,
                    DurationSeconds = info.DurationSeconds,
                    Settings = settings,
                });
            }
            catch
            {
                LibraryService.TryDelete(final);
                throw;
            }

            progress?.Report(new ImportProgress(ImportStage.Done, 1));
            return item;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            LibraryService.TryDelete(staging);
            throw new UserFacingException(ImportInspector.ReadFailure(source.Path, e), e);
        }
        catch
        {
            LibraryService.TryDelete(staging);
            throw;
        }
    }

    public static string FormatBytes(long bytes) => bytes switch
    {
        >= 1L << 30 => $"{bytes / (double)(1L << 30):0.#} GB",
        >= 1L << 20 => $"{bytes / (double)(1L << 20):0.#} MB",
        >= 1L << 10 => $"{bytes / (double)(1L << 10):0} KB",
        _ => $"{bytes} bytes",
    };

    private static async Task CopyAsync(ImportSource source, string content, IProgress<ImportProgress>? progress, CancellationToken cancellation)
    {
        var total = Math.Max(1, source.TotalBytes);
        long copied = 0;
        var lastReport = 0L;
        var buffer = new byte[BufferSize];

        foreach (var file in source.Files)
        {
            var target = Path.GetFullPath(Path.Combine(content, file.RelativePath));
            if (!AppPaths.IsInside(content, target))
            {
                throw new UserFacingException($"'{file.RelativePath}' has an unsafe path, so this can't be imported.");
            }

            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            await using var input = new FileStream(
                file.FullPath, FileMode.Open, FileAccess.Read, FileShare.Read, 1, FileOptions.Asynchronous | FileOptions.SequentialScan);
            await using var output = new FileStream(
                target, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.Asynchronous);

            var first = true;
            int read;
            while ((read = await input.ReadAsync(buffer, cancellation).ConfigureAwait(false)) > 0)
            {
                // check again, the file could've changed since Inspect
                if (first && FileTypes.LooksLikeProgram(buffer.AsSpan(0, read)))
                {
                    throw new UserFacingException($"'{file.RelativePath}' is a program. Programs can't be used as wallpapers.");
                }

                first = false;
                await output.WriteAsync(buffer.AsMemory(0, read), cancellation).ConfigureAwait(false);
                copied += read;
                if (Environment.TickCount64 - lastReport >= 50)
                {
                    lastReport = Environment.TickCount64;
                    progress?.Report(new ImportProgress(ImportStage.Copying, Math.Min(1, copied / (double)total)));
                }
            }
        }

        progress?.Report(new ImportProgress(ImportStage.Copying, 1));
    }

    private static async Task MoveAsync(string from, string to, CancellationToken cancellation)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                Directory.Move(from, to);
                return;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException && attempt < 25)
            {
                // antivirus likes to hold new files open for a second
                await Task.Delay(200, cancellation).ConfigureAwait(false);
            }
        }
    }
}
