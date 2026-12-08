#pragma once

#include <windows.h>
#include <cstdint>

// ---------------------------------------------------------------------------
// Shared contract between the WPF receiver (pipe server) and this DirectShow
// filter (pipe client). Keep these values in sync with:
//   pc/PipeFrameServer.cs  (FrameProtocol)
// ---------------------------------------------------------------------------
namespace VirtualCam {

// {B7A3F1C2-6E4D-4A9B-9C1E-2F5D8A7B3C41}
// Also referenced by pc/DriverInstaller.cs for the "is it installed?" check.
constexpr GUID kFilterClsid =
    {0xB7A3F1C2, 0x6E4D, 0x4A9B, {0x9C, 0x1E, 0x2F, 0x5D, 0x8A, 0x7B, 0x3C, 0x41}};

constexpr wchar_t kFriendlyName[] = L"Phone Screen Webcam";
constexpr wchar_t kPipeName[] = L"\\\\.\\pipe\\PhoneScreenWebcam";

// Fixed output format. The receiver letterboxes/fills the phone screen into
// exactly this size, so the filter never has to negotiate or scale.
constexpr uint32_t kFrameWidth = 1280;
constexpr uint32_t kFrameHeight = 720;
constexpr uint32_t kBytesPerPixel = 3; // RGB24, BGR byte order
constexpr uint32_t kStride = kFrameWidth * kBytesPerPixel;
constexpr uint32_t kFrameBytes = kStride * kFrameHeight;
constexpr LONGLONG kFrameDuration = 333333; // 100 ns units == ~30 fps

constexpr uint32_t kMagic = 0x50535743; // 'PSWC'
constexpr uint32_t kVersion = 1;

#pragma pack(push, 1)
struct FrameHeader {
    uint32_t magic;
    uint32_t version;
    uint32_t width;
    uint32_t height;
    uint32_t stride;
    uint32_t frameBytes;
    uint64_t sequence;
};
#pragma pack(pop)
static_assert(sizeof(FrameHeader) == 32, "FrameHeader must stay 32 bytes");

} // namespace VirtualCam
