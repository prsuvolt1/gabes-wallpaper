using System.Drawing;
using GabesWallpaper.Core;
using Microsoft.Web.WebView2.Core;
using SkiaSharp;

namespace GabesWallpaper.Engine;

public sealed class Thumbnailer(AppPaths paths) : IThumbnailer
{
    private const int MaxWidth = 960;
    private const int MaxHeight = 720;

    public Task<MediaInfo> CreateAsync(
        WallpaperKind kind, string contentDirectory, string entry, string thumbnailPath, CancellationToken cancellation) => kind switch
    {
        WallpaperKind.Image => Task.Run(() => FromImage(Path.Combine(contentDirectory, entry), thumbnailPath), cancellation),
        WallpaperKind.Html => FromWebPageAsync(contentDirectory, entry, thumbnailPath, cancellation),
        _ => Task.Run(() => FromVideo(kind, Path.Combine(contentDirectory, entry), thumbnailPath, cancellation), cancellation),
    };

    private static MediaInfo FromImage(string path, string thumbnailPath)
    {
        using var picture = Pictures.Load(path, MaxWidth, MaxHeight);
        var (width, height) = FitInside(picture.FullWidth, picture.FullHeight);
        using var surface = SKSurface.Create(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul));
        surface.Canvas.Clear(SKColors.Black);
        Pictures.Draw(surface.Canvas, picture, picture.FullWidth, picture.FullHeight, FitMode.Stretch, width, height);
        using var image = surface.Snapshot();
        Save(image, thumbnailPath);
        return new MediaInfo(picture.FullWidth, picture.FullHeight, 0);
    }

    private static unsafe MediaInfo FromVideo(WallpaperKind kind, string path, string thumbnailPath, CancellationToken cancellation)
    {
        var what = kind == WallpaperKind.Gif ? "GIF" : "video";
        var restarted = new AutoResetEvent(false);
        var failure = 0;
        using var video = new SoftwareVideo("no", (id, error) =>
        {
            if (id == MpvNative.EventEndFile)
            {
                failure = error < 0 ? error : -1;
                restarted.Set();
            }
            else if (id == MpvNative.EventPlaybackRestart)
            {
                restarted.Set();
            }
        }, ("pause", "yes"), ("keep-open", "yes"), ("hr-seek", "yes"));

        video.Player.Load(path);
        if (!Wait(restarted, 20_000, cancellation) || failure != 0)
        {
            throw new UserFacingException($"This {what} couldn't be opened. It may be damaged, or use a format that isn't supported.");
        }

        var fullWidth = (int)video.Player.GetNumber("video-params/dw");
        var fullHeight = (int)video.Player.GetNumber("video-params/dh");
        if (fullWidth <= 0 || fullHeight <= 0)
        {
            throw new UserFacingException($"This {what} has no picture in it, only sound.");
        }

        if (video.Player.GetNumber("video-params/rotate") is 90 or 270)
        {
            (fullWidth, fullHeight) = (fullHeight, fullWidth);
        }

        var duration = video.Player.GetNumber("duration");
        var (width, height) = FitInside(fullWidth, fullHeight);
        var info = new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Opaque);
        using var frame = new SKBitmap(info);
        using var best = new SKBitmap(info);
        var bestScore = double.MinValue;

        // lots of clips fade in from black, so try a few spots
        foreach (var percent in new[] { 20, 40, 60, 10, 80, 0 })
        {
            if (duration > 0.2)
            {
                restarted.Reset();
                video.Player.Command("seek", percent.ToString(System.Globalization.CultureInfo.InvariantCulture), "absolute-percent+exact");
                if (!Wait(restarted, 8_000, cancellation) || failure != 0)
                {
                    continue;
                }
            }

            video.WaitForFrame(TimeSpan.FromSeconds(1));
            if (!video.Render((void*)frame.GetPixels(), width, height, frame.RowBytes))
            {
                continue;
            }

            var score = Score(frame);
            if (score > bestScore)
            {
                bestScore = score;
                frame.CopyTo(best);
            }

            if (score >= GoodScore || duration <= 0.2)
            {
                break;
            }
        }

        if (bestScore == double.MinValue)
        {
            throw new UserFacingException($"This {what} couldn't be opened. It may be damaged, or use a format that isn't supported.");
        }

        using var image = SKImage.FromBitmap(best);
        Save(image, thumbnailPath);
        return new MediaInfo(fullWidth, fullHeight, duration);
    }

    private const double GoodScore = 1;

    // >= 1 means there's something to see, black/white/flat frames score lower
    internal static double Score(SKBitmap frame)
    {
        double sum = 0, squares = 0;
        var count = 0;
        var pixels = frame.GetPixelSpan();
        for (var y = 0; y < frame.Height; y += 8)
        {
            for (var x = 0; x < frame.Width; x += 8)
            {
                var i = y * frame.RowBytes + x * 4;
                var light = 0.114 * pixels[i] + 0.587 * pixels[i + 1] + 0.299 * pixels[i + 2];
                sum += light;
                squares += light * light;
                count++;
            }
        }

        var mean = sum / count;
        var deviation = Math.Sqrt(Math.Max(0, squares / count - mean * mean));
        return Math.Min(mean / 24, 1) * Math.Min(deviation / 8, 1) * (mean > 245 ? 0.5 : 1);
    }

    private async Task<MediaInfo> FromWebPageAsync(string contentDirectory, string entry, string thumbnailPath, CancellationToken cancellation)
    {
        if (WebSandbox.RuntimeVersion() is null)
        {
            throw new UserFacingException(
                "Web wallpapers need Microsoft's WebView2 Runtime, which isn't installed. Run the Gabe's Wallpaper installer again to add it.");
        }

        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            // WebView2 needs a message loop, so give it its own thread
            using var loop = new MessageLoop();
            loop.Post(async () =>
            {
                try
                {
                    await CaptureWebPageAsync(contentDirectory, entry, thumbnailPath, cancellation);
                    done.TrySetResult();
                }
                catch (Exception e)
                {
                    done.TrySetException(e);
                }

                MessageLoop.Quit();
            });
            loop.Run();
        }) { IsBackground = true, Name = "web thumbnail" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        try
        {
            await done.Task.WaitAsync(TimeSpan.FromSeconds(40), cancellation).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not (UserFacingException or OperationCanceledException))
        {
            Log.Error("The web page couldn't be captured", e);
            throw new UserFacingException("This web page couldn't be opened.", e);
        }

        return new MediaInfo(0, 0, 0);
    }

    private async Task CaptureWebPageAsync(string contentDirectory, string entry, string thumbnailPath, CancellationToken cancellation)
    {
        const int width = 1600, height = 900;
        using var window = new OffscreenWindow(width, height);

        // always offline, nobody has allowed network for it yet
        using var sandbox = await WebSandbox.CreateAsync(
            window.Handle, Path.Combine(paths.Cache, "Web", "thumbnails"), "thumbnail", contentDirectory, entry, allowNetwork: false);
        sandbox.Controller.ShouldDetectMonitorScaleChanges = false;
        sandbox.Controller.RasterizationScale = 1;
        sandbox.Controller.Bounds = new Rectangle(0, 0, width, height);
        sandbox.View.IsMuted = true;

        var loaded = new TaskCompletionSource<bool>();
        sandbox.PageLoaded += e => loaded.TrySetResult(e.IsSuccess);
        sandbox.View.ProcessFailed += (_, _) => loaded.TrySetResult(false);
        sandbox.Start();

        // might never finish loading but still have drawn something
        await Task.WhenAny(loaded.Task, Task.Delay(8000, cancellation));
        cancellation.ThrowIfCancellationRequested();
        if (loaded.Task is { IsCompletedSuccessfully: true, Result: false })
        {
            throw new UserFacingException("This web page couldn't be opened.");
        }

        SKBitmap? best = null;
        var bestScore = double.MinValue;
        try
        {
            foreach (var delay in new[] { 1000, 1500, 2500 })
            {
                await Task.Delay(delay, cancellation);
                using var stream = new MemoryStream();
                await sandbox.View.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, stream);
                stream.Position = 0;
                using var decoded = SKBitmap.Decode(stream, new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul));
                if (decoded is null)
                {
                    continue;
                }

                var score = Score(decoded);
                if (score > bestScore)
                {
                    bestScore = score;
                    best?.Dispose();
                    best = decoded.Copy();
                }

                // dark pages are common, take any sign of content
                if (score > 0.02)
                {
                    break;
                }
            }

            if (best is null)
            {
                throw new UserFacingException("This web page couldn't be opened.");
            }

            var (w, h) = FitInside(width, height);
            using var small = best.Resize(new SKImageInfo(w, h), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
            using var image = SKImage.FromBitmap(small);
            Save(image, thumbnailPath);
        }
        finally
        {
            best?.Dispose();
        }
    }

    private static (int Width, int Height) FitInside(int width, int height)
    {
        var scale = Math.Min(1.0, Math.Min(MaxWidth / (double)width, MaxHeight / (double)height));
        return (Math.Max(1, (int)Math.Round(width * scale)), Math.Max(1, (int)Math.Round(height * scale)));
    }

    private static bool Wait(WaitHandle handle, int milliseconds, CancellationToken cancellation)
    {
        var index = WaitHandle.WaitAny([handle, cancellation.WaitHandle], milliseconds);
        cancellation.ThrowIfCancellationRequested();
        return index == 0;
    }

    private static void Save(SKImage image, string path)
    {
        using var data = image.Encode(SKEncodedImageFormat.Jpeg, 88);
        using var file = File.Create(path);
        data.SaveTo(file);
    }

    private sealed class OffscreenWindow : NativeWindow
    {
        public OffscreenWindow(int width, int height) => Create(
            "Gabe's Wallpaper thumbnail", Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE, Native.WS_POPUP | Native.WS_VISIBLE,
            -32000, -32000, width, height, 0);

        protected override nint? OnMessage(uint message, nuint wParam, nint lParam) => null;
    }
}
