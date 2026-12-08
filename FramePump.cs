namespace PhoneScreenWebcam;

/// <summary>
/// Decouples network reads from JPEG decode/scale and pipe publishing. Only the
/// newest pending phone frame is processed; older ones are dropped.
/// </summary>
public sealed class FramePump : IDisposable
{
    public delegate void FrameHandler(byte[] frame, byte[] jpeg, int sourceWidth, int sourceHeight, double fps);

    private readonly FrameConverter _converter;
    private readonly PipeFrameServer _pipe;
    private readonly FrameHandler _onFrame;
    private readonly SemaphoreSlim _signal = new(0, 1);

    private byte[]? _pending;
    private CancellationTokenSource? _cts;
    private Task? _task;
    private CropRegion _crop = CropRegion.Full;
    private ulong _sequence;
    private long _frames;
    private long _statsStarted;
    private double _fps;

    public FitMode FitMode { get; set; } = FitMode.Fit;

    public CropRegion Crop
    {
        get => Volatile.Read(ref _crop);
        set => Volatile.Write(ref _crop, value);
    }

    public FramePump(FrameConverter converter, PipeFrameServer pipe, FrameHandler onFrame)
    {
        _converter = converter;
        _pipe = pipe;
        _onFrame = onFrame;
    }

    public void Start()
    {
        if (_cts != null) return;
        _cts = new CancellationTokenSource();
        _statsStarted = Environment.TickCount64;
        _task = Task.Run(() => LoopAsync(_cts.Token));
    }

    public void Stop()
    {
        _cts?.Cancel();
        try { _task?.Wait(1000); } catch { }
        _cts?.Dispose();
        _cts = null;
        _task = null;
    }

    public void Submit(byte[] jpeg)
    {
        Interlocked.Exchange(ref _pending, jpeg);
        try { _signal.Release(); }
        catch (SemaphoreFullException) { }
    }

    private async Task LoopAsync(CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested)
            {
                await _signal.WaitAsync(token).ConfigureAwait(false);
                var jpeg = Interlocked.Exchange(ref _pending, null);
                if (jpeg == null) continue;

                try
                {
                    var frame = _converter.Convert(jpeg, FitMode, Crop, out int sourceWidth, out int sourceHeight);
                    _pipe.Publish(frame, ++_sequence);
                    _frames++;

                    long now = Environment.TickCount64;
                    long elapsed = now - _statsStarted;
                    if (elapsed >= 1000)
                    {
                        _fps = _frames * 1000.0 / elapsed;
                        _frames = 0;
                        _statsStarted = now;
                    }

                    _onFrame(frame, jpeg, sourceWidth, sourceHeight, _fps);
                }
                catch (ArgumentException)
                {
                    // Corrupt/partial JPEG: skip this frame.
                }
                catch (Exception)
                {
                    // Never let a single bad frame kill the capture pipeline.
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) { }
    }

    public void Dispose()
    {
        Stop();
        _signal.Dispose();
        _converter.Dispose();
    }
}
