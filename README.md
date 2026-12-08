# Windows Phone Screen Receiver

Receives length-prefixed JPEG frames from the Android MediaProjection app on TCP port 8080. It previews the screen and provides a loopback MJPEG webpage at `http://127.0.0.1:8090/`.

## Build
Install .NET 8 SDK and run:
`dotnet publish ScreenReceiver.csproj -c Release -r win-x64 --self-contained true -o publish`

The included GitHub Actions workflow builds a self-contained Windows x64 artifact.

## Connect
Start receiver; run `ipconfig` to find the PC IPv4 address; allow the app through Windows Firewall; enter that IP and port 8080 in Android.

## Virtual webcam using OBS
Install OBS Studio. Add a Browser Source with URL `http://127.0.0.1:8090/`. Then click **Start Virtual Camera** in OBS. Choose **OBS Virtual Camera** in video-call apps.

This project does not include a custom native Media Foundation camera driver. OBS is the virtual camera bridge.

## MVP limitations
Wi-Fi only. USB/ADB, QR pairing, authentication/encryption, audio, discovery and native standalone virtual camera driver are not implemented.
