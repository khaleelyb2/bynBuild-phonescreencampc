using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;

namespace PhoneScreenWebcam;

/// <summary>
/// Lets the Android app find this PC on the LAN. The phone broadcasts
/// "PSWC_DISCOVER" to UDP 8099; we reply "PSWC|ip|port|machine-name".
/// </summary>
public sealed class UdpDiscovery : IDisposable
{
    public const int DiscoveryPort = 8099;
    private const string Request = "PSWC_DISCOVER";

    private UdpClient? _udp;
    private CancellationTokenSource? _cts;
    private Task? _task;
    private int _tcpPort;

    public void Start(int tcpPort)
    {
        if (_udp != null) return;
        var udp = new UdpClient(new IPEndPoint(IPAddress.Any, DiscoveryPort));
        _tcpPort = tcpPort;
        _udp = udp;
        _cts = new CancellationTokenSource();
        _task = Task.Run(() => LoopAsync(udp, _cts.Token));
    }
    private async Task LoopAsync(UdpClient udp, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                var result = await udp.ReceiveAsync(token).ConfigureAwait(false);
                var text = Encoding.UTF8.GetString(result.Buffer).Trim();
                if (!text.StartsWith(Request, StringComparison.OrdinalIgnoreCase)) continue;

                var ip = GetLocalIPv4For(result.RemoteEndPoint.Address);
                if (ip == null) continue;

                var reply = Encoding.UTF8.GetBytes($"PSWC|{ip}|{_tcpPort}|{Environment.MachineName}");
                await udp.SendAsync(reply, result.RemoteEndPoint, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch (SocketException) { }
        }
    }

    private static bool IsPrivateLan(IPAddress address)
    {
        var b = address.GetAddressBytes();
        if (b.Length != 4) return false;
        if (b[0] == 10) return true;
        if (b[0] == 192 && b[1] == 168) return true;
        if (b[0] == 172 && b[1] >= 16 && b[1] <= 31) return true;
        return false;
    }

    /// <summary>
    /// Returns the local IPv4 address on the same subnet as <paramref name="remote"/>,
    /// so multi-NIC PCs (VPN, Hyper-V) reply with the address the phone can reach.
    /// </summary>
    public static string? GetLocalIPv4For(IPAddress remote)
    {
        var remoteBytes = remote.GetAddressBytes();
        if (remoteBytes.Length != 4) return GetLocalIPv4();

        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up) continue;
            if (nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;

            foreach (var unicast in nic.GetIPProperties().UnicastAddresses)
            {
                if (unicast.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                var mask = unicast.IPv4Mask;
                if (mask == null) continue;

                var localBytes = unicast.Address.GetAddressBytes();
                var maskBytes = mask.GetAddressBytes();
                bool sameSubnet = true;
                for (int i = 0; i < 4; i++)
                {
                    if ((localBytes[i] & maskBytes[i]) != (remoteBytes[i] & maskBytes[i]))
                    {
                        sameSubnet = false;
                        break;
                    }
                }
                if (sameSubnet) return unicast.Address.ToString();
            }
        }
        return GetLocalIPv4();
    }

    public static string? GetLocalIPv4()
    {
        string? fallback = null;
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up) continue;
            if (nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;

            foreach (var address in nic.GetIPProperties().UnicastAddresses)
            {
                if (address.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                var text = address.Address.ToString();
                if (text.StartsWith("169.254.")) continue; // APIPA
                if (IsPrivateLan(address.Address)) return text;
                fallback ??= text;
            }
        }
        return fallback;
    }

    public static List<string> GetLocalIPv4s()
    {
        var result = new List<string>();
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up) continue;
            if (nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;

            foreach (var address in nic.GetIPProperties().UnicastAddresses)
            {
                if (address.Address.AddressFamily == AddressFamily.InterNetwork)
                {
                    var text = address.Address.ToString();
                    if (!result.Contains(text)) result.Add(text);
                }
            }
        }
        return result;
    }

    public void Dispose()
    {
        _cts?.Cancel();
        _udp?.Dispose();
        try { _task?.Wait(500); } catch { }
        _cts?.Dispose();
        _cts = null;
        _udp = null;
        _task = null;
    }
}
