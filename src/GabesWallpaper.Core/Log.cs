namespace GabesWallpaper.Core;

public static class Log
{
    private const long MaxBytes = 512 * 1024;
    private static readonly Lock Gate = new();
    private static string? _file;
    private static string _role = "app";

    public static void Start(AppPaths paths, string role)
    {
        _role = role;
        _file = Path.Combine(paths.Logs, "app.log");
    }

    public static void Info(string message) => Write("info", message);

    public static void Error(string message, Exception? exception = null) =>
        Write("error", exception is null ? message : $"{message}: {exception}");

    private static void Write(string level, string message)
    {
        if (_file is null)
        {
            return;
        }

        lock (Gate)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
                if (new FileInfo(_file) is { Exists: true, Length: > MaxBytes })
                {
                    File.Move(_file, _file + ".old", overwrite: true);
                }

                using var stream = new FileStream(_file, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
                using var writer = new StreamWriter(stream);
                writer.WriteLine($"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {level,-5} {_role} {Environment.ProcessId} {message}");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // not worth crashing over
            }
        }
    }
}
