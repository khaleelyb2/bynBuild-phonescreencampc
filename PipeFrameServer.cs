using System.IO;
using System.IO.Pipes;

namespace PhoneScreenWebcam;

/// <summary>
/// Named-pipe server that feeds the DirectShow filter. Any number of consumer
/// processes (Zoom, Teams, Chrome, OBS, ...) can hold the camera open at once.
/// Each client gets a private double buffer and a single-slot signal, so a
/// slow consumer drops frames instead of stalling the capture pipeline.
/// </summary>
public sealed class PipeFrameServer : IDisposable
{
    private const int MaxClients = 8;

    private readonly List<Client> _clients = new();
    private readonly object _clientsLock = new();
    private byte[]? _lastFrame;
    private ulong _lastSequence;
    private CancellationTokenSource? _cts;
    private Task? _acceptTask;

    public int ConnectedClients
    {
        get
        {
            lock (_clientsLock) return _clients.Count;
        }
    }

    public void Start()
    {
        if (_cts != null) return;
        _cts = new CancellationTokenSource();
        _acceptTask = Task.Run(() => AcceptLoopAsync(_cts.Token));
    }

    private async Task AcceptLoopAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            NamedPipeServerStream pipe;
            try
            {
                pipe = new NamedPipeServerStream(
                    FrameProtocol.PipeName,
                    PipeDirection.Out,
                    MaxClients,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous);
            }
            catch (IOException)
            {
                try { await Task.Delay(500, token).ConfigureAwait(false); }
                catch (OperationCanceledException) { break; }
                continue;
            }

            try
            {
                await pipe.WaitForConnectionAsync(token).ConfigureAwait(false);
            }
            catch
            {
                pipe.Dispose();
                break;
            }

            var client = new Client(pipe);
            bool seeded = false;
            lock (_clientsLock)
            {
                _clients.Add(client);

                // Hand the newest frame to a fresh client immediately. Phone
                // screens only emit frames when they change, so without this a
                // camera opened while the screen is static would stay black.
                if (_lastFrame != null)
                {
                    lock (client.Gate)
                    {
                        Buffer.BlockCopy(_lastFrame, 0, client.Back, 0, FrameProtocol.FrameBytes);
                        Buffer.BlockCopy(FrameProtocol.CreateHeader(_lastSequence),
                                         0, client.Header, 0, FrameProtocol.HeaderBytes);
                        (client.Front, client.Back) = (client.Back, client.Front);
                        client.Busy = true;
                    }
                    seeded = true;
                }
            }

            if (seeded)
            {
                try { client.Signal.Release(); }
                catch (SemaphoreFullException) { }
            }

            _ = Task.Run(() => ClientLoopAsync(client, token), token);
        }
    }

    private async Task ClientLoopAsync(Client client, CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested)
            {
                await client.Signal.WaitAsync(token).ConfigureAwait(false);
                try
                {
                    await client.Pipe.WriteAsync(client.Header, token).ConfigureAwait(false);
                    await client.Pipe.WriteAsync(client.Front, token).ConfigureAwait(false);
                    await client.Pipe.FlushAsync(token).ConfigureAwait(false);
                }
                finally
                {
                    lock (client.Gate) client.Busy = false;
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (IOException) { }
        catch (ObjectDisposedException) { }
        finally
        {
            lock (_clientsLock) _clients.Remove(client);
            client.Dispose();
        }
    }

    /// <summary>
    /// Copies the frame to every client that is ready. Clients that are still
    /// writing their previous frame are skipped (drop-oldest behavior).
    /// </summary>
    public void Publish(byte[] frame, ulong sequence)
    {
        if (frame.Length != FrameProtocol.FrameBytes) return;
        var header = FrameProtocol.CreateHeader(sequence);

        Client[] snapshot;
        lock (_clientsLock)
        {
            _lastFrame = frame;
            _lastSequence = sequence;
            snapshot = _clients.ToArray();
        }

        foreach (var client in snapshot)
        {
            lock (client.Gate)
            {
                if (client.Busy) continue;
                Buffer.BlockCopy(frame, 0, client.Back, 0, FrameProtocol.FrameBytes);
                Buffer.BlockCopy(header, 0, client.Header, 0, FrameProtocol.HeaderBytes);
                (client.Front, client.Back) = (client.Back, client.Front);
                client.Busy = true;
            }

            try
            {
                client.Signal.Release();
            }
            catch (SemaphoreFullException)
            {
                lock (client.Gate) client.Busy = false;
            }
            catch (ObjectDisposedException)
            {
                // Client disconnected between the snapshot and the signal.
            }
        }
    }

    public void Dispose()
    {
        _cts?.Cancel();
        try { _acceptTask?.Wait(1000); } catch { }

        Client[] snapshot;
        lock (_clientsLock)
        {
            snapshot = _clients.ToArray();
            _clients.Clear();
        }
        foreach (var client in snapshot) client.Dispose();

        _cts?.Dispose();
        _cts = null;
        _acceptTask = null;
    }

    private sealed class Client : IDisposable
    {
        public readonly NamedPipeServerStream Pipe;
        public readonly SemaphoreSlim Signal = new(0, 1);
        public readonly object Gate = new();
        public byte[] Front = new byte[FrameProtocol.FrameBytes];
        public byte[] Back = new byte[FrameProtocol.FrameBytes];
        public byte[] Header = new byte[FrameProtocol.HeaderBytes];
        public bool Busy;

        public Client(NamedPipeServerStream pipe) => Pipe = pipe;

        public void Dispose()
        {
            try { Pipe.Dispose(); } catch { }
            try { Signal.Dispose(); } catch { }
        }
    }
}
