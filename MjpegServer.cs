using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace PhoneScreenWebcam;

/// <summary>
/// Loopback-only MJPEG endpoint used by the OBS fallback (Browser Source at
/// http://127.0.0.1:8090/). The native DirectShow camera is the primary path.
/// </summary>
public sealed class MjpegServer : IAsyncDisposable
{
    private readonly int _port;
    private TcpListener? _listener;
    private CancellationTokenSource? _cts;

    public MjpegServer(int port) => _port = port;

    public void Start(Func<byte[]?> getFrame)
    {
        if (_listener != null) return;
        _cts = new CancellationTokenSource();
        _listener = new TcpListener(IPAddress.Loopback, _port);
        _listener.Start();
        _ = AcceptAsync(getFrame, _cts.Token);
    }

    private async Task AcceptAsync(Func<byte[]?> getFrame, CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested)
            {
                var client = await _listener!.AcceptTcpClientAsync(token).ConfigureAwait(false);
                _ = Task.Run(() => ServeAsync(client, getFrame, token), token);
            }
        }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) { }
        catch (SocketException) { }
    }

    private static async Task ServeAsync(TcpClient client, Func<byte[]?> getFrame, CancellationToken token)
    {
        using (client)
        using (var stream = client.GetStream())
        {
            try
            {
                var request = await ReadRequestAsync(stream, token).ConfigureAwait(false);
                var firstLine = request.Split("\r\n", 2, StringSplitOptions.None)[0];

                if (!firstLine.Contains("/stream.mjpg", StringComparison.OrdinalIgnoreCase))
                {
                    const string html =
                        "<!doctype html><html><head><meta charset='utf-8'><title>Phone Screen Webcam</title></head>" +
                        "<body style='margin:0;background:#000;display:grid;place-items:center;height:100vh'>" +
                        "<img style='width:100%;height:100%;object-fit:contain' src='/stream.mjpg'></body></html>";
                    var response = Encoding.UTF8.GetBytes(
                        "HTTP/1.1 200 OK\r\nContent-Type: text/html; charset=utf-8\r\nConnection: close\r\n\r\n" + html);
                    await stream.WriteAsync(response, token).ConfigureAwait(false);
                    return;
                }

                var header = Encoding.ASCII.GetBytes(
                    "HTTP/1.1 200 OK\r\n" +
                    "Cache-Control: no-store, no-cache, must-revalidate\r\n" +
                    "Pragma: no-cache\r\n" +
                    "Connection: close\r\n" +
                    "Content-Type: multipart/x-mixed-replace; boundary=frame\r\n\r\n");
                await stream.WriteAsync(header, token).ConfigureAwait(false);

                byte[]? previous = null;
                while (!token.IsCancellationRequested && client.Connected)
                {
                    var frame = getFrame();
                    if (frame != null && !ReferenceEquals(frame, previous))
                    {
                        var part = Encoding.ASCII.GetBytes(
                            $"--frame\r\nContent-Type: image/jpeg\r\nContent-Length: {frame.Length}\r\n\r\n");
                        await stream.WriteAsync(part, token).ConfigureAwait(false);
                        await stream.WriteAsync(frame, token).ConfigureAwait(false);
                        await stream.WriteAsync("\r\n"u8.ToArray(), token).ConfigureAwait(false);
                        previous = frame;
                    }
                    await Task.Delay(33, token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) { }
            catch (ObjectDisposedException) { }
            catch (IOException) { }
            catch (SocketException) { }
        }
    }

    private static async Task<string> ReadRequestAsync(NetworkStream stream, CancellationToken token)
    {
        var buffer = new byte[8192];
        var total = 0;
        while (total < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(total), token).ConfigureAwait(false);
            if (read == 0) break;
            total += read;
            var text = Encoding.ASCII.GetString(buffer, 0, total);
            if (text.Contains("\r\n\r\n", StringComparison.Ordinal)) return text;
        }
        return Encoding.ASCII.GetString(buffer, 0, total);
    }

    public ValueTask DisposeAsync()
    {
        _cts?.Cancel();
        _listener?.Stop();
        _cts?.Dispose();
        _cts = null;
        _listener = null;
        return ValueTask.CompletedTask;
    }
}
