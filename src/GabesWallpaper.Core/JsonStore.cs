using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace GabesWallpaper.Core;

// All the processes share these files, so updates go through a named mutex and an atomic replace.
public sealed class JsonStore<T> where T : class
{
    private static readonly TimeSpan LockTimeout = TimeSpan.FromSeconds(10);

    private readonly string _path;
    private readonly JsonTypeInfo<T> _type;
    private readonly Func<T> _createDefault;
    private readonly string _mutexName;

    public JsonStore(string path, JsonTypeInfo<T> type, Func<T> createDefault)
    {
        _path = Path.GetFullPath(path);
        _type = type;
        _createDefault = createDefault;
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(_path.ToUpperInvariant()));
        _mutexName = @"Local\GabesWallpaper.Store." + Convert.ToHexString(hash.AsSpan(0, 12));
    }

    public string FilePath => _path;

    public T Load() => WithLock(LoadCore);

    public T Update(Func<T, T> change) => WithLock(() =>
    {
        var next = change(LoadCore());
        SaveCore(next);
        return next;
    });

    private T LoadCore()
    {
        if (TryRead(_path, out var value))
        {
            return value;
        }

        if (!File.Exists(_path) && !File.Exists(BackupPath))
        {
            return _createDefault();
        }

        // main file is broken or gone: use the .bak and keep the bad one around
        var recovered = TryRead(BackupPath, out var backup) ? backup : _createDefault();
        if (File.Exists(_path))
        {
            TryIgnoringIo(() => File.Move(_path, $"{_path}.damaged-{DateTime.Now:yyyyMMdd-HHmmss}", overwrite: true));
        }

        return recovered;
    }

    private string BackupPath => _path + ".bak";

    private bool TryRead(string path, out T value)
    {
        value = null!;
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                var parsed = JsonSerializer.Deserialize(stream, _type);
                if (parsed is null)
                {
                    return false;
                }

                value = parsed;
                return true;
            }
            catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException or JsonException or NotSupportedException)
            {
                return false;
            }
            catch (IOException) when (attempt < 20)
            {
                // antivirus, OneDrive or an editor has it open, try again
                Thread.Sleep(50);
            }
        }
    }

    private void SaveCore(T value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        var temp = _path + ".tmp";
        using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            JsonSerializer.Serialize(stream, value, _type);
            stream.Flush(flushToDisk: true);
        }

        for (var attempt = 0; ; attempt++)
        {
            try
            {
                if (File.Exists(_path))
                {
                    File.Replace(temp, _path, BackupPath, ignoreMetadataErrors: true);
                }
                else
                {
                    File.Move(temp, _path);
                }

                return;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException && attempt < 20)
            {
                Thread.Sleep(50);
            }
        }
    }

    private TResult WithLock<TResult>(Func<TResult> action)
    {
        using var mutex = new Mutex(false, _mutexName);
        var owned = false;
        try
        {
            try
            {
                owned = mutex.WaitOne(LockTimeout);
            }
            catch (AbandonedMutexException)
            {
                owned = true;
            }

            if (!owned)
            {
                throw new IOException($"Timed out waiting for {Path.GetFileName(_path)}.");
            }

            return action();
        }
        finally
        {
            if (owned)
            {
                mutex.ReleaseMutex();
            }
        }
    }

    private static void TryIgnoringIo(Action action)
    {
        try
        {
            action();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }
}
