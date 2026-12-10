using System.IO;
using System.Text.Json;

namespace PhoneScreenWebcam;

public sealed class AppSettings
{
    public int Port { get; set; } = 8080;
    public string FitMode { get; set; } = "Fit";
    public bool AutoStart { get; set; } = true;
    public bool LowPowerMode { get; set; }

    // Framing: normalized source rectangle plus the drag aspect lock.
    public bool CropEnabled { get; set; }
    public double CropX { get; set; }
    public double CropY { get; set; }
    public double CropWidth { get; set; } = 1;
    public double CropHeight { get; set; } = 1;
    public bool LockAspect { get; set; } = true;

    private static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "PhoneScreenWebcam", "settings.json");

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath)) ?? new AppSettings();
            }
        }
        catch { }
        return new AppSettings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { }
    }
}
