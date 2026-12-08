using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace PhoneScreenWebcam;

public sealed class MjpegServer : IAsyncDisposable
{
 private readonly int port; private TcpListener? listener; private CancellationTokenSource? cts;
 public MjpegServer(int port)=>this.port=port;
 public void Start(Func<byte[]?> frame)
 {
  cts=new CancellationTokenSource(); listener=new TcpListener(IPAddress.Loopback,port); listener.Start(); _=Accept(frame,cts.Token);
 }
 private async Task Accept(Func<byte[]?> frame,CancellationToken token)
 {
  try { while(!token.IsCancellationRequested) { var c=await listener!.AcceptTcpClientAsync(token); _=Task.Run(()=>Serve(c,frame,token),token); } }
  catch(OperationCanceledException){} catch(ObjectDisposedException){}
 }
 private static async Task Serve(TcpClient c,Func<byte[]?> getFrame,CancellationToken token)
 {
  using(c) using(var s=c.GetStream()) {
   try {
    var req=new byte[2048]; int n=await s.ReadAsync(req,token); var line=Encoding.ASCII.GetString(req,0,n);
    if(!line.StartsWith("GET /stream.mjpg",StringComparison.OrdinalIgnoreCase)) {
     string html="<!doctype html><html><body style='margin:0;background:#000;display:grid;place-items:center;height:100vh'><img style='width:100%;height:100%;object-fit:contain' src='/stream.mjpg' /></body></html>";
     string h="HTTP/1.1 200 OK\r\nContent-Type: text/html; charset=utf-8\r\nConnection: close\r\n\r\n"+html;
     await s.WriteAsync(Encoding.UTF8.GetBytes(h),token); return;
    }
    await s.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nCache-Control: no-store\r\nConnection: close\r\nContent-Type: multipart/x-mixed-replace; boundary=frame\r\n\r\n"),token);
    byte[]? previous=null;
    while(!token.IsCancellationRequested && c.Connected) {
     var f=getFrame();
     if(f is not null && !ReferenceEquals(f,previous)) {
      var h=Encoding.ASCII.GetBytes($"--frame\r\nContent-Type: image/jpeg\r\nContent-Length: {f.Length}\r\n\r\n");
      await s.WriteAsync(h,token); await s.WriteAsync(f,token); await s.WriteAsync(Encoding.ASCII.GetBytes("\r\n"),token); previous=f;
     }
     await Task.Delay(25,token);
    }
   } catch(OperationCanceledException){} catch(IOException){} catch(SocketException){}
  }
 }
 public ValueTask DisposeAsync(){cts?.Cancel(); listener?.Stop(); cts?.Dispose(); return ValueTask.CompletedTask;}
}
