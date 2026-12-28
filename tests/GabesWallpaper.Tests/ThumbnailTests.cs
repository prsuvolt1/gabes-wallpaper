using GabesWallpaper.Core;
using GabesWallpaper.Engine;
using SkiaSharp;

namespace GabesWallpaper.Tests;

public sealed class ThumbnailTests : TestFolder
{
    private static string Fixtures => Path.Combine(AppContext.BaseDirectory, "Fixtures");

    private async Task<(MediaInfo Info, SKBitmap Picture)> Make(WallpaperKind kind, string folder, string entry)
    {
        Directory.CreateDirectory(Paths.Root);
        var target = Path.Combine(Paths.Root, "thumb.jpg");
        var info = await new Thumbnailer(Paths).CreateAsync(kind, folder, entry, target, TestContext.Current.CancellationToken);
        return (info, SKBitmap.Decode(target));
    }

    [Fact]
    public async Task Video_thumbnail_skips_the_black_intro()
    {
        var (info, picture) = await Make(WallpaperKind.Video, Fixtures, "black-intro.mp4");
        using (picture)
        {
            Assert.Equal((320, 180), (info.Width, info.Height));
            Assert.InRange(info.DurationSeconds, 5.5, 6.5);
            Assert.True(Thumbnailer.Score(picture) >= 1);
        }
    }

    [Fact]
    public async Task Rotated_phone_video_is_upright()
    {
        var (info, picture) = await Make(WallpaperKind.Video, Fixtures, "portrait.mp4");
        using (picture)
        {
            Assert.Equal((180, 320), (info.Width, info.Height));
            Assert.Equal((180, 320), (picture.Width, picture.Height));
        }
    }

    [Theory]
    [InlineData(WallpaperKind.Video, "clip.webm", 160, 90)]
    [InlineData(WallpaperKind.Gif, "clip.gif", 96, 64)]
    public async Task Webm_and_gif_work(WallpaperKind kind, string file, int width, int height)
    {
        var (info, picture) = await Make(kind, Fixtures, file);
        using (picture)
        {
            Assert.Equal((width, height), (info.Width, info.Height));
            Assert.True(Thumbnailer.Score(picture) > 0.5);
        }
    }

    [Theory]
    [InlineData(SKEncodedImageFormat.Png, "a.png")]
    [InlineData(SKEncodedImageFormat.Jpeg, "a.jpg")]
    [InlineData(SKEncodedImageFormat.Webp, "a.webp")]
    public async Task Large_images_are_scaled_down_and_keep_their_shape(SKEncodedImageFormat format, string file)
    {
        using (var surface = SKSurface.Create(new SKImageInfo(3000, 1000)))
        {
            surface.Canvas.Clear(SKColors.OrangeRed);
            using var image = surface.Snapshot();
            using var data = image.Encode(format, 90);
            Write(file, data.ToArray());
        }

        var (info, picture) = await Make(WallpaperKind.Image, Sources, file);
        using (picture)
        {
            Assert.Equal((3000, 1000), (info.Width, info.Height));
            Assert.Equal((960, 320), (picture.Width, picture.Height));
            Assert.InRange(picture.GetPixel(400, 160).Red, 240, 255);
        }
    }

    [Theory]
    [InlineData(WallpaperKind.Image, "broken.png")]
    [InlineData(WallpaperKind.Video, "broken.mp4")]
    public async Task Damaged_files_give_a_message_for_the_user(WallpaperKind kind, string file)
    {
        Write(file, [.. kind == WallpaperKind.Image ? Png : Mp4, .. new byte[500]]);
        var error = await Assert.ThrowsAsync<UserFacingException>(() => Make(kind, Sources, file));
        Assert.Contains("damaged", error.Message);
    }

    [Fact]
    public async Task A_video_file_with_only_sound_is_refused() =>
        await Assert.ThrowsAsync<UserFacingException>(() => Make(WallpaperKind.Video, Fixtures, "sound-only.mp4"));

    [Fact]
    public async Task Web_page_thumbnail_is_a_real_rendering_of_the_page()
    {
        Assert.SkipWhen(string.IsNullOrEmpty(Microsoft.Web.WebView2.Core.CoreWebView2Environment.GetAvailableBrowserVersionString()), "WebView2 isn't installed.");
        Write("page/index.html", "<body style='margin:0;background:#000'><script src='paint.js'></script>");
        Write("page/paint.js", "document.body.innerHTML = '<div style=\"height:50vh;background:rgb(0,200,80)\"></div>'");
        var (_, picture) = await Make(WallpaperKind.Html, Path.Combine(Sources, "page"), "index.html");
        using (picture)
        {
            Assert.Equal((960, 540), (picture.Width, picture.Height));
            Assert.InRange(picture.GetPixel(480, 100).Green, 185, 215);
            Assert.InRange(picture.GetPixel(480, 500).Green, 0, 10);
        }
    }

    [Theory]
    [InlineData(FitMode.Fill, -80, 0, 480, 180)]
    [InlineData(FitMode.Fit, 0, 60, 320, 60)]
    [InlineData(FitMode.Stretch, 0, 0, 320, 180)]
    [InlineData(FitMode.Center, -440, -110, 1200, 400)]
    public void Fit_modes_place_a_wide_image_correctly(FitMode fit, float left, float top, float width, float height)
    {
        var (sourceWidth, sourceHeight) = fit switch { FitMode.Fill => (800, 300), FitMode.Fit => (1600, 300), _ => (1200, 400) };
        var target = Pictures.Place(sourceWidth, sourceHeight, fit, 320, 180);
        Assert.Equal((left, top, width, height), (target.Left, target.Top, MathF.Round(target.Width), MathF.Round(target.Height)));
    }
}
