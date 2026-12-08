using System.Diagnostics;
using System.IO;
using System.Text;

namespace PhoneScreenWebcam;

/// <summary>
/// USB transport = Android Debug Bridge reverse forwarding. `adb reverse
/// tcp:8080 tcp:8080` makes the phone's own 127.0.0.1:8080 reach this PC, so
/// the Android app uses USB with no Wi-Fi, firewall rule, or IP address.
/// USB debugging must be enabled and the PC authorized once on the phone.
/// </summary>
public static class AdbUsb
{
    public static string? FindAdb()
    {
        var candidates = new List<string>();

        foreach (var variable in new[] { "ANDROID_HOME", "ANDROID_SDK_ROOT" })
        {
            var root = Environment.GetEnvironmentVariable(variable);
            if (!string.IsNullOrWhiteSpace(root))
            {
                candidates.Add(Path.Combine(root, "platform-tools", "adb.exe"));
            }
        }

        candidates.Add(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Android", "Sdk", "platform-tools", "adb.exe"));
        candidates.Add(Path.Combine(AppContext.BaseDirectory, "platform-tools", "adb.exe"));

        foreach (var candidate in candidates)
        {
            if (File.Exists(candidate)) return candidate;
        }

        // Fall back to PATH.
        var path = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        foreach (var directory in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var candidate = Path.Combine(directory.Trim(), "adb.exe");
                if (File.Exists(candidate)) return candidate;
            }
            catch { }
        }

        return null;
    }

    public static (bool ok, string output) Run(string adb, string arguments, int timeoutMs = 15000)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = adb,
                Arguments = arguments,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            using var process = Process.Start(psi);
            if (process == null) return (false, "Could not start adb.");

            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();

            if (!process.WaitForExit(timeoutMs))
            {
                try { process.Kill(entireProcessTree: true); } catch { }
                return (false, "adb timed out.");
            }

            var output = (stdout.GetAwaiter().GetResult() + stderr.GetAwaiter().GetResult()).Trim();
            return (process.ExitCode == 0, output);
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    public static List<(string Serial, string State)> Devices(string adb)
    {
        var result = new List<(string, string)>();
        var (ok, output) = Run(adb, "devices");
        if (!ok) return result;

        foreach (var raw in output.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith("List of devices", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 2)
            {
                result.Add((parts[0], parts[^1]));
            }
        }
        return result;
    }

    public static (bool ok, string message) EnableReverse(int port)
    {
        var adb = FindAdb();
        if (adb == null)
        {
            return (false,
                "adb.exe was not found. Install Android SDK Platform-Tools, or put platform-tools next to this app.");
        }

        var devices = Devices(adb);
        var authorized = devices.Where(d => d.State == "device").ToList();
        if (authorized.Count == 0)
        {
            if (devices.Any(d => d.State == "unauthorized"))
            {
                return (false,
                    "Phone connected but not authorized. Unlock it, then tap Allow on the USB debugging prompt.");
            }
            if (devices.Any(d => d.State == "offline"))
            {
                return (false, "Phone is offline. Reconnect the USB cable or run 'adb kill-server'.");
            }
            return (false,
                "No Android device found. Connect USB, enable Developer options > USB debugging, and authorize this PC.");
        }

        var failures = new List<string>();
        foreach (var device in authorized)
        {
            var (ok, output) = Run(adb, $"-s \"{device.Serial}\" reverse tcp:{port} tcp:{port}");
            if (!ok) failures.Add($"{device.Serial}: {output}");
        }

        if (failures.Count > 0)
        {
            return (false, "adb reverse failed — " + string.Join("; ", failures));
        }

        return (true,
            $"USB ready on {authorized.Count} device(s). In the Android app choose USB and press Start.");
    }

    public static void DisableReverse(int port)
    {
        var adb = FindAdb();
        if (adb == null) return;

        foreach (var device in Devices(adb).Where(d => d.State == "device"))
        {
            Run(adb, $"-s \"{device.Serial}\" reverse --remove tcp:{port}");
        }
    }

    public static string DescribeDevices()
    {
        var adb = FindAdb();
        if (adb == null) return "adb.exe not found.";

        var devices = Devices(adb);
        if (devices.Count == 0) return "No USB device detected.";

        var builder = new StringBuilder();
        foreach (var (serial, state) in devices)
        {
            if (builder.Length > 0) builder.Append("  ·  ");
            builder.Append(serial).Append(" (").Append(state).Append(')');
        }
        return builder.ToString();
    }
}
