using System.Diagnostics;
using GabesWallpaper.Core;

namespace GabesWallpaper.Engine;

// Background process: tray, pause rules, starting and stopping the player and the window.
// Those two are separate processes so closing them actually frees the memory.
public sealed class Controller
{
    private const int MaxCrashes = 3;
    private static readonly TimeSpan CrashWindow = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan ReadyTimeout = TimeSpan.FromSeconds(45);

    private readonly MessageLoop _loop;
    private readonly AppPaths _paths = AppPaths.Default;
    private readonly LibraryService _library;
    private readonly SettingsService _settingsStore;
    private readonly SystemMonitor _monitor;
    private readonly TrayIcon _tray;
    private readonly ControlServer _server;
    private readonly List<DateTime> _crashes = [];

    private AppSettings _settings;
    private PlayerProcess? _player;
    private PlayerProcess? _incoming;
    private Process? _window;
    private bool _pausedByUser;
    private PauseReasons _paused;
    private string? _error;
    private DateTime _shownSince = DateTime.UtcNow;
    private (WallpaperItem Item, double Position)? _waitingForDesktop;
    private bool _quitting;

    private Controller(MessageLoop loop)
    {
        _loop = loop;
        _library = new LibraryService(_paths);
        _settingsStore = new SettingsService(_paths);
        _settings = _settingsStore.Load();
        _monitor = new SystemMonitor();
        _tray = new TrayIcon(_monitor, OnTray);
        _server = new ControlServer((connection, message) => _loop.Post(() => OnMessage(connection, message)));

        _monitor.Changed += UpdatePaused;
        _monitor.Tick += OnTick;
        _monitor.DisplayChanged += () => _player?.DisplayChanged();
        _monitor.ExplorerStarted += () =>
        {
            Log.Info("Explorer started.");
            _tray.Add();
        };
        _monitor.SessionEnding += () => _player?.StopAsync().Wait(1500);
    }

    public static int Run(bool openWindow)
    {
        using var mutex = new Mutex(false, AppIdentity.ControllerMutex);
        if (!TryOwn(mutex, TimeSpan.Zero))
        {
            if (openWindow)
            {
                Signal(ControlVerb.Open);
            }

            return 0;
        }

        try
        {
            Log.Start(AppPaths.Default, "controller");
            using var loop = new MessageLoop();
            var controller = new Controller(loop);
            loop.Post(() => controller.Start(openWindow));
            loop.Run();
            controller._server.Dispose();
            controller._tray.Dispose();
            controller._monitor.Dispose();
            return 0;
        }
        finally
        {
            mutex.ReleaseMutex();
        }
    }

    // used by the installer
    public static int QuitRunning()
    {
        using var mutex = new Mutex(false, AppIdentity.ControllerMutex);
        if (!TryOwn(mutex, TimeSpan.Zero))
        {
            Signal(ControlVerb.Quit);
            if (!TryOwn(mutex, TimeSpan.FromSeconds(20)))
            {
                return 1;
            }
        }

        mutex.ReleaseMutex();
        return 0;
    }

    public static void EnsureRunning()
    {
        using var mutex = new Mutex(false, AppIdentity.ControllerMutex);
        if (TryOwn(mutex, TimeSpan.Zero))
        {
            mutex.ReleaseMutex();
            Launch("--background");
        }
    }

    private static bool TryOwn(Mutex mutex, TimeSpan wait)
    {
        try
        {
            return mutex.WaitOne(wait);
        }
        catch (AbandonedMutexException)
        {
            return true;
        }
    }

