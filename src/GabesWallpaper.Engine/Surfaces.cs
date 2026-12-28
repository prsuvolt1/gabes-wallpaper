using System.Collections.Concurrent;
using System.Globalization;
using GabesWallpaper.Core;
using SkiaSharp;
using static GabesWallpaper.Engine.Native;

namespace GabesWallpaper.Engine;

internal abstract class Surface(WallpaperWindow window) : IDisposable
{
    protected WallpaperWindow Window { get; } = window;

    public event Action? Ready;

    public event Action<string>? Failed;

    public virtual double Position => 0;

    public abstract void Load(PlayerMessage request);
    public abstract void Apply(WallpaperSettings settings);
    public abstract void SetPaused(bool paused);
    public virtual string? Describe() => null;
    public virtual void Dispose()
    {
    }

    protected void RaiseReady() => Ready?.Invoke();
    protected void RaiseFailed(string message) => Failed?.Invoke(message);
}

// screen-format GDI bitmap, basically free to show
internal sealed unsafe class ScreenBitmap : IDisposable
{
    private readonly nint _dc;
    private readonly nint _bitmap;
    private readonly nint _previous;
    private readonly nint _bits;

    public ScreenBitmap(int width, int height)
    {
        Width = width;
        Height = height;
        var info = new BITMAPINFOHEADER
        {
            Size = (uint)sizeof(BITMAPINFOHEADER), Width = width, Height = -height, Planes = 1, BitCount = 32,
        };
        _dc = CreateCompatibleDC(0);
        _bitmap = CreateDIBSection(_dc, info, 0, out _bits, 0, 0);
        if (_bitmap == 0)
        {
            DeleteDC(_dc);
            throw new OutOfMemoryException("The screen bitmap couldn't be created.");
        }

        _previous = SelectObject(_dc, _bitmap);
    }

    public int Width { get; }
    public int Height { get; }

    public void Draw(Action<SKCanvas> draw)
    {
        using var surface = SKSurface.Create(new SKImageInfo(Width, Height, SKColorType.Bgra8888, SKAlphaType.Premul), _bits, Width * 4);
        surface.Canvas.Clear(SKColors.Black);
        draw(surface.Canvas);
        surface.Flush();
    }

    public void CopyTo(nint hdc, RECT client) => BitBlt(hdc, 0, 0, client.Width, client.Height, _dc, 0, 0, 0x00CC0020 /* SRCCOPY */);

    public void Dispose()
    {
        SelectObject(_dc, _previous);
        DeleteObject(_bitmap);
        DeleteDC(_dc);
    }
}

internal sealed class ImageSurface : Surface
{
    private string _path = "";
    private FitMode _fit;
    private ScreenBitmap? _bitmap;

    public ImageSurface(WallpaperWindow window) : base(window) => window.Resized += Render;

    public override void Load(PlayerMessage request)
    {
        _path = Path.Combine(request.Content!, request.Entry!);
        _fit = request.Settings!.Fit;
        Render();
        if (_bitmap is not null)
        {
            RaiseReady();
        }
    }

    public override void Apply(WallpaperSettings settings)
    {
        if (settings.Fit != _fit)
        {
            _fit = settings.Fit;
            Render();
        }
    }

    public override void SetPaused(bool paused)
    {
    }

    public override void Dispose()
    {
        Window.Paint = null;
        _bitmap?.Dispose();
        _bitmap = null;
    }

    private void Render()
    {
        if (_path.Length == 0 || Window.Width == 0)
        {
            return;
        }

        try
        {
            var bitmap = new ScreenBitmap(Window.Width, Window.Height);
            using (var image = Pictures.Load(_path, Window.Width, Window.Height))
            {
                bitmap.Draw(canvas => Pictures.Draw(canvas, image, image.FullWidth, image.FullHeight, _fit, Window.Width, Window.Height));
            }

            _bitmap?.Dispose();
            _bitmap = bitmap;
            Window.Paint = bitmap.CopyTo;
            InvalidateRect(Window.Handle, 0, false);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Log.Error("The image couldn't be shown", e);
            RaiseFailed("This image couldn't be opened.");
        }

        TrimMemory();
    }
}

internal static class Pictures
{
    public sealed class Picture(SKImage image, int fullWidth, int fullHeight) : IDisposable
    {
        public SKImage Image { get; } = image;

        // original size, can be bigger than the decoded bitmap
        public int FullWidth { get; } = fullWidth;
        public int FullHeight { get; } = fullHeight;

        public void Dispose() => Image.Dispose();
    }

