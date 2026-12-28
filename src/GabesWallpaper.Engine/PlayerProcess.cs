using System.Diagnostics;
using GabesWallpaper.Core;

namespace GabesWallpaper.Engine;

internal sealed class PlayerProcess
{
    private readonly Process _process;
    private volatile bool _stopping;

    public PlayerProcess(WallpaperItem item, SynchronizationContext ui)
    {
        Item = item;
        StartedAt = Environment.TickCount64;
        _process = new Process
        {
            StartInfo = new ProcessStartInfo(Environment.ProcessPath!, "--player")
            {
                UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true, CreateNoWindow = true,
                WorkingDirectory = AppContext.BaseDirectory,
            },
            EnableRaisingEvents = true,
        };
        _process.OutputDataReceived += (_, e) =>
        {
            if (e.Data is not null && MessageJson.ReadPlayer(e.Data) is { } message)
            {
                ui.Post(_ => MessageReceived?.Invoke(this, message), null);
            }
        };
        _process.Exited += (_, _) => ui.Post(_ => Exited?.Invoke(this, _stopping), null);
        _process.Start();
        _process.BeginOutputReadLine();
    }

    public WallpaperItem Item { get; private set; }
    public long StartedAt { get; }
    public bool IsReady { get; set; }
    public bool HasExited => _process.HasExited;

    public event Action<PlayerProcess, PlayerMessage>? MessageReceived;

    // true = we asked it to
    public event Action<PlayerProcess, bool>? Exited;

    public void Load(AppPaths paths, bool paused, double position) => Send(new PlayerMessage
    {
        Verb = PlayerVerb.Load,
        Id = Item.Id,
        Kind = Item.Kind,
        Content = paths.ContentDirectory(Item),
        Entry = Item.Entry,
        Settings = Item.Settings,
        Paused = paused,
        Position = position,
    });

    public void Apply(WallpaperItem item)
    {
        Item = item;
        Send(new PlayerMessage { Verb = PlayerVerb.Settings, Settings = item.Settings });
    }

    public void SetPaused(bool paused) => Send(new PlayerMessage { Verb = paused ? PlayerVerb.Pause : PlayerVerb.Resume });

    public void DisplayChanged() => Send(new PlayerMessage { Verb = PlayerVerb.DisplayChanged });

    public async Task StopAsync()
    {
        _stopping = true;
        Send(new PlayerMessage { Verb = PlayerVerb.Quit });
        using var timeout = new CancellationTokenSource(2500);
        try
        {
            await _process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            Log.Error("The player didn't close in time and was ended.");
            try
            {
                _process.Kill(entireProcessTree: true);
            }
            catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception)
            {
            }
        }
    }

    private void Send(PlayerMessage message)
    {
        try
        {
            _process.StandardInput.WriteLine(MessageJson.Write(message));
            _process.StandardInput.Flush();
        }
        catch (Exception e) when (e is IOException or InvalidOperationException)
        {
            // it's gone, Exited handles that
        }
    }
}
