using GabesWallpaper.Core;
using GabesWallpaper.Engine;

namespace GabesWallpaper;

public sealed class ControllerLink
{
    private readonly Dictionary<string, TaskCompletionSource> _removals = [];
    private ControlConnection? _connection;

    public event Action<ControllerState>? StateChanged;
    public event Action<string>? ItemChanged;
    public event Action? Activated;
    public event Action? CloseRequested;

    // call on the UI thread, events come back on it
    public async void Start()
    {
        var ui = SynchronizationContext.Current!;
        while (true)
        {
            if (await ControlConnection.ConnectAsync(TimeSpan.FromSeconds(2)) is not { } connection)
            {
                Controller.EnsureRunning();
                await Task.Delay(500);
                continue;
            }

            _connection = connection;
            connection.Send(new ControlMessage { Verb = ControlVerb.Hello, Id = Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture) });
            await connection.ReadAsync(message => ui.Post(_ => OnMessage(message), null));
            _connection = null;
            connection.Dispose();
            foreach (var waiting in _removals.Values)
            {
                waiting.TrySetResult();
            }

            await Task.Delay(300);
        }
    }

    public void Send(ControlVerb verb, string? id = null, bool flag = false) =>
        _connection?.Send(new ControlMessage { Verb = verb, Id = id, Flag = flag });

    // get the wallpaper off screen so its files can be deleted
    public async Task ReleaseAsync(string id)
    {
        if (_connection is null)
        {
            return;
        }

        var released = _removals[id] = new TaskCompletionSource();
        Send(ControlVerb.ItemRemoved, id);
        await Task.WhenAny(released.Task, Task.Delay(5000));
        _removals.Remove(id);
    }

    private void OnMessage(ControlMessage message)
    {
        switch (message.Verb)
        {
            case ControlVerb.State when message.State is { } state:
                StateChanged?.Invoke(state);
                break;
            case ControlVerb.ItemChanged when message.Id is { } id:
                ItemChanged?.Invoke(id);
                break;
            case ControlVerb.Ok when message.Id is { } id && _removals.TryGetValue(id, out var waiting):
                waiting.TrySetResult();
                break;
            case ControlVerb.Activate:
                Activated?.Invoke();
                break;
            case ControlVerb.Close:
                CloseRequested?.Invoke();
                break;
        }
    }
}
