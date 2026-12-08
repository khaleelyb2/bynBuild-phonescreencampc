using System.Buffers.Binary;
using System.ComponentModel;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace PhoneScreenWebcam;

public partial class MainWindow : Window
{
    private readonly AppSettings _settings;
    private readonly PipeFrameServer _pipeServer = new();
    private readonly MjpegServer _mjpegServer = new(8090);
    private readonly UdpDiscovery _discovery = new();
    private readonly FrameConverter _converter = new(FrameProtocol.Width, FrameProtocol.Height);
    private readonly FramePump _pump;

    private TcpListener? _listener;
    private CancellationTokenSource? _cts;
    private byte[]? _latestJpeg;
    private WriteableBitmap? _previewBitmap;
    private long _lastPreviewTick;

    public MainWindow()
    {
        InitializeComponent();

        _settings = AppSettings.Load();
        PortBox.Text = _settings.Port.ToString();
        FitModeBox.SelectedIndex = string.Equals(_settings.FitMode, "Fill", StringComparison.OrdinalIgnoreCase) ? 1 : 0;

        _pump = new FramePump(_converter, _pipeServer, OnFrame)
        {
            FitMode = _settings.FitMode == "Fill" ? FitMode.Fill : FitMode.Fit
        };

        _pipeServer.Start();
        try
        {
            _mjpegServer.Start(() => Volatile.Read(ref _latestJpeg));
        }
        catch (Exception ex)
        {
            // Port 8090 busy is not fatal: the DirectShow driver still works.
            Status.Text = "MJPEG fallback unavailable: " + ex.Message;
        }
        try
        {
            _discovery.Start(_settings.Port);
        }
        catch
        {
            // Another instance may already own UDP 8099.
        }

        UpdateDriverStatus();
        UpdateLocalIps();

        Loaded += OnLoaded;
        Closing += OnClosing;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_settings.AutoStart) StartReceiver();
    }

    private void StartReceiver()
    {
        if (_listener != null) return;
        if (!int.TryParse(PortBox.Text, out var port) || port < 1 || port > 65535)
        {
            Status.Text = "Enter a valid TCP port.";
            return;
        }

        try
        {
            _cts = new CancellationTokenSource();
            _listener = new TcpListener(IPAddress.Any, port);
            _listener.Start();
            _pump.Start();
            _ = AcceptLoopAsync(_listener, _cts.Token);
            Status.Text = $"Listening on TCP {port} — USB or Wi-Fi. Waiting for the phone…";
        }
        catch (Exception ex)
        {
            Status.Text = "Could not start: " + ex.Message;
            try { _listener?.Stop(); } catch { }
            _listener = null;
            _cts?.Dispose();
            _cts = null;
        }
    }

    private async Task AcceptLoopAsync(TcpListener listener, CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested)
            {
                var client = await listener.AcceptTcpClientAsync(token).ConfigureAwait(false);
                _ = Task.Run(() => HandleClientAsync(client, token), token);
            }
        }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) { }
        catch (SocketException) { }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken token)
    {
        using (client)
        {
            client.NoDelay = true;
            var endpoint = client.Client.RemoteEndPoint?.ToString() ?? "phone";
            try
            {
                using var stream = client.GetStream();
                var header = new byte[4];
                while (!token.IsCancellationRequested)
                {
                    await stream.ReadExactlyAsync(header, token).ConfigureAwait(false);
                    var size = BinaryPrimitives.ReadInt32BigEndian(header);
                    if (size < 64 || size > 16 * 1024 * 1024) break;

                    var jpeg = new byte[size];
                    await stream.ReadExactlyAsync(jpeg, token).ConfigureAwait(false);
                    Volatile.Write(ref _latestJpeg, jpeg);
                    _pump.Submit(jpeg);
                }
            }
            catch (EndOfStreamException) { }
            catch (OperationCanceledException) { }
            catch (IOException) { }
            catch (SocketException) { }
            finally
            {
                try
                {
                    _ = Dispatcher.BeginInvoke(() =>
                        Status.Text = $"Phone disconnected ({endpoint}). Waiting…");
                }
                catch { }
            }
        }
    }

    private void OnFrame(byte[] frame, int sourceWidth, int sourceHeight, double fps)
    {
        long now = Environment.TickCount64;
        if (now - Interlocked.Read(ref _lastPreviewTick) < 66) return; // ~15 fps preview
        Interlocked.Exchange(ref _lastPreviewTick, now);

        _ = Dispatcher.BeginInvoke(() =>
        {
            try
            {
                if (_previewBitmap == null)
                {
                    _previewBitmap = new WriteableBitmap(
                        FrameProtocol.Width, FrameProtocol.Height, 96, 96, PixelFormats.Bgr24, null);
                    Preview.Source = _previewBitmap;
                    Placeholder.Visibility = Visibility.Collapsed;
                }

                _previewBitmap.WritePixels(
                    new Int32Rect(0, 0, FrameProtocol.Width, FrameProtocol.Height),
                    frame, FrameProtocol.Stride, 0);

                Stats.Text =
                    $"{FrameProtocol.Width}×{FrameProtocol.Height} · {fps:0} fps · " +
                    $"phone {sourceWidth}×{sourceHeight} · {_pipeServer.ConnectedClients} camera client(s)";
                Status.Text = $"Streaming from a {sourceWidth}×{sourceHeight} phone screen.";
            }
            catch (Exception ex)
            {
                Status.Text = "Preview error: " + ex.Message;
            }
        });
    }

    private async void SetupUsb_Click(object sender, RoutedEventArgs e)
    {
        if (_listener == null) StartReceiver();
        if (!int.TryParse(PortBox.Text, out var port)) port = 8080;

        UsbStatus.Text = "Checking USB devices…";
        var result = await Task.Run(() => AdbUsb.EnableReverse(port));
        UsbStatus.Text = result.message;
        Status.Text = result.ok ? "USB bridge ready." : result.message;
    }

    private async void RefreshUsb_Click(object sender, RoutedEventArgs e)
    {
        UsbStatus.Text = "Checking…";
        UsbStatus.Text = await Task.Run(AdbUsb.DescribeDevices);
    }

    private async void InstallDriver_Click(object sender, RoutedEventArgs e)
    {
        if (!DriverInstaller.DllExists)
        {
            DriverStatus.Text = "VirtualCam.dll is missing. Use the full release package.";
            return;
        }

        DriverStatus.Text = "Waiting for administrator approval…";
        var result = await Task.Run(DriverInstaller.Install);
        DriverStatus.Text = result.message;
        UpdateDriverStatus();
    }

    private async void RemoveDriver_Click(object sender, RoutedEventArgs e)
    {
        DriverStatus.Text = "Waiting for administrator approval…";
        var result = await Task.Run(DriverInstaller.Uninstall);
        DriverStatus.Text = result.message;
        UpdateDriverStatus();
    }

    private void UpdateDriverStatus()
    {
        if (!DriverInstaller.DllExists)
        {
            DriverStatus.Text = "Driver not bundled (VirtualCam.dll missing).";
            InstallDriverButton.IsEnabled = false;
            RemoveDriverButton.IsEnabled = false;
            return;
        }

        InstallDriverButton.IsEnabled = true;
        RemoveDriverButton.IsEnabled = true;

        if (DriverInstaller.IsInstalled())
        {
            DriverStatus.Text = "Installed — choose “Phone Screen Webcam” in any camera picker.";
        }
        else if (DriverInstaller.IsRegisteredElsewhere())
        {
            DriverStatus.Text = "Registered from another folder. Reinstall to point at this copy.";
        }
        else
        {
            DriverStatus.Text = "Not installed.";
        }
    }

    private void RestartReceiver_Click(object sender, RoutedEventArgs e)
    {
        if (!int.TryParse(PortBox.Text, out var port) || port < 1 || port > 65535)
        {
            Status.Text = "Enter a valid TCP port.";
            return;
        }

        _cts?.Cancel();
        try { _listener?.Stop(); } catch { }
        _cts?.Dispose();
        _cts = null;
        _listener = null;

        _settings.Port = port;
        _settings.Save();

        _discovery.Dispose();
        try { _discovery.Start(port); } catch { }

        StartReceiver();
    }

    private void Transport_Checked(object sender, RoutedEventArgs e)
    {
        if (UsbPanel == null || WifiPanel == null) return;
        bool usb = UsbRadio.IsChecked == true;
        UsbPanel.Visibility = usb ? Visibility.Visible : Visibility.Collapsed;
        WifiPanel.Visibility = usb ? Visibility.Collapsed : Visibility.Visible;
        UpdateLocalIps();
    }

    private void UpdateLocalIps()
    {
        var addresses = UdpDiscovery.GetLocalIPv4s();
        LocalIps.Text = addresses.Count == 0
            ? "No LAN address found."
            : string.Join("   ·   ", addresses);
    }

    private void FitMode_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_pump == null) return;
        bool fill = FitModeBox.SelectedIndex == 1;
        _pump.FitMode = fill ? FitMode.Fill : FitMode.Fit;
        _settings.FitMode = fill ? "Fill" : "Fit";
        _settings.Save();
    }

    private void Copy_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetText(ObsUrl.Text);
            Status.Text = "MJPEG URL copied.";
        }
        catch { }
    }

    private async void OnClosing(object? sender, CancelEventArgs e)
    {
        _settings.Port = int.TryParse(PortBox.Text, out var port) ? port : 8080;
        _settings.FitMode = FitModeBox.SelectedIndex == 1 ? "Fill" : "Fit";
        _settings.Save();

        _cts?.Cancel();
        try { _listener?.Stop(); } catch { }
        _cts?.Dispose();
        _cts = null;
        _listener = null;

        _pump.Dispose();
        await _mjpegServer.DisposeAsync();
        _pipeServer.Dispose();
        _discovery.Dispose();
    }
}
