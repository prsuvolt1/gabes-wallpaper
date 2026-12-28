using System.Collections.Concurrent;
using System.ComponentModel;
using System.Runtime.InteropServices;
using GabesWallpaper.Core;
using static GabesWallpaper.Engine.Native;

namespace GabesWallpaper.Engine;

internal abstract unsafe class NativeWindow : IDisposable
{
    private const string ClassName = "GabesWallpaperWindow";
    private static readonly ConcurrentDictionary<nint, NativeWindow> Windows = new();
    private static bool _registered;

    public nint Handle { get; private set; }

    protected void Create(string title, uint exStyle, uint style, int x, int y, int width, int height, nint parent)
    {
        if (!_registered)
        {
            fixed (char* name = ClassName)
            {
                var windowClass = new WNDCLASSEXW
                {
                    Size = (uint)sizeof(WNDCLASSEXW),
                    WndProc = &WndProc,
                    Instance = GetModuleHandle(0),
                    ClassName = name,
                };
                if (RegisterClassEx(windowClass) == 0)
                {
                    throw new Win32Exception();
                }
            }

            _registered = true;
        }

        Handle = CreateWindowEx(exStyle, ClassName, title, style, x, y, width, height, parent, 0, GetModuleHandle(0), 0);
        if (Handle == 0)
        {
            throw new Win32Exception();
        }

        Windows[Handle] = this;
    }

    // null = leave it to DefWindowProc
    protected abstract nint? OnMessage(uint message, nuint wParam, nint lParam);

    public virtual void Dispose()
    {
        if (Handle != 0)
        {
            DestroyWindow(Handle);
        }
    }

    [UnmanagedCallersOnly]
    private static nint WndProc(nint hwnd, uint message, nuint wParam, nint lParam)
    {
        try
        {
            if (Windows.TryGetValue(hwnd, out var window))
            {
                var result = window.OnMessage(message, wParam, lParam);
                if (message == WM_DESTROY)
                {
                    Windows.TryRemove(hwnd, out _);
                    window.Handle = 0;
                }

                if (result is { } value)
                {
                    return value;
                }
            }
        }
        catch (Exception e)
        {
            // can't let an exception cross into native code
            Log.Error($"Window message 0x{message:X4} failed", e);
        }

        return DefWindowProc(hwnd, message, wParam, lParam);
    }
}

// message loop plus a SynchronizationContext so awaits come back to this thread
internal sealed class MessageLoop : SynchronizationContext, IDisposable
{
    private const uint RunQueued = WM_APP + 1;
    private readonly ConcurrentQueue<(SendOrPostCallback Callback, object? State)> _queue = new();
    private readonly Pump _pump;
    private readonly int _threadId = Environment.CurrentManagedThreadId;

    public MessageLoop()
    {
        _pump = new Pump(this);
        SetSynchronizationContext(this);
    }

    public void Run()
    {
        while (GetMessage(out var message, 0, 0, 0) > 0)
        {
            TranslateMessage(message);
            DispatchMessage(message);
        }
    }

    public static void Quit() => PostQuitMessage(0);

    public void Post(Action action) => Post(static state => ((Action)state!)(), action);

    public override void Post(SendOrPostCallback d, object? state)
    {
        _queue.Enqueue((d, state));
        PostMessage(_pump.Handle, RunQueued, 0, 0);
    }

    public override void Send(SendOrPostCallback d, object? state)
    {
        if (Environment.CurrentManagedThreadId == _threadId)
        {
            d(state);
            return;
        }

        using var done = new ManualResetEventSlim();
        Post(_ =>
        {
            try
            {
                d(state);
            }
            finally
            {
                done.Set();
            }
        }, null);
        done.Wait();
    }

    public void Dispose() => _pump.Dispose();

    private void Drain()
    {
        while (_queue.TryDequeue(out var item))
        {
            try
            {
                item.Callback(item.State);
            }
            catch (Exception e)
            {
                Log.Error("Queued work failed", e);
            }
        }
    }

    private sealed class Pump : NativeWindow
    {
        private readonly MessageLoop _owner;

        public Pump(MessageLoop owner)
        {
            _owner = owner;
            Create("Gabe's Wallpaper queue", 0, 0, 0, 0, 0, 0, parent: -3 /* HWND_MESSAGE */);
        }

        protected override nint? OnMessage(uint message, nuint wParam, nint lParam)
        {
            if (message != RunQueued)
            {
                return null;
            }

            _owner.Drain();
            return 0;
        }
    }
}
