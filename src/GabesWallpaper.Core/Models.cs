using System.Text.Json.Serialization;

namespace GabesWallpaper.Core;

public enum WallpaperKind { Image, Gif, Video, Html }

public enum FitMode { Fill, Fit, Stretch, Center }

public sealed record WallpaperSettings
{
    public const double MinSpeed = 0.25;
    public const double MaxSpeed = 3.0;
    public const int MinFrameRateCap = 5;
    public const int MaxFrameRateCap = 240;

    public FitMode Fit { get; init; } = FitMode.Fill;
    public int Volume { get; init; } = 50;
    public bool Muted { get; init; } = true;
    public double Speed { get; init; } = 1.0;

    // 0 = no cap
    public int FrameRateCap { get; init; }

    public bool MouseInput { get; init; }
    public bool AllowNetwork { get; init; }

    public static WallpaperSettings ForNew(WallpaperKind kind, int defaultVolume) => new WallpaperSettings
    {
        Volume = defaultVolume,

        // pages draw at the full refresh rate otherwise, silly on a 240 Hz screen
        FrameRateCap = kind == WallpaperKind.Html ? 60 : 0,
    }.Normalized();

    public WallpaperSettings Normalized() => this with
    {
        Fit = Enum.IsDefined(Fit) ? Fit : FitMode.Fill,
        Volume = Math.Clamp(Volume, 0, 100),
        Speed = double.IsFinite(Speed) ? Math.Clamp(Speed, MinSpeed, MaxSpeed) : 1.0,
        FrameRateCap = FrameRateCap <= 0 ? 0 : Math.Clamp(FrameRateCap, MinFrameRateCap, MaxFrameRateCap),
    };
}

public sealed record WallpaperItem
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required WallpaperKind Kind { get; init; }

    public required string Directory { get; init; }

    // relative to the content folder
    public required string Entry { get; init; }

    public string? FolderId { get; init; }
    public DateTimeOffset AddedAt { get; init; }
    public long SizeBytes { get; init; }
    public int Width { get; init; }
    public int Height { get; init; }
    public double DurationSeconds { get; init; }
    public WallpaperSettings Settings { get; init; } = new();
}

public sealed record LibraryFolder
{
    public required string Id { get; init; }
    public required string Name { get; init; }
}

public sealed record LibraryData
{
    public int Version { get; init; } = 1;
    public List<LibraryFolder> Folders { get; init; } = [];
    public List<WallpaperItem> Items { get; init; } = [];
}

public sealed record AppSettings
{
    public const int MinShuffleMinutes = 1;
    public const int MaxShuffleMinutes = 24 * 60;

    public int Version { get; init; } = 1;
    public string? ActiveId { get; init; }

    public bool PauseOnFullscreen { get; init; } = true;
    public bool PauseOnMaximized { get; init; } = true;
    public bool PauseOnLock { get; init; } = true;
    public bool PauseOnDisplayOff { get; init; } = true;
    public bool PauseOnBattery { get; init; }

    public int DefaultVolume { get; init; } = 50;

    public bool ShuffleEnabled { get; init; }

    // null = whole library
    public string? ShuffleFolderId { get; init; }

    public int ShuffleMinutes { get; init; } = 30;

    public AppSettings Normalized() => this with
    {
        DefaultVolume = Math.Clamp(DefaultVolume, 0, 100),
        ShuffleMinutes = Math.Clamp(ShuffleMinutes, MinShuffleMinutes, MaxShuffleMinutes),
    };
}

public sealed record WallpaperLink
{
    public required string Name { get; init; }
    public required string Url { get; init; }
    public string Note { get; init; } = "";
}

public sealed record LinksData
{
    public int Version { get; init; } = 1;
    public List<WallpaperLink> Links { get; init; } = [];
}

// Message is shown to the user as is
public sealed class UserFacingException(string message, Exception? inner = null) : Exception(message, inner);

[JsonSourceGenerationOptions(
    WriteIndented = true,
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    UseStringEnumConverter = true,
    AllowTrailingCommas = true,
    ReadCommentHandling = System.Text.Json.JsonCommentHandling.Skip)]
[JsonSerializable(typeof(LibraryData))]
[JsonSerializable(typeof(AppSettings))]
[JsonSerializable(typeof(LinksData))]
public sealed partial class StorageJson : JsonSerializerContext;