    // big JPEGs get decoded at a reduced size when that's enough
    public static Picture Load(string path, int targetWidth, int targetHeight)
    {
        using var codec = SKCodec.Create(path, out var result);
        if (codec is null)
        {
            throw new UserFacingException($"This image couldn't be opened. It may be damaged. ({result})");
        }

        var turned = codec.EncodedOrigin >= SKEncodedOrigin.LeftTop;
        var full = codec.Info.Size;
        var (needWidth, needHeight) = turned ? (targetHeight, targetWidth) : (targetWidth, targetHeight);
        var scale = Math.Min(1f, Math.Max(needWidth / (float)full.Width, needHeight / (float)full.Height));
        var size = codec.GetScaledDimensions(scale);
        while ((size.Width < Math.Min(needWidth, full.Width) || size.Height < Math.Min(needHeight, full.Height)) && scale < 1)
        {
            // codecs only do certain steps, go up until it's big enough
            scale = Math.Min(1f, scale + 0.125f);
            size = codec.GetScaledDimensions(scale);
        }

        using var colorSpace = SKColorSpace.CreateSrgb();
        var info = new SKImageInfo(size.Width, size.Height, SKColorType.Bgra8888, SKAlphaType.Premul, colorSpace);
        var bitmap = new SKBitmap(info);
        try
        {
            result = codec.GetPixels(info, bitmap.GetPixels());
            if (result is not (SKCodecResult.Success or SKCodecResult.IncompleteInput))
            {
                throw new UserFacingException($"This image couldn't be opened. It may be damaged. ({result})");
            }

            if (codec.EncodedOrigin != SKEncodedOrigin.TopLeft)
            {
                var upright = Turn(bitmap, codec.EncodedOrigin);
                bitmap.Dispose();
                bitmap = upright;
            }

            bitmap.SetImmutable();
            return new Picture(SKImage.FromBitmap(bitmap), turned ? full.Height : full.Width, turned ? full.Width : full.Height);
        }
        finally
        {
            bitmap.Dispose();
        }
    }

    public static void Draw(SKCanvas canvas, Picture picture, int fullWidth, int fullHeight, FitMode fit, int width, int height)
    {
        var target = Place(fullWidth, fullHeight, fit, width, height);
        var shrinking = target.Width < picture.Image.Width;
        var sampling = shrinking ? new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear) : new SKSamplingOptions(SKCubicResampler.Mitchell);
        using var paint = new SKPaint { IsAntialias = true };
        canvas.DrawImage(picture.Image, target, sampling, paint);
    }

    public static SKRect Place(int sourceWidth, int sourceHeight, FitMode fit, int width, int height)
    {
        if (fit == FitMode.Stretch)
        {
            return new SKRect(0, 0, width, height);
        }

        var x = width / (float)sourceWidth;
        var y = height / (float)sourceHeight;
        var scale = fit switch
        {
            FitMode.Fill => Math.Max(x, y),
            FitMode.Fit => Math.Min(x, y),
            _ => 1f,
        };
        var w = sourceWidth * scale;
        var h = sourceHeight * scale;
        var left = MathF.Round((width - w) / 2);
        var top = MathF.Round((height - h) / 2);
        return new SKRect(left, top, left + w, top + h);
    }

    private static SKBitmap Turn(SKBitmap source, SKEncodedOrigin origin)
    {
        var swap = origin >= SKEncodedOrigin.LeftTop;
        var (w, h) = (source.Width, source.Height);
        var result = new SKBitmap(source.Info.WithSize(swap ? h : w, swap ? w : h));
        using var canvas = new SKCanvas(result);
        var matrix = origin switch
        {
            SKEncodedOrigin.TopRight => new SKMatrix(-1, 0, w, 0, 1, 0, 0, 0, 1),
            SKEncodedOrigin.BottomRight => new SKMatrix(-1, 0, w, 0, -1, h, 0, 0, 1),
            SKEncodedOrigin.BottomLeft => new SKMatrix(1, 0, 0, 0, -1, h, 0, 0, 1),
            SKEncodedOrigin.LeftTop => new SKMatrix(0, 1, 0, 1, 0, 0, 0, 0, 1),
            SKEncodedOrigin.RightTop => new SKMatrix(0, -1, h, 1, 0, 0, 0, 0, 1),
            SKEncodedOrigin.RightBottom => new SKMatrix(0, -1, h, -1, 0, w, 0, 0, 1),
            SKEncodedOrigin.LeftBottom => new SKMatrix(0, 1, 0, -1, 0, w, 0, 0, 1),
            _ => SKMatrix.Identity,
        };
        canvas.SetMatrix(matrix);
        canvas.DrawBitmap(source, 0, 0, new SKSamplingOptions(SKFilterMode.Nearest));
        return result;
    }
}

internal sealed class VideoSurface : Surface
{
    // mpv makes its own window inside ours and messages our thread while doing it. Calling mpv from
    // that thread can deadlock, so everything goes through this queue.
    private readonly BlockingCollection<Action<MpvPlayer>> _work = [];
    private readonly Thread _worker;
    private readonly SynchronizationContext _ui = SynchronizationContext.Current!;
    private readonly bool _hasSound;
    private WallpaperSettings _settings = new();
    private bool _ready;

