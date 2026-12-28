using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using GabesWallpaper.Core;

namespace GabesWallpaper.Engine;

internal static unsafe partial class MpvNative
{
    private const string Library = "libmpv-2.dll";

    public const int EventNone = 0;
    public const int EventShutdown = 1;
    public const int EventLogMessage = 2;
    public const int EventEndFile = 7;
    public const int EventFileLoaded = 8;
    public const int EventPlaybackRestart = 21;

    public const int EndFileError = 4;

    public const int RenderParamInvalid = 0;
    public const int RenderParamApiType = 1;
    public const int RenderParamSwSize = 17;
    public const int RenderParamSwFormat = 18;
    public const int RenderParamSwStride = 19;
    public const int RenderParamSwPointer = 20;
    public const ulong RenderUpdateFrame = 1;

    [StructLayout(LayoutKind.Sequential)]
    public struct Event
    {
        public int Id;
        public int Error;
        public ulong ReplyUserData;
        public void* Data;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct EndFile
    {
        public int Reason;
        public int Error;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct LogMessage
    {
        public byte* Prefix;
        public byte* Level;
        public byte* Text;
        public int LogLevel;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct RenderParam
    {
        public int Type;
        public void* Data;
    }

    [LibraryImport(Library)] public static partial nint mpv_create();
    [LibraryImport(Library)] public static partial int mpv_initialize(nint handle);
    [LibraryImport(Library)] public static partial void mpv_terminate_destroy(nint handle);
    [LibraryImport(Library)] public static partial void mpv_free(void* data);
    [LibraryImport(Library)] public static partial byte* mpv_error_string(int error);
    [LibraryImport(Library)] public static partial Event* mpv_wait_event(nint handle, double timeout);

    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)]
    public static partial int mpv_set_option_string(nint handle, string name, string value);

    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)]
    public static partial int mpv_set_property_string(nint handle, string name, string value);

    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)]
    public static partial byte* mpv_get_property_string(nint handle, string name);

    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)]
    public static partial int mpv_request_log_messages(nint handle, string level);

    [LibraryImport(Library)] public static partial int mpv_command(nint handle, byte** args);

    [LibraryImport(Library)] public static partial int mpv_render_context_create(out nint context, nint handle, RenderParam* parameters);
    [LibraryImport(Library)] public static partial void mpv_render_context_free(nint context);
    [LibraryImport(Library)] public static partial ulong mpv_render_context_update(nint context);
    [LibraryImport(Library)] public static partial int mpv_render_context_render(nint context, RenderParam* parameters);

    [LibraryImport(Library)]
    public static partial void mpv_render_context_set_update_callback(nint context, delegate* unmanaged<nint, void> callback, nint data);
}

internal sealed unsafe class MpvPlayer : IDisposable
{
    private readonly Thread _events;
    private readonly Action<int, int>? _onEvent;
    private nint _handle;
    private volatile bool _disposed;

    // onEvent comes in on a background thread
    public MpvPlayer(IEnumerable<(string Name, string Value)> options, Action<int, int>? onEvent = null)
    {
        _onEvent = onEvent;
        _handle = MpvNative.mpv_create();
        if (_handle == 0)
        {
            throw new InvalidOperationException("libmpv couldn't start.");
        }

        foreach (var (name, value) in BaseOptions.Concat(options))
        {
            var error = MpvNative.mpv_set_option_string(_handle, name, value);
            if (error < 0)
            {
                Log.Error($"mpv option {name}={value}: {ErrorText(error)}");
            }
        }

        Check(MpvNative.mpv_initialize(_handle));
        MpvNative.mpv_request_log_messages(_handle, "error");
        _events = new Thread(EventLoop) { IsBackground = true, Name = "mpv events" };
        _events.Start();
    }

