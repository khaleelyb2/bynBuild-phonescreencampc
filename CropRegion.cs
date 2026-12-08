namespace PhoneScreenWebcam;

/// <summary>
/// A crop rectangle expressed in normalized source coordinates (0..1). The
/// rectangle selects which part of the phone screen is composed into the fixed
/// 1280x720 webcam frame.
/// </summary>
public sealed class CropRegion
{
    public static readonly CropRegion Full = new(false, 0, 0, 1, 1);

    public CropRegion(bool enabled, double x, double y, double width, double height)
    {
        X = Math.Clamp(x, 0, 1);
        Y = Math.Clamp(y, 0, 1);
        Width = Math.Clamp(width, 0, 1 - X);
        Height = Math.Clamp(height, 0, 1 - Y);
        Enabled = enabled;
    }

    public bool Enabled { get; }
    public double X { get; }
    public double Y { get; }
    public double Width { get; }
    public double Height { get; }

    public bool IsValid => Enabled && Width >= 0.02 && Height >= 0.02;

    public static CropRegion FromSettings(AppSettings settings)
    {
        if (!settings.CropEnabled) return Full;
        var crop = new CropRegion(true, settings.CropX, settings.CropY,
                                  settings.CropWidth, settings.CropHeight);
        return crop.IsValid ? crop : Full;
    }

    public void CopyTo(AppSettings settings)
    {
        settings.CropEnabled = IsValid;
        settings.CropX = X;
        settings.CropY = Y;
        settings.CropWidth = Width;
        settings.CropHeight = Height;
    }
}
