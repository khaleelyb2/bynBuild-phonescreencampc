# Phone Screen Webcam — Windows receiver

Turns an Android phone's **screen** into a normal Windows camera. The phone
streams JPEG frames to this app, which exposes them as a native DirectShow
camera named **Phone Screen Webcam**, so Zoom, Teams, Chrome, Discord, OBS and
most other apps can pick it like a real webcam. No OBS or other third-party
tool is required.

## Architecture

```
Android (MediaProjection)             Windows receiver
┌───────────────────────┐   TCP 8080  ┌───────────────────────────────┐
│ JPEG frames,          │ ──────────► │ FramePump                     │
│ length-prefixed       │   USB (adb) │  decode + scale to 1280×720   │
└───────────────────────┘   or Wi-Fi  │  ├─ preview (WPF)             │
                                      │  ├─ MJPEG http://127.0.0.1:8090│
                                      │  └─ named pipe                │
                                      │      \\.\pipe\PhoneScreenWebcam│
                                      │            │                  │
                                      │            ▼                  │
                                      │  VirtualCam.dll (DirectShow)  │
                                      │  "Phone Screen Webcam"        │
                                      └───────────────────────────────┘
```

The camera format is fixed at **1280×720 RGB24, 30 fps**. The receiver
letterboxes (*Fit*) or crops (*Fill*) the phone screen into that frame, so no
format negotiation is required between the receiver and the driver. **Low-power
mode** limits frame processing and preview updates to about 15 fps while the
DirectShow camera continues to provide its 30 fps format by repeating the
latest frame. A **crop region** can be dragged on the preview to send only part
of the phone screen. The named pipe carries a 32-byte header followed by one
top-down BGR24 frame; the driver flips each frame to the bottom-up layout
DirectShow expects. Enable **Low-power mode (about 15 fps)** in the Output
section of the app to reduce CPU usage on slower PCs; the option is saved
between launches. You can also minimize the receiver window while using the
camera in another app. The camera stream keeps running, while the receiver skips
decoding and drawing its local preview until the window is restored.

Multiple programs can open the camera at the same time. Slow consumers drop
frames instead of stalling the phone. A newly opened camera is seeded with the
newest frame, so it never starts black on a still phone screen. When no
application has the camera open, the receiver composes only about once a second
instead of every frame, which keeps idle CPU low.

## USB (recommended)

USB uses `adb reverse`, so the phone talks to `127.0.0.1:8080` over the cable.
No Wi-Fi, no firewall rule, no IP address.

1. On the phone: **Settings → About phone → tap Build number 7×**, then
   **Developer options → USB debugging**.
2. Connect USB and tap **Allow** on the debugging prompt (check *Always allow*).
3. In this app choose **USB** and click **Set up USB (ADB reverse)**.
4. In the Android app choose **USB** and press **Start screen sharing**.

`adb.exe` is found via `ANDROID_HOME`, `ANDROID_SDK_ROOT`, the default
`%LOCALAPPDATA%\Android\Sdk\platform-tools` path, a `platform-tools` folder
next to the app, or `PATH`. If adb is missing, install Android SDK
Platform-Tools.

`adb reverse` must be re-applied after reconnecting the cable or restarting
the adb server; just click **Set up USB** again.

## Wi-Fi / LAN (optional)

1. Choose **Wi-Fi / LAN** in the Windows app; it shows the PC's IPv4 address.
2. Allow the app through Windows Firewall when prompted (TCP 8080, UDP 8099).
3. In the Android app choose **Wi-Fi / LAN**, press **Find PC** or type the
   address, then **Start screen sharing**.

Both devices must be on the same network. Some networks isolate clients
(guest Wi-Fi / AP isolation), which blocks this mode — use USB instead.

## Install the camera driver

The release package contains `PhoneScreenWebcam.exe` and `VirtualCam.dll`.
Run the app and click **Install camera (admin)**. Windows asks for
administrator approval; the driver registers itself under
`HKLM\Software\Classes\CLSID` and in the DirectShow *VideoInputDevice*
category. This is a one-time step.

