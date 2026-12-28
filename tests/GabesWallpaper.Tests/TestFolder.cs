using GabesWallpaper.Core;

namespace GabesWallpaper.Tests;

public abstract class TestFolder : IDisposable
{
    protected TestFolder()
    {
        Root = Path.Combine(Path.GetTempPath(), "GabesWallpaperTests", Guid.NewGuid().ToString("N"));
        Sources = Directory.CreateDirectory(Path.Combine(Root, "sources")).FullName;
        Paths = new AppPaths(Path.Combine(Root, "data"));
        Library = new LibraryService(Paths);
    }

    protected string Root { get; }
    protected string Sources { get; }
    protected AppPaths Paths { get; }
    protected LibraryService Library { get; }

    protected static byte[] Png { get; } = [0x89, (byte)'P', (byte)'N', (byte)'G', 13, 10, 26, 10, 1, 2, 3, 4];
    protected static byte[] Mp4 { get; } = [0, 0, 0, 24, .. "ftypisom"u8, 1, 2, 3, 4];

    protected string Write(string relative, byte[] content)
    {
        var path = Path.Combine(Sources, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, content);
        return path;
    }

    protected string Write(string relative, string content) => Write(relative, System.Text.Encoding.UTF8.GetBytes(content));

    public void Dispose()
    {
        GC.SuppressFinalize(this);
        for (var attempt = 0; attempt < 20; attempt++)
        {
            try
            {
                Directory.Delete(Root, recursive: true);
                return;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(100);
            }
        }
    }
}

internal sealed class FakeThumbnailer : IThumbnailer
{
    public Exception? Failure { get; init; }
    public string? SeenContent { get; private set; }

    public Task<MediaInfo> CreateAsync(WallpaperKind kind, string contentDirectory, string entry, string thumbnailPath, CancellationToken cancellation)
    {
        SeenContent = contentDirectory;
        Assert.True(File.Exists(Path.Combine(contentDirectory, entry)));
        if (Failure is not null)
        {
            throw Failure;
        }

        File.WriteAllText(thumbnailPath, "thumbnail");
        return Task.FromResult(new MediaInfo(1920, 1080, 12.5));
    }
}