    // These files come off the internet: no scripts, configs, network or references to other files.
    private static readonly (string, string)[] BaseOptions =
    [
        ("config", "no"),
        ("load-scripts", "no"),
        ("ytdl", "no"),
        ("osc", "no"),
        ("osd-level", "0"),
        ("terminal", "no"),
        ("input-default-bindings", "no"),
        ("input-builtin-bindings", "no"),
        ("input-vo-keyboard", "no"),
        ("input-cursor", "no"),
        ("input-media-keys", "no"),
        ("media-controls", "no"),
        ("stop-screensaver", "no"),
        ("load-unsafe-playlists", "no"),
        ("access-references", "no"),
        ("autoload-files", "no"),
        ("autocreate-playlist", "no"),
        ("ordered-chapters", "no"),
        ("demuxer-lavf-o", "protocol_whitelist=[file,crypto,data]"),
        ("sub", "no"),
        ("audio-display", "no"),
        ("save-position-on-quit", "no"),
        ("resume-playback", "no"),
        ("audio-client-name", "Gabe's Wallpaper"),
        ("idle", "yes"),
    ];

    public nint Handle => _handle;

    public void Load(string path, double start = 0)
    {
        // an absolute path is always a file, saves escaping a file:// url
        Set("start", start > 0 ? start.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) : "none");
        Command("loadfile", path, "replace");
    }

    public void Set(string property, string value)
    {
        var error = MpvNative.mpv_set_property_string(_handle, property, value);
        if (error < 0)
        {
            Log.Error($"mpv {property}={value}: {ErrorText(error)}");
        }
    }

    public bool TrySet(string property, string value) => MpvNative.mpv_set_property_string(_handle, property, value) >= 0;

    public string? Get(string property)
    {
        var value = MpvNative.mpv_get_property_string(_handle, property);
        if (value == null)
        {
            return null;
        }

        var text = Marshal.PtrToStringUTF8((nint)value);
        MpvNative.mpv_free(value);
        return text;
    }

    public double GetNumber(string property) =>
        double.TryParse(Get(property), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var value) ? value : 0;

    public bool Command(params ReadOnlySpan<string> args)
    {
        var pointers = stackalloc byte*[args.Length + 1];
        for (var i = 0; i < args.Length; i++)
        {
            pointers[i] = Utf8StringMarshaller.ConvertToUnmanaged(args[i]);
        }

        pointers[args.Length] = null;
        var error = MpvNative.mpv_command(_handle, pointers);
        for (var i = 0; i < args.Length; i++)
        {
            Utf8StringMarshaller.Free(pointers[i]);
        }

        if (error < 0)
        {
            Log.Error($"mpv {args[0]}: {ErrorText(error)}");
        }

        return error >= 0;
    }

    public static string ErrorText(int error) => Marshal.PtrToStringUTF8((nint)MpvNative.mpv_error_string(error)) ?? $"error {error}";

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Command("quit");
        _events.Join(3000);
        MpvNative.mpv_terminate_destroy(_handle);
        _handle = 0;
    }

    private static void Check(int error)
    {
        if (error < 0)
        {
            throw new InvalidOperationException($"libmpv: {ErrorText(error)}");
        }
    }

    private void EventLoop()
    {
        while (true)
        {
            var e = MpvNative.mpv_wait_event(_handle, -1);
            switch (e->Id)
            {
                case MpvNative.EventNone:
                    continue;
                case MpvNative.EventShutdown:
                    return;
                case MpvNative.EventLogMessage:
                    var message = (MpvNative.LogMessage*)e->Data;
                    Log.Error($"mpv [{Marshal.PtrToStringUTF8((nint)message->Prefix)}] {Marshal.PtrToStringUTF8((nint)message->Text)?.TrimEnd()}");
                    continue;
            }

            if (_disposed || _onEvent is null)
            {
                continue;
            }

            try
            {
                var error = e->Id == MpvNative.EventEndFile && ((MpvNative.EndFile*)e->Data)->Reason == MpvNative.EndFileError
                    ? ((MpvNative.EndFile*)e->Data)->Error
                    : e->Error;
                _onEvent(e->Id, error);
            }
            catch (Exception exception)
            {
                Log.Error("mpv event handler failed", exception);
            }
        }
    }
}