    public VideoSurface(WallpaperWindow window, WallpaperKind kind) : base(window)
    {
        _hasSound = kind == WallpaperKind.Video;
        var handle = window.Handle;
        _worker = new Thread(() => Run(handle)) { IsBackground = true, Name = "mpv commands" };
    }

    public override double Position => double.TryParse(Ask("time-pos"), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : 0;

    public override void Load(PlayerMessage request)
    {
        _settings = request.Settings!;
        var path = Path.Combine(request.Content!, request.Entry!);
        var paused = request.Paused;
        _worker.Start();
        _work.Add(player =>
        {
            Configure(player, null, _settings);
            player.Set("pause", paused ? "yes" : "no");
            player.Load(path, request.Position);
        });
    }

    public override void Apply(WallpaperSettings settings)
    {
        var previous = _settings;
        _settings = settings;
        _work.Add(player => Configure(player, previous, settings));
    }

    public override void SetPaused(bool paused) => _work.Add(player =>
    {
        player.Set("pause", paused ? "yes" : "no");
        if (paused)
        {
            TrimMemory();
        }
    });

    public override string? Describe() => string.Join(' ', new[]
    {
        "time-pos", "pause", "hwdec-current", "current-vo", "current-gpu-context", "estimated-vf-fps", "container-fps",
        "frame-drop-count", "decoder-frame-drop-count", "vo-delayed-frame-count", "video-params/w", "video-params/h",
        "osd-width", "osd-height", "aid", "volume", "speed", "video-format",
    }.Select(name => $"{name}={Ask(name) ?? "-"}"));

    // gives up fast if the player is busy or gone
    private string? Ask(string property)
    {
        if (!_worker.IsAlive || _work.IsAddingCompleted)
        {
            return null;
        }

        var answer = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _work.Add(player => answer.TrySetResult(player.Get(property)));
        return answer.Task.Wait(300) ? answer.Task.Result : null;
    }

    public override void Dispose()
    {
        _work.CompleteAdding();
    }

    private void Run(nint window)
    {
        MpvPlayer? player = null;
        try
        {
            player = new MpvPlayer(
            [
                ("wid", window.ToString(CultureInfo.InvariantCulture)),
                ("vo", "gpu-next,gpu"),
                ("gpu-api", "d3d11"),
                ("hwdec", "auto-safe"),
                ("force-window", "no"),
                ("loop-file", "inf"),
                ("keep-open", "no"),
                ("background", "color"),
                ("background-color", "#000000"),
                ("target-colorspace-hint", "no"),

                // decent scaling without the heavy film filters
                ("profile", "fast"),
                ("scale", "bicubic_fast"),
                ("dscale", "bilinear"),
                ("correct-downscaling", "yes"),
            ], OnEvent);

            foreach (var action in _work.GetConsumingEnumerable())
            {
                action(player);
            }
        }
        catch (Exception e)
        {
            Log.Error("The video player stopped", e);
            _ui.Post(_ => RaiseFailed("The video player couldn't start."), null);
        }
        finally
        {
            player?.Dispose();
        }
    }

    private void OnEvent(int id, int error)
    {
        switch (id)
        {
            case MpvNative.EventPlaybackRestart when !_ready:
                _ready = true;
                _ui.Post(_ => RaiseReady(), null);
                break;

            case MpvNative.EventEndFile when error < 0:
                _ui.Post(_ => RaiseFailed($"This {(_hasSound ? "video" : "GIF")} couldn't be played ({MpvPlayer.ErrorText(error)})."), null);
                break;
        }
    }

    private void Configure(MpvPlayer player, WallpaperSettings? previous, WallpaperSettings settings)
    {
        if (previous?.Fit != settings.Fit)
        {
            player.Set("keepaspect", settings.Fit == FitMode.Stretch ? "no" : "yes");
            player.Set("panscan", settings.Fit == FitMode.Fill ? "1" : "0");
            player.Set("video-unscaled", settings.Fit == FitMode.Center ? "yes" : "no");
        }

        if (previous?.Speed != settings.Speed)
        {
            player.Set("speed", settings.Speed.ToString("0.###", CultureInfo.InvariantCulture));
        }

        if (previous?.FrameRateCap != settings.FrameRateCap)
        {
            player.Set("vf", settings.FrameRateCap > 0 ? $"fps=fps={settings.FrameRateCap}" : "");
        }

        // muted = no audio decoding at all, loops tighter too
        var silent = !_hasSound || settings.Muted || settings.Volume == 0;
        if (previous is null || silent != (previous.Muted || previous.Volume == 0))
        {
            player.Set("aid", silent ? "no" : "auto");
        }

        if (previous?.Volume != settings.Volume)
        {
            player.Set("volume", settings.Volume.ToString(CultureInfo.InvariantCulture));
        }
    }
}
