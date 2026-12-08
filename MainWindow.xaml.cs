using System.Net;
using System.Net.Sockets;
using System.Buffers.Binary;
using System.Windows;
using System.Windows.Media.Imaging;

namespace PhoneScreenWebcam;

public partial class MainWindow : Window
{
 private TcpListener? listener;
 private CancellationTokenSource? cancel;
 private readonly MjpegServer mjpeg = new(8090);
 private byte[]? latest;
 public MainWindow() { InitializeComponent(); mjpeg.Start(()=>Volatile.Read(ref latest)); }

 private void Start_Click(object sender,RoutedEventArgs e)
 {
  if(listener is not null) { StopReceiver(); return; }
  if(!int.TryParse(PortBox.Text,out int port) || port<1 || port>65535) { Status.Text="Invalid port."; return; }
  try {
   cancel=new CancellationTokenSource(); listener=new TcpListener(IPAddress.Any,port); listener.Start();
   StartButton.Content="Stop receiver"; Status.Text=$"Listening on port {port}. Enter this PC's LAN IP in Android.";
   _=AcceptLoop(cancel.Token);
  } catch(Exception ex) { Status.Text=ex.Message; listener=null; }
 }
 private async Task AcceptLoop(CancellationToken token)
 {
  try { while(!token.IsCancellationRequested && listener is not null) { var c=await listener.AcceptTcpClientAsync(token); _=Task.Run(()=>Handle(c,token),token); } }
  catch(OperationCanceledException){} catch(ObjectDisposedException){}
  catch(Exception ex){Dispatcher.Invoke(()=>Status.Text=ex.Message);}
 }
 private async Task Handle(TcpClient client,CancellationToken token)
 {
  using(client) using(var stream=client.GetStream()) {
   client.NoDelay=true; Dispatcher.Invoke(()=>Status.Text=$"Phone connected: {client.Client.RemoteEndPoint}");
   var header=new byte[4];
   try {
    while(!token.IsCancellationRequested) {
     await ReadFully(stream,header,token);
     int size=BinaryPrimitives.ReadInt32BigEndian(header);
     if(size<4 || size>8*1024*1024) throw new InvalidDataException("Invalid frame length");
     var jpeg=new byte[size]; await ReadFully(stream,jpeg,token); Volatile.Write(ref latest,jpeg);
     await Dispatcher.InvokeAsync(()=>{
      try { var bmp=new BitmapImage(); using var ms=new MemoryStream(jpeg); bmp.BeginInit(); bmp.CacheOption=BitmapCacheOption.OnLoad; bmp.StreamSource=ms; bmp.EndInit(); bmp.Freeze(); Preview.Source=bmp; Placeholder.Visibility=Visibility.Collapsed; Status.Text=$"Receiving screen · {bmp.PixelWidth} × {bmp.PixelHeight}"; } catch { }
     });
    }
   } catch(EndOfStreamException){} catch(OperationCanceledException){} catch(Exception ex){Dispatcher.Invoke(()=>Status.Text=$"Stream ended: {ex.Message}");}
  }
 }
 private static async Task ReadFully(NetworkStream s,byte[] b,CancellationToken t) { int p=0; while(p<b.Length){int n=await s.ReadAsync(b.AsMemory(p,b.Length-p),t); if(n==0)throw new EndOfStreamException(); p+=n;} }
 private void StopReceiver() { cancel?.Cancel(); listener?.Stop(); listener=null; cancel?.Dispose(); cancel=null; StartButton.Content="Start receiver"; Status.Text="Stopped."; }
 private void Copy_Click(object sender,RoutedEventArgs e) { Clipboard.SetText(ObsUrl.Text); Status.Text="OBS URL copied."; }
 protected override async void OnClosed(EventArgs e) { StopReceiver(); await mjpeg.DisposeAsync(); base.OnClosed(e); }
}
