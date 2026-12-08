#include "FramePipeClient.h"
#include "FrameShared.h"

FramePipeClient::FramePipeClient() = default;

FramePipeClient::~FramePipeClient() {
    Stop();
}

void FramePipeClient::Start() {
    if (thread_.joinable()) return;
    stopEvent_ = CreateEventW(nullptr, TRUE, FALSE, nullptr);
    readEvent_ = CreateEventW(nullptr, TRUE, FALSE, nullptr);
    if (!stopEvent_ || !readEvent_) return;
    thread_ = std::thread(&FramePipeClient::ThreadProc, this);
}

void FramePipeClient::Stop() {
    stopping_.store(true);
    if (stopEvent_) SetEvent(stopEvent_);
    {
        std::lock_guard<std::mutex> lock(pipeMutex_);
        if (pipe_ != INVALID_HANDLE_VALUE) {
            // Wake a pending overlapped ReadFile so ThreadProc can exit.
            CancelIoEx(pipe_, nullptr);
        }
    }
    if (thread_.joinable()) thread_.join();
    if (readEvent_) { CloseHandle(readEvent_); readEvent_ = nullptr; }
    if (stopEvent_) { CloseHandle(stopEvent_); stopEvent_ = nullptr; }
}

bool FramePipeClient::GetLatest(std::vector<uint8_t>& out) {
    std::lock_guard<std::mutex> lock(frameMutex_);
    if (!hasFrame_ || latest_.size() != VirtualCam::kFrameBytes) return false;
    out = latest_;
    return true;
}

bool FramePipeClient::ReadExact(HANDLE pipe, void* data, DWORD bytes) {
    auto* cursor = static_cast<BYTE*>(data);
    DWORD total = 0;
    while (total < bytes && !stopping_.load()) {
        OVERLAPPED ov{};
        ov.hEvent = readEvent_;
        ResetEvent(readEvent_);

        BOOL ok = ReadFile(pipe, cursor + total, bytes - total, nullptr, &ov);
        DWORD got = 0;
        if (ok) {
            if (!GetOverlappedResult(pipe, &ov, &got, FALSE)) return false;
        } else {
            DWORD err = GetLastError();
            if (err != ERROR_IO_PENDING) return false;
            HANDLE waits[2] = {readEvent_, stopEvent_};
            DWORD wait = WaitForMultipleObjects(2, waits, FALSE, INFINITE);
            if (wait != WAIT_OBJECT_0) return false;
            if (!GetOverlappedResult(pipe, &ov, &got, FALSE)) return false;
        }
        if (got == 0) return false;
        total += got;
    }
    return total == bytes;
}

void FramePipeClient::ThreadProc() {
    while (!stopping_.load()) {
        // Wait for the receiver's pipe to exist, then connect.
        if (!WaitNamedPipeW(VirtualCam::kPipeName, 1000)) {
            Sleep(200);
            continue;
        }
        HANDLE pipe = CreateFileW(VirtualCam::kPipeName, GENERIC_READ, 0, nullptr,
                                  OPEN_EXISTING, FILE_FLAG_OVERLAPPED, nullptr);
        if (pipe == INVALID_HANDLE_VALUE) {
            Sleep(200);
            continue;
        }

        {
            std::lock_guard<std::mutex> lock(pipeMutex_);
            pipe_ = pipe;
        }

        while (!stopping_.load()) {
            VirtualCam::FrameHeader header{};
            if (!ReadExact(pipe, &header, sizeof(header))) break;

            const bool valid =
                header.magic == VirtualCam::kMagic &&
                header.version == VirtualCam::kVersion &&
                header.width == VirtualCam::kFrameWidth &&
                header.height == VirtualCam::kFrameHeight &&
                header.stride == VirtualCam::kStride &&
                header.frameBytes == VirtualCam::kFrameBytes;
            if (!valid) break;

            std::vector<uint8_t> frame(VirtualCam::kFrameBytes);
            if (!ReadExact(pipe, frame.data(), VirtualCam::kFrameBytes)) break;

            {
                std::lock_guard<std::mutex> lock(frameMutex_);
                latest_ = std::move(frame);
                hasFrame_ = true;
            }
        }

        {
            std::lock_guard<std::mutex> lock(pipeMutex_);
            CloseHandle(pipe);
            pipe_ = INVALID_HANDLE_VALUE;
        }
        // Loop back and reconnect if the receiver restarted.
    }
}