**Repair for this user (no admin)** writes only the per-user
`InProcServer32` override for the existing device entry. Use it to point a
stale install at this copy without a UAC prompt. It refuses to run on a PC
that has never had the admin install, because a per-user device category
entry would hide every other camera from DirectShow.

After installation, **Phone Screen Webcam** appears in the camera picker.
**Restart apps that were already open** so they re-enumerate devices. Click
**Remove camera (admin)** to unregister it.

The driver is x64 only. 32-bit applications cannot load it.

> **Updating from an earlier build?** Early builds wrote the wrong
> `InProcServer32` path (`regsvr32.exe`). The camera still appeared in device
> lists, but browsers and other real consumers hung while opening it. Click
> **Install camera (admin)** with this build (or **Repair for this user** if
> the device entry already exists), then restart the browser.

## Framing (crop)

Use the preview to choose exactly what the webcam shows:

1. Drag a rectangle on the preview. The area outside it is dimmed.
2. **Lock new selections to 16:9** keeps the crop suitable for a webcam frame.
3. **Fit** shows the whole selection with black bars if needed; **Fill** crops
   it further to fill 1280×720.
4. **Reset crop** returns to the full phone screen.

The crop is stored in `%LOCALAPPDATA%\PhoneScreenWebcam\settings.json` and is
applied to the native camera output. The MJPEG fallback for OBS still shows the
full, uncropped phone screen.

## OBS fallback

If you prefer OBS Virtual Camera, add a Browser Source pointing at
`http://127.0.0.1:8090/` and start OBS Virtual Camera. This bypasses the
native driver.

## Build

GitHub Actions (`.github/workflows/build-windows.yml`) builds everything on
`windows-latest` and uploads `phone-screen-webcam-windows-x64.zip`:

1. CMake + MSVC builds `driver/` → `VirtualCam.dll` (Vendored MIT DirectShow
   base classes live in `driver/third_party/baseclasses`).
2. `dotnet publish` builds the self-contained x64 WPF app.
3. The driver DLL is copied next to the executable and zipped.

Locally you need Visual Studio 2022 with the Windows SDK, CMake, and the
.NET 8 SDK:

```powershell
cmake -S driver -B driver/build -A x64
cmake --build driver/build --config Release
dotnet publish ScreenReceiver.csproj -c Release -r win-x64 --self-contained true -o publish
Copy-Item (Get-ChildItem driver/build -Recurse -Filter VirtualCam.dll | Select-Object -First 1).FullName publish/
```

## Troubleshooting

| Symptom | Fix |
| --- | --- |
| *No Android device found* | Enable USB debugging, unlock the phone, accept the prompt, run `adb devices`. |
| *unauthorized* | Tap **Allow** on the phone; revoke USB debugging authorizations and reconnect if it never appears. |
| Black frame / "no signal" | The Android app isn't connected or screen-capture permission was revoked. Restart it and approve the prompt. |
| Camera missing in an app | Install the driver, then fully restart the app. Windows 11's built-in **Camera** app only supports Media Foundation devices and will not list this DirectShow filter. |
| Camera name appears but the browser preview spins forever | Reinstall the driver with the current build, then fully quit and reopen the browser (check Task Manager for leftover `msedge.exe` / `chrome.exe`). |
| Preview works, but the browser shows black | Start screen sharing in the Android app, and make sure the crop is not pointing outside the captured area. |
| Works in Chrome, not in Teams | Make sure Teams is 64-bit and was restarted after driver install. |
| Wi-Fi doesn't connect | Check both devices are on the same subnet, allow TCP 8080 in the firewall, try USB. |
| Find PC fails | Allow UDP 8099 inbound; some routers block broadcast. Type the IP manually. |
| USB stops after reconnect | Click **Set up USB** again to restore `adb reverse`. |

## Limitations

- Phone screen only (no phone camera or microphone).
- Fixed 1280×720 RGB24 output at roughly 30 fps.
- x64 applications only (32-bit consumers cannot load the filter).
- DRM-protected / secure windows may appear black — Android prevents capture.
- The DirectShow filter is intended for local use; there is no authentication
  or encryption on the TCP stream. Run it on a trusted network.
