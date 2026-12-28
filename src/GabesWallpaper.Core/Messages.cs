using System.Text.Json;
using System.Text.Json.Serialization;

namespace GabesWallpaper.Core;

// controller <-> window, one JSON object per line
public enum ControlVerb
{
    // to the controller
    Open, Quit, Hello, Apply, ItemChanged, ItemRemoved, SettingsChanged, SetPaused, Next, TurnOff,

    // from the controller
    State, Activate, Close, Ok,
}

public sealed record ControlMessage
{
    public required ControlVerb Verb { get; init; }
    public string? Id { get; init; }
    public bool Flag { get; init; }
    public ControllerState? State { get; init; }
}

public sealed record ControllerState
{
    public string? ActiveId { get; init; }
    public PauseReasons Paused { get; init; }

    public string? Error { get; init; }
}

// controller <-> player
public enum PlayerVerb
{
    // to the player
    Load, Settings, Pause, Resume, DisplayChanged, Quit,

    // from the player
    Ready, HostLost, Failed, Stats,
}

public sealed record PlayerMessage
{
    public required PlayerVerb Verb { get; init; }
    public WallpaperKind Kind { get; init; }
    public string? Id { get; init; }

    public string? Content { get; init; }

    public string? Entry { get; init; }

    public WallpaperSettings? Settings { get; init; }
    public bool Paused { get; init; }

    // seconds, so a video can carry on after Explorer restarts
    public double Position { get; init; }

    public string? Text { get; init; }
}

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    UseStringEnumConverter = true,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(ControlMessage))]
[JsonSerializable(typeof(PlayerMessage))]
public sealed partial class MessageJson : JsonSerializerContext
{
    public static string Write(ControlMessage message) => JsonSerializer.Serialize(message, Default.ControlMessage);

    public static string Write(PlayerMessage message) => JsonSerializer.Serialize(message, Default.PlayerMessage);

    public static ControlMessage? ReadControl(string line) => Read(line, Default.ControlMessage);

    public static PlayerMessage? ReadPlayer(string line) => Read(line, Default.PlayerMessage);

    private static T? Read<T>(string line, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> type) where T : class
    {
        try
        {
            return JsonSerializer.Deserialize(line, type);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
