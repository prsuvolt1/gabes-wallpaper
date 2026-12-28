using System.Runtime.InteropServices;
using GabesWallpaper.Core;

namespace GabesWallpaper.Engine;

// decodes into memory instead of a window, for thumbnails and hover previews
internal sealed unsafe class SoftwareVideo : IDisposable
{
    private readonly MpvPlayer _player;
    private readonly AutoResetEvent _wake = new(false);
    private readonly GCHandle _self;
    private nint _context;

    public SoftwareVideo(string hardwareDecoding, Action<int, int>? onEvent, params ReadOnlySpan<(string, string)> options)
    {
        _player = new MpvPlayer(
        [
            ("vo", "libmpv"),
            ("hwdec", hardwareDecoding),
            ("aid", "no"),
            ("sws-fast", "yes"),
            .. options,
        ], onEvent);

        _self = GCHandle.Alloc(this);
        fixed (byte* type = "sw\0"u8)
        {
            var parameters = stackalloc MpvNative.RenderParam[2];
            parameters[0] = new() { Type = MpvNative.RenderParamApiType, Data = type };
            parameters[1] = default;
            var error = MpvNative.mpv_render_context_create(out _context, _player.Handle, parameters);
            if (error < 0)
            {
                _player.Dispose();
                _self.Free();
                throw new InvalidOperationException($"libmpv renderer: {MpvPlayer.ErrorText(error)}");
            }
        }

        MpvNative.mpv_render_context_set_update_callback(_context, &OnUpdate, GCHandle.ToIntPtr(_self));
    }

    public MpvPlayer Player => _player;

    public bool WaitForFrame(TimeSpan timeout)
    {
        var end = Environment.TickCount64 + (long)timeout.TotalMilliseconds;
        while (true)
        {
            if ((MpvNative.mpv_render_context_update(_context) & MpvNative.RenderUpdateFrame) != 0)
            {
                return true;
            }

            var left = end - Environment.TickCount64;
            if (left <= 0 || !_wake.WaitOne((int)Math.Min(left, 100)) && end <= Environment.TickCount64)
            {
                return false;
            }
        }
    }

    // BGR0
    public bool Render(void* pixels, int width, int height, int stride)
    {
        const int blockForTargetTime = 12;
        var size = stackalloc int[2] { width, height };
        var rowBytes = (nuint)stride;
        var block = 0;
        fixed (byte* format = "bgr0\0"u8)
        {
            var parameters = stackalloc MpvNative.RenderParam[6];
            parameters[0] = new() { Type = MpvNative.RenderParamSwSize, Data = size };
            parameters[1] = new() { Type = MpvNative.RenderParamSwFormat, Data = format };
            parameters[2] = new() { Type = MpvNative.RenderParamSwStride, Data = &rowBytes };
            parameters[3] = new() { Type = MpvNative.RenderParamSwPointer, Data = pixels };
            parameters[4] = new() { Type = blockForTargetTime, Data = &block };
            parameters[5] = default;
            return MpvNative.mpv_render_context_render(_context, parameters) >= 0;
        }
    }

    public void Dispose()
    {
        if (_context != 0)
        {
            // renderer has to go before the player
            MpvNative.mpv_render_context_set_update_callback(_context, null, 0);
            MpvNative.mpv_render_context_free(_context);
            _context = 0;
            _player.Dispose();
            _self.Free();
        }
    }

    [UnmanagedCallersOnly]
    private static void OnUpdate(nint data)
    {
        if (GCHandle.FromIntPtr(data).Target is SoftwareVideo video)
        {
            video._wake.Set();
        }
    }
}

public sealed unsafe class HoverPreview : IDisposable
{
    private readonly Thread _thread;
    private readonly nint _buffer;
    private volatile bool _stop;

    // onFrame is called on a background thread and the buffer is only good during the call
    public HoverPreview(string path, int width, int height, Action<nint, int> onFrame)
    {
        var stride = (width * 4 + 63) & ~63;
        _buffer = (nint)NativeMemory.AlignedAlloc((nuint)(stride * height), 64);
        _thread = new Thread(() => Run(path, width, height, stride, onFrame)) { IsBackground = true, Name = "hover preview" };
        _thread.Start();
    }

    // doesn't wait for the thread
    public void Dispose() => _stop = true;

    private void Run(string path, int width, int height, int stride, Action<nint, int> onFrame)
    {
        try
        {
            using var video = new SoftwareVideo("auto-copy-safe", null, ("loop-file", "inf"), ("panscan", "1"));
            video.Player.Load(path);
            var lastFrame = 0L;
            while (!_stop)
            {
                if (!video.WaitForFrame(TimeSpan.FromMilliseconds(250)) || _stop)
                {
                    continue;
                }

                // 30 fps is plenty, but mpv needs every frame taken
                if (video.Render((void*)_buffer, width, height, stride) && Environment.TickCount64 - lastFrame >= 30)
                {
                    lastFrame = Environment.TickCount64;
                    onFrame(_buffer, stride);
                }
            }
        }
        catch (Exception e)
        {
            Log.Error("The hover preview failed", e);
        }
        finally
        {
            NativeMemory.AlignedFree((void*)_buffer);
        }
    }
}
