using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;

namespace PhoneScreenWebcam;

public enum FitMode
{
    Fit,  // letterbox: show the whole phone screen
    Fill, // crop: fill the 16:9 frame, losing the top/bottom
}

/// <summary>
/// Decodes a phone JPEG, composes it into the fixed 1280x720 webcam canvas,
/// and returns a top-down BGR24 buffer (the format the driver expects).
/// </summary>
public sealed class FrameConverter : IDisposable
{
    private readonly int _width;
    private readonly int _height;
    private readonly int _stride;
    private Bitmap? _canvas;
    private Graphics? _graphics;

    public FrameConverter(int width, int height)
    {
        _width = width;
        _height = height;
        _stride = width * FrameProtocol.BytesPerPixel;
        EnsureCanvas();
    }

    private void EnsureCanvas()
    {
        if (_canvas != null) return;
        _canvas = new Bitmap(_width, _height, PixelFormat.Format24bppRgb);
        _graphics = Graphics.FromImage(_canvas);
        _graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
        _graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
        _graphics.SmoothingMode = SmoothingMode.HighQuality;
    }

    public byte[] Convert(byte[] jpeg, FitMode mode, CropRegion crop,
                          out int sourceWidth, out int sourceHeight)
    {
        using var stream = new MemoryStream(jpeg, writable: false);
        using var source = new Bitmap(stream);
        sourceWidth = source.Width;
        sourceHeight = source.Height;

        EnsureCanvas();
        var g = _graphics!;
        g.Clear(Color.Black);

        var sourceRect = ComputeSourceRect(source.Width, source.Height, crop);
        var dest = ComputeDestination(sourceRect.Width, sourceRect.Height, mode);
        g.DrawImage(source, dest, sourceRect, GraphicsUnit.Pixel);

        var output = new byte[_stride * _height];
        var data = _canvas!.LockBits(
            new Rectangle(0, 0, _width, _height),
            ImageLockMode.ReadOnly,
            PixelFormat.Format24bppRgb);
        try
        {
            for (int y = 0; y < _height; y++)
            {
                Marshal.Copy(IntPtr.Add(data.Scan0, y * data.Stride), output, y * _stride, _stride);
            }
        }
        finally
        {
            _canvas.UnlockBits(data);
        }
        return output;
    }

    private static Rectangle ComputeSourceRect(int width, int height, CropRegion crop)
    {
        if (crop == null || !crop.IsValid) return new Rectangle(0, 0, width, height);

        int x = Math.Clamp((int)Math.Round(crop.X * width), 0, width - 1);
        int y = Math.Clamp((int)Math.Round(crop.Y * height), 0, height - 1);
        int w = Math.Clamp((int)Math.Round(crop.Width * width), 1, width - x);
        int h = Math.Clamp((int)Math.Round(crop.Height * height), 1, height - y);

        // Keep the selection on even pixels so letterboxing stays crisp.
        if (x + w > width) w = width - x;
        if (y + h > height) h = height - y;
        return new Rectangle(x, y, w, h);
    }

    private Rectangle ComputeDestination(int sourceWidth, int sourceHeight, FitMode mode)
    {
        double scale = mode == FitMode.Fill
            ? Math.Max((double)_width / sourceWidth, (double)_height / sourceHeight)
            : Math.Min((double)_width / sourceWidth, (double)_height / sourceHeight);

        int width = Math.Max(1, (int)Math.Round(sourceWidth * scale));
        int height = Math.Max(1, (int)Math.Round(sourceHeight * scale));
        int x = (_width - width) / 2;
        int y = (_height - height) / 2;
        return new Rectangle(x, y, width, height);
    }

    public void Dispose()
    {
        _graphics?.Dispose();
        _canvas?.Dispose();
        _graphics = null;
        _canvas = null;
    }
}
