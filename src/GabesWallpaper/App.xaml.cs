using System.Windows;
using System.Windows.Threading;
using GabesWallpaper.Core;

namespace GabesWallpaper;

public partial class App : Application
{
    public static int RunWindow()
    {
        Log.Start(AppPaths.Default, "window");
        var app = new App();
        app.InitializeComponent();
        app.DispatcherUnhandledException += OnUnhandled;
        return app.Run(new MainWindow());
    }

    private static void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Log.Error("Unhandled error in the window", e.Exception);
        MessageBox.Show(
            "Something went wrong and the window has to close. Your wallpaper keeps running.\n\nDetails are in the app's log file.",
            "Gabe's Wallpaper", MessageBoxButton.OK, MessageBoxImage.Error);
        e.Handled = true;
        Current.Shutdown(1);
    }
}
