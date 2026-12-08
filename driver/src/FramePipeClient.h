#pragma once

#include <windows.h>
#include <atomic>
#include <cstdint>
#include <mutex>
#include <thread>
#include <vector>

// Connects to the receiver's \\.\pipe\PhoneScreenWebcam and keeps the newest
// top-down RGB24 frame. The connection is retried forever, because a consumer
// app (Teams, Zoom, Chrome, ...) can load this filter before the receiver is
// running, or while it is restarting.
class FramePipeClient {
public:
    FramePipeClient();
    ~FramePipeClient();

    FramePipeClient(const FramePipeClient&) = delete;
    FramePipeClient& operator=(const FramePipeClient&) = delete;

    void Start();
    void Stop();

    // Copies the newest complete frame into `out`. Returns false until the
    // first frame has arrived. Safe to call from the streaming thread.
    bool GetLatest(std::vector<uint8_t>& out);

private:
    void ThreadProc();
    bool ReadExact(HANDLE pipe, void* data, DWORD bytes);

    std::thread thread_;
    std::atomic<bool> stopping_{false};
    HANDLE stopEvent_ = nullptr;
    HANDLE readEvent_ = nullptr;

    std::mutex pipeMutex_;
    HANDLE pipe_ = INVALID_HANDLE_VALUE;

    std::mutex frameMutex_;
    std::vector<uint8_t> latest_;
    bool hasFrame_ = false;
};
