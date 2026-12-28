using GabesWallpaper.Core;

namespace GabesWallpaper.Engine;

// Shows one wallpaper. Commands on stdin, events on stdout.
// If the controller dies stdin closes and we clean up.
public static class PlayerHost
{
    public static int Run()
    {
        Log.Start(AppPaths.Default, "player");
        using var loop = new MessageLoop();
        var session = new Session(loop);

        var reader = new Thread(() =>
        {
            using var input = new StreamReader(Console.OpenStandardInput());
            while (input.ReadLine() is { } line)
            {
                if (MessageJson.ReadPlayer(line) is { } message)
                {
                    loop.Post(() => session.Handle(message));
                }
            }

            loop.Post(session.Stop);

            // window thread might be stuck, get rid of the wallpaper anyway
            Thread.Sleep(3000);
            Environment.Exit(1);
        }) { IsBackground = true, Name = "commands" };
        reader.Start();

        loop.Run();
        return 0;
    }

    private sealed class Session(MessageLoop loop)
    {
        private readonly StreamWriter _output = new(Console.OpenStandardOutput()) { AutoFlush = true };
        private WallpaperWindow? _window;
        private Surface? _surface;
        private bool _paused;
        private bool _stopped;

        public void Handle(PlayerMessage message)
        {
            switch (message.Verb)
            {
                case PlayerVerb.Load:
                    Load(message);
                    break;
                case PlayerVerb.Settings when message.Settings is { } settings:
                    _surface?.Apply(settings);
                    break;
                case PlayerVerb.Pause:
                    SetPaused(true);
                    break;
                case PlayerVerb.Resume:
                    SetPaused(false);
                    break;
                case PlayerVerb.DisplayChanged:
                    _window?.Place();
                    break;
                case PlayerVerb.Stats:
                    Send(new PlayerMessage { Verb = PlayerVerb.Stats, Text = _surface?.Describe() ?? "" });
                    break;
                case PlayerVerb.Quit:
                    Stop();
                    break;
            }
        }

        public void Stop()
        {
            if (_stopped)
            {
                return;
            }

            _stopped = true;
            _window?.Close();
            Desktop.RestoreWallpaper();
            _surface?.Dispose();
            _output.Dispose();
            MessageLoop.Quit();
        }

        private void Load(PlayerMessage request)
        {
            if (_window is not null || request.Content is null || request.Entry is null || request.Settings is null)
            {
                return;
            }

            if (Desktop.Prepare() is not { } layout)
            {
                Send(new PlayerMessage { Verb = PlayerVerb.HostLost, Position = request.Position });
                return;
            }

            Log.Info($"Showing {request.Kind} on a {layout.Kind} desktop.");
            _paused = request.Paused;
            _window = new WallpaperWindow(layout);
            _window.HostLost += () => Send(new PlayerMessage { Verb = PlayerVerb.HostLost, Position = _surface?.Position ?? 0 });
            _window.FadedIn += () => Send(new PlayerMessage { Verb = PlayerVerb.Ready });

            _surface = request.Kind switch
            {
                WallpaperKind.Image => new ImageSurface(_window),
                WallpaperKind.Html => new WebSurface(_window),
                _ => new VideoSurface(_window, request.Kind),
            };
            _surface.Ready += _window.FadeIn;
            _surface.Failed += text => Send(new PlayerMessage { Verb = PlayerVerb.Failed, Text = text });
            try
            {
                _surface.Load(request);
            }
            catch (Exception e)
            {
                Log.Error("The wallpaper couldn't be loaded", e);
                Send(new PlayerMessage { Verb = PlayerVerb.Failed, Text = "This wallpaper couldn't be loaded." });
            }
        }

        private void SetPaused(bool paused)
        {
            if (paused != _paused)
            {
                _paused = paused;
                _surface?.SetPaused(paused);
            }
        }

        private void Send(PlayerMessage message)
        {
            try
            {
                _output.WriteLine(MessageJson.Write(message));
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException)
            {
                loop.Post(Stop);
            }
        }
    }
}