    private static void Signal(ControlVerb verb)
    {
        // pass on our foreground rights or the window opens behind everything
        Native.AllowSetForegroundWindow(-1);
        Task.Run(async () =>
        {
            if (await ControlConnection.ConnectAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false) is { } connection)
            {
                connection.Send(new ControlMessage { Verb = verb });
                await connection.CloseAsync().ConfigureAwait(false);
            }
        }).Wait();
    }

    private static Process? Launch(string arguments) => Process.Start(new ProcessStartInfo(Environment.ProcessPath!, arguments)
    {
        UseShellExecute = false, WorkingDirectory = AppContext.BaseDirectory,
    });

    private void Start(bool openWindow)
    {
        Log.Info($"Started {typeof(Controller).Assembly.GetName().Version} on Windows {Environment.OSVersion.Version}.");
        _paused = PauseRules.Evaluate(_monitor.State(_pausedByUser), _settings);
        if (_library.Find(_settings.ActiveId) is { } item)
        {
            Show(item);
        }
        else if (_settings.ActiveId is not null)
        {
            SetActive(null);
        }

        Publish();
        if (openWindow)
        {
            OpenWindow();
        }
        else
        {
            Native.TrimMemory();
        }
    }

    private void OnMessage(ControlConnection connection, ControlMessage message)
    {
        if (_quitting)
        {
            return;
        }

        switch (message.Verb)
        {
            case ControlVerb.Hello:
                connection.WindowProcessId = int.TryParse(message.Id, out var processId) ? processId : -1;
                connection.Send(StateMessage());
                break;

            case ControlVerb.Open:
                OpenWindow();
                break;

            case ControlVerb.Quit:
                _ = QuitAsync();
                break;

            case ControlVerb.Apply:
                if (_library.Find(message.Id) is { } item)
                {
                    _crashes.Clear();
                    SetActive(item.Id);
                    Show(item);
                }

                break;

            case ControlVerb.ItemChanged when message.Id == _settings.ActiveId && _library.Find(message.Id) is { } changed:
                (_incoming ?? _player)?.Apply(changed);
                Publish();
                break;

            case ControlVerb.ItemRemoved:
                _ = RemoveAsync(connection, message.Id);
                break;

            case ControlVerb.SettingsChanged:
                _settings = _settingsStore.Load();
                UpdatePaused();
                Publish();
                break;

            case ControlVerb.SetPaused:
                _pausedByUser = message.Flag;
                UpdatePaused();
                break;

            case ControlVerb.Next:
                Next();
                break;

            case ControlVerb.TurnOff:
                _ = TurnOffAsync();
                break;
        }
    }

    private void OnTray(TrayCommand command)
    {
        switch (command)
        {
            case TrayCommand.Open:
                OpenWindow();
                break;
            case TrayCommand.Pause:
                _pausedByUser = !_pausedByUser;
                UpdatePaused();
                break;
            case TrayCommand.Mute when Current is { } item:
                var saved = _library.SaveSettings(item.Id, item.Settings with { Muted = !item.Settings.Muted });
                (_incoming ?? _player)?.Apply(saved);
                _server.Broadcast(new ControlMessage { Verb = ControlVerb.ItemChanged, Id = saved.Id });
                Publish();
                break;
            case TrayCommand.Next:
                Next();
                break;
            case TrayCommand.Quit:
                _ = QuitAsync();
                break;
        }
    }

    private WallpaperItem? Current => (_incoming ?? _player)?.Item ?? _waitingForDesktop?.Item;

    private void Show(WallpaperItem item, double position = 0)
    {
        _waitingForDesktop = null;
        _error = null;
        if (!File.Exists(_paths.EntryFile(item)))
        {
            ReportFailure("This wallpaper's file is missing from the library.");
            return;
        }

        if (_incoming is { } abandoned)
        {
            _incoming = null;
            _ = abandoned.StopAsync();
        }

        var player = new PlayerProcess(item, _loop);
        player.MessageReceived += OnPlayerMessage;
        player.Exited += OnPlayerExited;
        _incoming = player;
        player.Load(_paths, _paused != PauseReasons.None, position);
        _shownSince = DateTime.UtcNow;
        Publish();
    }

    private void OnPlayerMessage(PlayerProcess player, PlayerMessage message)
    {
        if (player != _incoming && player != _player)
        {
            return;
        }

        switch (message.Verb)
        {
            case PlayerVerb.Ready:
                player.IsReady = true;
                if (player == _incoming)
                {
                    // new one has faded in on top, drop the old one
                    var old = _player;
                    _player = player;
                    _incoming = null;
                    _ = old?.StopAsync();
                    Publish();
                }

                break;

            case PlayerVerb.HostLost:
                Forget(player);
                _ = player.StopAsync();
                WaitForDesktop(player.Item, message.Position);
                break;

            case PlayerVerb.Failed:
                Forget(player);
                _ = player.StopAsync();
                ReportFailure(message.Text ?? "This wallpaper couldn't be shown.");
                break;
        }
    }

    private void OnPlayerExited(PlayerProcess player, bool asked)
    {
        if (asked || (player != _incoming && player != _player))
        {
            return;
        }

        Log.Error("The player stopped unexpectedly.");
        Forget(player);
        Desktop.RestoreWallpaper();

        if (Desktop.Prepare() is null)
        {
            WaitForDesktop(player.Item, 0);
            return;
        }

        _crashes.RemoveAll(time => DateTime.UtcNow - time > CrashWindow);
        _crashes.Add(DateTime.UtcNow);
        if (_crashes.Count >= MaxCrashes)
        {
            ReportFailure("This wallpaper keeps crashing, so it was stopped.");
        }
        else if (_library.Find(player.Item.Id) is { } item)
        {
            Show(item);
        }
    }

    private void Forget(PlayerProcess player)
    {
        if (player == _incoming)
        {
            _incoming = null;
        }

        if (player == _player)
        {
            _player = null;
        }
    }

    // Explorer's gone, OnTick retries until the desktop is back
    private void WaitForDesktop(WallpaperItem item, double position)
    {
        if (_incoming is null)
        {
            Log.Info("Waiting for the desktop to come back.");
            _waitingForDesktop = (item, position);
            Publish();
        }
    }

    private void ReportFailure(string text)
    {
        _error = text;
        Log.Error(text);
        if (_player is { } still)
        {
            // the old one is still up, stick with it
            SetActive(still.Item.Id);
        }

        if (!_server.Windows.Any())
        {
            _tray.Notify("Wallpaper problem", text);
        }

        Publish();
    }

    private void OnTick()
    {
        if (_waitingForDesktop is { } waiting && Desktop.Prepare() is not null)
        {
            Log.Info("The desktop is back.");
            Show(_library.Find(waiting.Item.Id) ?? waiting.Item, waiting.Position);
        }

        if (_incoming is { } incoming && Environment.TickCount64 - incoming.StartedAt > ReadyTimeout.TotalMilliseconds)
        {
            Forget(incoming);
            _ = incoming.StopAsync();
            ReportFailure("This wallpaper took too long to open.");
        }

        if (_settings.ShuffleEnabled && _paused == PauseReasons.None && _incoming is null
            && DateTime.UtcNow - _shownSince >= TimeSpan.FromMinutes(_settings.ShuffleMinutes))
        {
            _shownSince = DateTime.UtcNow;
            Next();
        }
    }

    private void Next()
    {
        if (Rotation.Next(_library.Load(), _settings, Random.Shared) is { } next && next.Id != Current?.Id)
        {
            SetActive(next.Id);
            Show(next);
        }
    }

    private void UpdatePaused()
    {
        var reasons = PauseRules.Evaluate(_monitor.State(_pausedByUser), _settings);
        if (reasons == _paused)
        {
            return;
        }

        var changed = (reasons == PauseReasons.None) != (_paused == PauseReasons.None);
        _paused = reasons;
        if (changed)
        {
            Log.Info(PauseRules.Describe(reasons));
            _player?.SetPaused(reasons != PauseReasons.None);
            _incoming?.SetPaused(reasons != PauseReasons.None);
        }

        Publish();
    }

    private void SetActive(string? id) => _settings = _settingsStore.Update(s => s with { ActiveId = id });

    private ControlMessage StateMessage() => new()
    {
        Verb = ControlVerb.State,
        State = new ControllerState { ActiveId = _settings.ActiveId, Paused = _paused, Error = _error },
    };

    private void Publish()
    {
        _server.Broadcast(StateMessage());
        var item = Current;
        var library = _library.Load();
        _tray.Update(new TrayState(
            item is null ? "Gabe's Wallpaper" : $"{item.Name}\n{PauseRules.Describe(_paused)}",
            HasWallpaper: item is not null,
            PausedByUser: _pausedByUser,
            CanMute: item is { Kind: WallpaperKind.Video or WallpaperKind.Html },
            Muted: item?.Settings.Muted ?? false,
            CanGoNext: Rotation.Scope(library, _settings).Any(i => i.Id != item?.Id)));
    }

    private void OpenWindow()
    {
        var open = _server.Windows.FirstOrDefault();
        if (open is not null)
        {
            Native.AllowSetForegroundWindow(open.WindowProcessId);
            open.Send(new ControlMessage { Verb = ControlVerb.Activate });
        }
        else if (_window is null || _window.HasExited)
        {
            _window?.Dispose();
            _window = Launch("--ui");
        }
    }

    private async Task TurnOffAsync()
    {
        SetActive(null);
        _error = null;
        _waitingForDesktop = null;
        var players = new[] { _incoming, _player };
        _incoming = _player = null;
        Publish();
        await Task.WhenAll(players.Select(p => p?.StopAsync() ?? Task.CompletedTask));
    }

    private async Task RemoveAsync(ControlConnection connection, string? id)
    {
        if (id is not null && (id == _settings.ActiveId || id == _player?.Item.Id))
        {
            await TurnOffAsync();
        }

        // the window waits for this before deleting files
        connection.Send(new ControlMessage { Verb = ControlVerb.Ok, Id = id });
        Publish();
    }

    private async Task QuitAsync()
    {
        if (_quitting)
        {
            return;
        }

        _quitting = true;
        Log.Info("Quitting.");
        _server.Broadcast(new ControlMessage { Verb = ControlVerb.Close });
        await Task.WhenAll(new[] { _incoming, _player }.Select(p => p?.StopAsync() ?? Task.CompletedTask));
        if (_window is { HasExited: false } window)
        {
            using var timeout = new CancellationTokenSource(5000);
            try
            {
                await window.WaitForExitAsync(timeout.Token);
            }
            catch (OperationCanceledException)
            {
                Log.Error("The window didn't close in time and was ended.");
                window.Kill();
            }
        }

        MessageLoop.Quit();
    }
}
