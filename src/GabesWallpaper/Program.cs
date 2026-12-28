using GabesWallpaper.Engine;

namespace GabesWallpaper;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args) => args switch
    {
        ["--player", ..] => PlayerHost.Run(),
        ["--ui", ..] => App.RunWindow(),
        ["--quit", ..] => Controller.QuitRunning(),
        ["--background", ..] => Controller.Run(openWindow: false),
        _ => Controller.Run(openWindow: true),
    };
}
