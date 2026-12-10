using System.Buffers.Binary;
using System.ComponentModel;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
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
    private long _lastPreviewTick;
    private int _previewEnabled = 1;
    private int _sourceWidth;
    private int _sourceHeight;
    private CropRegion _crop = CropRegion.Full;
    private bool _dragging;
    private Point _dragStart;
    private Point _dragCurrent;

    public MainWindow()
    {
        InitializeComponent();

        _settings = AppSettings.Load();
        PortBox.Text = _settings.Port.ToString();
        FitModeBox.SelectedIndex = string.Equals(_settings.FitMode, "Fill", StringComparison.OrdinalIgnoreCase) ? 1 : 0;

        _pump = new FramePump(_converter, _pipeServer, OnFrame)
        {
            FitMode = _settings.FitMode == "Fill" ? FitMode.Fill : FitMode.Fit,
            LowPowerMode = _settings.LowPowerMode
        };
        LowPowerModeBox.IsChecked = _settings.LowPowerMode;
        _crop = CropRegion.FromSettings(_settings);
        _pump.Crop = _crop;
        AspectLockBox.IsChecked = _settings.LockAspect;
        CropEnabledBox.IsChecked = _crop.IsValid;
        UpdateCropInfo();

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
        StateChanged += OnWindowStateChanged;
        Closing += OnClosing;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_settings.AutoStart) StartReceiver();
    }

    private void OnWindowStateChanged(object? sender, EventArgs e)
    {
        Volatile.Write(ref _previewEnabled, WindowState == WindowState.Minimized ? 0 : 1);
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

    private void OnFrame(byte[] frame, byte[] jpeg, int sourceWidth, int sourceHeight, double fps)
    {
        // The DirectShow pipe keeps running while minimized; skip the redundant
        // WPF JPEG decode and preview dispatch to save CPU for camera consumers.
        if (Volatile.Read(ref _previewEnabled) == 0) return;

        long now = Environment.TickCount64;
        if (now - Interlocked.Read(ref _lastPreviewTick) < 100) return; // ~10 fps preview
        Interlocked.Exchange(ref _lastPreviewTick, now);

        _ = Dispatcher.BeginInvoke(() =>
        {
            try
            {
                Preview.Source = DecodePreview(jpeg);
                _sourceWidth = sourceWidth;
                _sourceHeight = sourceHeight;
                Placeholder.Visibility = Visibility.Collapsed;

                Stats.Text =
                    $"{FrameProtocol.Width}×{FrameProtocol.Height} · {fps:0} fps · " +
                    $"phone {sourceWidth}×{sourceHeight} · {_pipeServer.ConnectedClients} camera client(s)";
                Status.Text = $"Streaming from a {sourceWidth}×{sourceHeight} phone screen.";

                RedrawOverlay();
            }
            catch (Exception ex)
            {
                Status.Text = "Preview error: " + ex.Message;
            }
        });
    }

    private static BitmapImage DecodePreview(byte[] jpeg)
    {
        using var stream = new MemoryStream(jpeg, writable: false);
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
        image.StreamSource = stream;
        image.EndInit();
        image.Freeze();
        return image;
    }

    // ---- Framing overlay --------------------------------------------------

    private bool TryGetImageRect(out Rect rect)
    {
        rect = Rect.Empty;
        if (_sourceWidth <= 0 || _sourceHeight <= 0 || Preview.Source == null) return false;

        // The Image element does not necessarily fill the canvas (it can be
        // auto-sized to the fitted picture), so translate its own bounds into
        // overlay coordinates instead of assuming a letterboxed full-size cell.
        double width = Preview.ActualWidth;
        double height = Preview.ActualHeight;
        if (width < 1 || height < 1) return false;

        Point origin;
        try
        {
            origin = Preview.TranslatePoint(new Point(0, 0), PreviewOverlay);
        }
        catch (InvalidOperationException)
        {
            return false; // not in the same visual tree yet
        }

        double scale = Math.Min(width / _sourceWidth, height / _sourceHeight);
        double drawnWidth = _sourceWidth * scale;
        double drawnHeight = _sourceHeight * scale;
        rect = new Rect(origin.X + (width - drawnWidth) / 2,
                        origin.Y + (height - drawnHeight) / 2,
                        drawnWidth, drawnHeight);
        return true;
    }

    private static Rect MakeRect(Point a, Point b)
    {
        return new Rect(
            Math.Min(a.X, b.X),
            Math.Min(a.Y, b.Y),
            Math.Abs(a.X - b.X),
            Math.Abs(a.Y - b.Y));
    }

    private void RedrawOverlay()
    {
        if (!TryGetImageRect(out var imageRect))
        {
            CropShade.Visibility = Visibility.Collapsed;
            CropBorder.Visibility = Visibility.Collapsed;
            return;
        }

        Rect selection;
        if (_dragging)
        {
            selection = MakeRect(_dragStart, _dragCurrent);
        }
        else if (_crop.IsValid)
        {
            selection = new Rect(
                imageRect.X + _crop.X * imageRect.Width,
                imageRect.Y + _crop.Y * imageRect.Height,
                _crop.Width * imageRect.Width,
                _crop.Height * imageRect.Height);
        }
        else
        {
            CropShade.Visibility = Visibility.Collapsed;
            CropBorder.Visibility = Visibility.Collapsed;
            return;
        }

        var full = new Rect(0, 0, PreviewOverlay.ActualWidth, PreviewOverlay.ActualHeight);
        CropShade.Data = new CombinedGeometry(
            GeometryCombineMode.Exclude,
            new RectangleGeometry(full),
            new RectangleGeometry(selection));
        CropShade.Visibility = Visibility.Visible;

        Canvas.SetLeft(CropBorder, selection.X);
        Canvas.SetTop(CropBorder, selection.Y);
        CropBorder.Width = Math.Max(1, selection.Width);
        CropBorder.Height = Math.Max(1, selection.Height);
        CropBorder.Visibility = Visibility.Visible;
    }

    private Point ConstrainToImage(Point point, Rect imageRect)
    {
        double x = Math.Clamp(point.X, imageRect.Left, imageRect.Right);
        double y = Math.Clamp(point.Y, imageRect.Top, imageRect.Bottom);
        if (AspectLockBox.IsChecked != true) return new Point(x, y);

        const double ratio = 16.0 / 9.0;
        double x0 = _dragStart.X;
        double y0 = _dragStart.Y;
        double dx = x - x0;
        double dy = y - y0;

        double width = Math.Abs(dx);
        double height = Math.Abs(dy);
        if (width < 1 && height < 1) return new Point(x0, y0);

        if (width / Math.Max(height, 1) > ratio) height = width / ratio;
        else width = height * ratio;

        double maxWidth = dx >= 0 ? imageRect.Right - x0 : x0 - imageRect.Left;
        double maxHeight = dy >= 0 ? imageRect.Bottom - y0 : y0 - imageRect.Top;
        double factor = Math.Min(1.0, Math.Min(maxWidth / width, maxHeight / height));
        width *= factor;
        height *= factor;

        return new Point(x0 + (dx < 0 ? -width : width),
                         y0 + (dy < 0 ? -height : height));
    }

    private void Preview_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        RedrawOverlay();
    }

    private void PreviewOverlay_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (!TryGetImageRect(out var imageRect)) return;

        var point = e.GetPosition(PreviewOverlay);
        _dragStart = new Point(
            Math.Clamp(point.X, imageRect.Left, imageRect.Right),
            Math.Clamp(point.Y, imageRect.Top, imageRect.Bottom));
        _dragCurrent = _dragStart;
        _dragging = true;
        PreviewOverlay.CaptureMouse();
        RedrawOverlay();
        e.Handled = true;
    }

    private void PreviewOverlay_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_dragging || !TryGetImageRect(out var imageRect)) return;
        _dragCurrent = ConstrainToImage(e.GetPosition(PreviewOverlay), imageRect);
        RedrawOverlay();
        e.Handled = true;
    }

    private void PreviewOverlay_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_dragging) return;

        _dragging = false;
        PreviewOverlay.ReleaseMouseCapture();

        if (TryGetImageRect(out var imageRect))
        {
            var selection = MakeRect(_dragStart, _dragCurrent);
            if (selection.Width >= 16 && selection.Height >= 16)
            {
                _crop = new CropRegion(
                    true,
                    (selection.X - imageRect.X) / imageRect.Width,
                    (selection.Y - imageRect.Y) / imageRect.Height,
                    selection.Width / imageRect.Width,
                    selection.Height / imageRect.Height);
                _pump.Crop = _crop;
                CropEnabledBox.IsChecked = true;
                UpdateCropInfo();
                SaveCrop();
            }
        }

        RedrawOverlay();
        e.Handled = true;
    }

    private void CropEnabled_Changed(object sender, RoutedEventArgs e)
    {
        if (_pump == null) return;

        if (CropEnabledBox.IsChecked == true)
        {
            _crop = new CropRegion(true, _crop.X, _crop.Y, _crop.Width, _crop.Height);
        }
        else
        {
            // Keep the last selection so re-enabling restores it.
            _crop = new CropRegion(false, _crop.X, _crop.Y, _crop.Width, _crop.Height);
        }

        _pump.Crop = _crop;
        UpdateCropInfo();
        SaveCrop();
        RedrawOverlay();
    }

    private void AspectLock_Changed(object sender, RoutedEventArgs e)
    {
        if (_pump == null) return;
        _settings.LockAspect = AspectLockBox.IsChecked == true;
        _settings.Save();
    }

    private void ResetCrop_Click(object sender, RoutedEventArgs e)
    {
        _crop = CropRegion.Full;
        CropEnabledBox.IsChecked = false;
        _pump.Crop = CropRegion.Full;
        UpdateCropInfo();
        SaveCrop();
        RedrawOverlay();
    }

    private void UpdateCropInfo()
    {
        CropInfo.Text = !_crop.Enabled
            ? "Crop: full screen"
            : $"Crop: {_crop.Width * 100:0}% × {_crop.Height * 100:0}% " +
              $"at {_crop.X * 100:0}%, {_crop.Y * 100:0}%";
    }

    private void SaveCrop()
    {
        _crop.CopyTo(_settings);
        _settings.LockAspect = AspectLockBox.IsChecked == true;
        _settings.Save();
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

    private async void InstallPerUser_Click(object sender, RoutedEventArgs e)
    {
        if (!DriverInstaller.DllExists)
        {
            DriverStatus.Text = "VirtualCam.dll is missing. Use the full release package.";
            return;
        }

        DriverStatus.Text = "Pointing the camera at this copy…";
        var result = await Task.Run(DriverInstaller.InstallPerUser);
        DriverStatus.Text = result.message;
        UpdateDriverStatus();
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
        DriverStatus.Text = DriverInstaller.MachineWideRegistered()
            ? "Removing the camera (administrator approval may be required)…"
            : "Removing the camera…";
        var result = await Task.Run(DriverInstaller.Remove);
        DriverStatus.Text = result.message;
        UpdateDriverStatus();
    }

    private void UpdateDriverStatus()
    {
        if (!DriverInstaller.DllExists)
        {
            DriverStatus.Text = "Driver not bundled (VirtualCam.dll missing).";
            InstallDriverButton.IsEnabled = false;
            RepairDriverButton.IsEnabled = false;
            RemoveDriverButton.IsEnabled = false;
            return;
        }

        InstallDriverButton.IsEnabled = true;
        RepairDriverButton.IsEnabled = true;
        RemoveDriverButton.IsEnabled = true;

        if (DriverInstaller.IsInstalled())
        {
            DriverStatus.Text = "Installed — choose “Phone Screen Webcam” in any camera picker.";
        }
        else if (DriverInstaller.IsRegisteredElsewhere())
        {
            DriverStatus.Text = "Registered from another folder. Click Repair for this user, or reinstall (admin).";
        }
        else
        {
            DriverStatus.Text = "Not installed yet. Click Install camera (admin) for a one-time setup.";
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
        // SelectionChanged also fires with -1 while the template is rebuilt.
        if (_pump == null || FitModeBox.SelectedIndex < 0) return;
        bool fill = FitModeBox.SelectedIndex == 1;
        _pump.FitMode = fill ? FitMode.Fill : FitMode.Fit;
        _settings.FitMode = fill ? "Fill" : "Fit";
        _settings.Save();
    }

    private void LowPowerMode_Changed(object sender, RoutedEventArgs e)
    {
        if (_pump == null || LowPowerModeBox == null) return;
        bool enabled = LowPowerModeBox.IsChecked == true;
        _pump.LowPowerMode = enabled;
        _settings.LowPowerMode = enabled;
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
        _settings.LowPowerMode = LowPowerModeBox.IsChecked == true;
        SaveCrop();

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
