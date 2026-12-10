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
    private long _lastIdleCompose;
    private long _lastProcessedTicks;
    private double _fps;

    private const int LowPowerFrameIntervalMs = 67;

    public FitMode FitMode { get; set; } = FitMode.Fit;
    public bool LowPowerMode { get; set; }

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

                long processTicks = Environment.TickCount64;
                if (LowPowerMode && processTicks - _lastProcessedTicks < LowPowerFrameIntervalMs)
                    continue;
                _lastProcessedTicks = processTicks;

                try
                {
                    // Only compose/scale when a camera consumer is attached; the
                    // preview decodes the original JPEG itself. The tiny SOF
                    // parser keeps the source size available for the crop
                    // overlay without a second decode.
                    byte[] frame;
                    int sourceWidth, sourceHeight;
                    if (!TryReadJpegSize(jpeg, out sourceWidth, out sourceHeight))
                    {
                        frame = _converter.Convert(jpeg, FitMode, Crop, out sourceWidth, out sourceHeight);
                        _pipe.Publish(frame, ++_sequence);
                    }
                    else if (_pipe.ConnectedClients > 0)
                    {
                        frame = _converter.Convert(jpeg, FitMode, Crop, out _, out _);
                        _pipe.Publish(frame, ++_sequence);
                    }
                    else
                    {
                        // Keep a recent composed frame warm (about 1 fps) so a
                        // camera that opens later can be seeded immediately,
                        // even when the phone screen is not changing.
                        long nowTicks = Environment.TickCount64;
                        if (nowTicks - _lastIdleCompose >= 1000)
                        {
                            _lastIdleCompose = nowTicks;
                            frame = _converter.Convert(jpeg, FitMode, Crop, out _, out _);
                            _pipe.Publish(frame, ++_sequence);
                        }
                        else
                        {
                            frame = Array.Empty<byte>();
                        }
                    }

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

    /// <summary>
    /// Reads width/height from the first JPEG SOF marker. Cheap enough to run on
    /// every frame and never allocates.
    /// </summary>
    private static bool TryReadJpegSize(byte[] jpeg, out int width, out int height)
    {
        width = 0;
        height = 0;
        if (jpeg.Length < 4 || jpeg[0] != 0xFF || jpeg[1] != 0xD8) return false;

        int i = 2;
        while (i + 8 < jpeg.Length)
        {
            if (jpeg[i] != 0xFF) { i++; continue; }
            byte marker = jpeg[i + 1];

            if (marker == 0xFF) { i++; continue; }
            if (marker == 0xD8 || marker == 0x01 || (marker >= 0xD0 && marker <= 0xD7))
            {
                i += 2;
                continue;
            }

            int length = (jpeg[i + 2] << 8) | jpeg[i + 3];
            if (length < 2) return false;

            bool isSof = marker >= 0xC0 && marker <= 0xCF &&
                         marker != 0xC4 && marker != 0xC8 && marker != 0xCC;
            if (isSof)
            {
                height = (jpeg[i + 5] << 8) | jpeg[i + 6];
                width = (jpeg[i + 7] << 8) | jpeg[i + 8];
                return width > 0 && height > 0;
            }

            i += 2 + length;
        }

        return false;
    }
}
