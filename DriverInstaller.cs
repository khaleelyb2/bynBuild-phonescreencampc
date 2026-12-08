using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using Microsoft.Win32;

namespace PhoneScreenWebcam;

/// <summary>
/// Installs/removes the DirectShow virtual camera. A per-user (HKCU) install
/// needs no elevation and is enough for browsers, Zoom, Teams and OBS running
/// as the current user. The regsvr32 path is kept for all-users installs.
/// </summary>
public static class DriverInstaller
{
    public const string Clsid = "{B7A3F1C2-6E4D-4A9B-9C1E-2F5D8A7B3C41}";

    // CLSID_VideoInputDeviceCategory
    private const string CategoryClsid = "{860BB310-5D01-11d0-BD3B-00A0C911CE86}";

    public static string DllPath => Path.Combine(AppContext.BaseDirectory, "VirtualCam.dll");

    public static bool DllExists => File.Exists(DllPath);

    public static bool IsInstalled()
    {
        try
        {
            using var key = Registry.ClassesRoot.OpenSubKey($@"CLSID\{Clsid}");
            if (key == null) return false;
            using var inproc = key.OpenSubKey("InProcServer32");
            var path = inproc?.GetValue(null) as string;
            return !string.IsNullOrWhiteSpace(path) &&
                   File.Exists(path) &&
                   string.Equals(Path.GetFullPath(path), Path.GetFullPath(DllPath),
                       StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    public static bool IsRegisteredElsewhere()
    {
        try
        {
            using var key = Registry.ClassesRoot.OpenSubKey($@"CLSID\{Clsid}");
            return key != null;
        }
        catch
        {
            return false;
        }
    }

    public static (bool ok, string message) InstallPerUser()
    {
        if (!DllExists)
        {
            return (false, "VirtualCam.dll is missing next to the app. Use the full release package.");
        }

        try
        {
            using (var clsid = Registry.CurrentUser.CreateSubKey($@"Software\Classes\CLSID\{Clsid}"))
            {
                clsid.SetValue(null, "Phone Screen Webcam");
                using var inproc = clsid.CreateSubKey("InProcServer32");
                inproc.SetValue(null, DllPath);
                inproc.SetValue("ThreadingModel", "Both");
            }

            using (var instance = Registry.CurrentUser.CreateSubKey(
                       $@"Software\Classes\CLSID\{CategoryClsid}\Instance\{Clsid}"))
            {
                instance.SetValue("CLSID", Clsid);
                instance.SetValue("FriendlyName", "Phone Screen Webcam");
            }

            return (true, "Camera installed for this user. Restart apps that were already open.");
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    public static (bool ok, string message) UninstallPerUser()
    {
        try
        {
            Registry.CurrentUser.DeleteSubKeyTree(
                $@"Software\Classes\CLSID\{CategoryClsid}\Instance\{Clsid}", false);
            Registry.CurrentUser.DeleteSubKeyTree(
                $@"Software\Classes\CLSID\{Clsid}", false);
            return (true, "Per-user camera registration removed.");
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    public static (bool ok, string message) Install()
    {
        if (!DllExists)
        {
            return (false, "VirtualCam.dll is missing next to the app. Use the full release package.");
        }
        var result = RunRegsvr32($"/s \"{DllPath}\"");
        if (result.ok) UninstallPerUser();
        return result;
    }

    public static (bool ok, string message) Uninstall()
    {
        var result = RunRegsvr32($"/u /s \"{DllPath}\"");
        if (result.ok) UninstallPerUser();
        return result;
    }

    private static (bool ok, string message) RunRegsvr32(string arguments)
    {
        var exe = Path.Combine(Environment.SystemDirectory, "regsvr32.exe");
        var psi = new ProcessStartInfo
        {
            FileName = exe,
            Arguments = arguments,
            UseShellExecute = true,
            Verb = "runas",
            WindowStyle = ProcessWindowStyle.Hidden,
        };

        try
        {
            using var process = Process.Start(psi);
            if (process == null) return (false, "Could not start regsvr32.exe.");
            process.WaitForExit();
            return process.ExitCode == 0
                ? (true, "Camera driver updated. Restart apps that are already open.")
                : (false, $"regsvr32 failed (exit {process.ExitCode}).");
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            return (false, "Administrator approval was cancelled.");
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }
}
