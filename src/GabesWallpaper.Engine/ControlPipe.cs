using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Threading.Channels;
using GabesWallpaper.Core;

namespace GabesWallpaper.Engine;

// per user, and per data folder so a test copy doesn't clash with the real one
public static class AppIdentity
{
    private static readonly string Suffix = MakeSuffix();

    public static string PipeName => "GabesWallpaper." + Suffix;
    public static string ControllerMutex => @"Local\GabesWallpaper.Controller." + Suffix;

    private static string MakeSuffix()
    {
        using var user = WindowsIdentity.GetCurrent();
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"{user.User?.Value}|{AppPaths.Default.Root.ToUpperInvariant()}"));
        return Convert.ToHexString(hash.AsSpan(0, 8));
    }
}

public sealed class ControlConnection : IDisposable
{
    private readonly PipeStream _pipe;
    private readonly Channel<ControlMessage> _outgoing = Channel.CreateUnbounded<ControlMessage>();

    internal ControlConnection(PipeStream pipe)
    {
        _pipe = pipe;
        _ = WriteAsync();
    }

    public int WindowProcessId { get; internal set; }

    public static async Task<ControlConnection?> ConnectAsync(TimeSpan timeout)
    {
        var pipe = new NamedPipeClientStream(".", AppIdentity.PipeName, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        try
        {
            await pipe.ConnectAsync(timeout, CancellationToken.None).ConfigureAwait(false);
            return new ControlConnection(pipe);
        }
        catch (Exception e) when (e is TimeoutException or IOException or UnauthorizedAccessException)
        {
            await pipe.DisposeAsync().ConfigureAwait(false);
            return null;
        }
    }

    public void Send(ControlMessage message) => _outgoing.Writer.TryWrite(message);

    public async Task ReadAsync(Action<ControlMessage> onMessage)
    {
        try
        {
            using var reader = new StreamReader(_pipe, Encoding.UTF8, leaveOpen: true);
            while (await reader.ReadLineAsync().ConfigureAwait(false) is { } line)
            {
                if (MessageJson.ReadControl(line) is { } message)
                {
                    onMessage(message);
                }
            }
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or OperationCanceledException)
        {
        }
    }

    public async Task CloseAsync()
    {
        _outgoing.Writer.TryComplete();
        await Task.WhenAny(_drained.Task, Task.Delay(1000)).ConfigureAwait(false);
        Dispose();
    }

    public void Dispose()
    {
        _outgoing.Writer.TryComplete();
        _pipe.Dispose();
    }

    private readonly TaskCompletionSource _drained = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private async Task WriteAsync()
    {
        try
        {
            await foreach (var message in _outgoing.Reader.ReadAllAsync().ConfigureAwait(false))
            {
                await _pipe.WriteAsync(Encoding.UTF8.GetBytes(MessageJson.Write(message) + "\n")).ConfigureAwait(false);
            }
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or OperationCanceledException)
        {
        }
        finally
        {
            _drained.TrySetResult();
        }
    }
}

internal sealed class ControlServer : IDisposable
{
    private readonly ConcurrentDictionary<ControlConnection, byte> _connections = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly Action<ControlConnection, ControlMessage> _onMessage;

    // onMessage runs on a background thread
    public ControlServer(Action<ControlConnection, ControlMessage> onMessage)
    {
        _onMessage = onMessage;
        _ = AcceptAsync();
    }

    public IEnumerable<ControlConnection> Windows => _connections.Keys.Where(c => c.WindowProcessId != 0);

    public void Broadcast(ControlMessage message)
    {
        foreach (var connection in _connections.Keys)
        {
            connection.Send(message);
        }
    }

    public void Dispose()
    {
        _stop.Cancel();
        foreach (var connection in _connections.Keys)
        {
            connection.Dispose();
        }
    }

    private async Task AcceptAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                var pipe = new NamedPipeServerStream(
                    AppIdentity.PipeName, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                try
                {
                    await pipe.WaitForConnectionAsync(_stop.Token).ConfigureAwait(false);
                }
                catch
                {
                    await pipe.DisposeAsync().ConfigureAwait(false);
                    throw;
                }

                _ = ServeAsync(new ControlConnection(pipe));
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Log.Error("The control pipe couldn't accept a connection", e);
                await Task.Delay(500).ConfigureAwait(false);
            }
        }
    }

    private async Task ServeAsync(ControlConnection connection)
    {
        _connections[connection] = 0;
        try
        {
            await connection.ReadAsync(message => _onMessage(connection, message)).ConfigureAwait(false);
        }
        finally
        {
            _connections.TryRemove(connection, out _);
            connection.Dispose();
        }
    }
}
