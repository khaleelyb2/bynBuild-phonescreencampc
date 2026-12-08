#include "VirtualCamPin.h"
#include "FrameShared.h"

#include <initguid.h>
#include <ks.h>
#include <ksmedia.h>
#include <objbase.h>

#include <algorithm>
#include <cstdlib>
#include <cstring>

VirtualCamPin::VirtualCamPin(HRESULT* phr, CSource* pFilter)
    : CSourceStream(L"VirtualCamPin", phr, pFilter, L"Out") {
    scratch_.resize(VirtualCam::kFrameBytes);
    pipe_.Start();
}

VirtualCamPin::~VirtualCamPin() {
    pipe_.Stop();
}

STDMETHODIMP VirtualCamPin::NonDelegatingQueryInterface(REFIID riid, void** ppv) {
    if (riid == IID_IAMStreamConfig) {
        return GetInterface(static_cast<IAMStreamConfig*>(this), ppv);
    }
    if (riid == IID_IKsPropertySet) {
        return GetInterface(static_cast<IKsPropertySet*>(this), ppv);
    }
    return CSourceStream::NonDelegatingQueryInterface(riid, ppv);
}

HRESULT VirtualCamPin::FillBuffer(IMediaSample* pSample) {
    BYTE* data = nullptr;
    HRESULT hr = pSample->GetPointer(&data);
    if (FAILED(hr) || data == nullptr) return hr;

    const long size = pSample->GetSize();
    if (size < static_cast<long>(VirtualCam::kFrameBytes)) return E_FAIL;

    if (pipe_.GetLatest(scratch_) && scratch_.size() == VirtualCam::kFrameBytes) {
        // The pipe carries top-down BGR24; DirectShow RGB24 with a positive
        // biHeight is bottom-up, so copy the rows in reverse order.
        for (uint32_t y = 0; y < VirtualCam::kFrameHeight; ++y) {
            const size_t src = static_cast<size_t>(VirtualCam::kFrameHeight - 1 - y) * VirtualCam::kStride;
            const size_t dst = static_cast<size_t>(y) * VirtualCam::kStride;
            std::memcpy(data + dst, scratch_.data() + src, VirtualCam::kStride);
        }
    } else {
        std::memset(data, 0, VirtualCam::kFrameBytes);
    }

    pSample->SetActualDataLength(static_cast<long>(VirtualCam::kFrameBytes));

    REFERENCE_TIME start = frameIndex_ * VirtualCam::kFrameDuration;
    REFERENCE_TIME end = start + VirtualCam::kFrameDuration;
    pSample->SetTime(&start, &end);
    pSample->SetSyncPoint(TRUE);
    ++frameIndex_;

    // CSourceStream's worker loop has no built-in frame pacing here.
    Sleep(33);
    return S_OK;
}

HRESULT VirtualCamPin::GetMediaType(CMediaType* pmt) {
    auto* vih = reinterpret_cast<VIDEOINFOHEADER*>(pmt->AllocFormatBuffer(sizeof(VIDEOINFOHEADER)));
    if (vih == nullptr) return E_OUTOFMEMORY;
    ZeroMemory(vih, sizeof(VIDEOINFOHEADER));

    vih->AvgTimePerFrame = VirtualCam::kFrameDuration;
    vih->bmiHeader.biSize = sizeof(BITMAPINFOHEADER);
    vih->bmiHeader.biWidth = static_cast<LONG>(VirtualCam::kFrameWidth);
    vih->bmiHeader.biHeight = static_cast<LONG>(VirtualCam::kFrameHeight); // positive == bottom-up
    vih->bmiHeader.biPlanes = 1;
    vih->bmiHeader.biBitCount = 24;
    vih->bmiHeader.biCompression = BI_RGB;
    vih->bmiHeader.biSizeImage = VirtualCam::kFrameBytes;

    pmt->SetType(&MEDIATYPE_Video);
    pmt->SetSubtype(&MEDIASUBTYPE_RGB24);
    pmt->SetFormatType(&FORMAT_VideoInfo);
    pmt->SetTemporalCompression(FALSE);
    pmt->SetSampleSize(VirtualCam::kFrameBytes);
    return S_OK;
}

HRESULT VirtualCamPin::CheckMediaType(const CMediaType* pmt) {
    if (*pmt->Type() != MEDIATYPE_Video) return S_FALSE;
    if (*pmt->Subtype() != MEDIASUBTYPE_RGB24) return S_FALSE;
    if (*pmt->FormatType() != FORMAT_VideoInfo) return S_FALSE;

    auto* vih = reinterpret_cast<VIDEOINFOHEADER*>(pmt->Format());
    if (vih == nullptr) return S_FALSE;
    if (vih->bmiHeader.biWidth != static_cast<LONG>(VirtualCam::kFrameWidth)) return S_FALSE;
    if (std::abs(vih->bmiHeader.biHeight) != static_cast<LONG>(VirtualCam::kFrameHeight)) return S_FALSE;
    if (vih->bmiHeader.biBitCount != 24) return S_FALSE;
    return S_OK;
}

HRESULT VirtualCamPin::DecideBufferSize(IMemAllocator* pAlloc, ALLOCATOR_PROPERTIES* pProps) {
    pProps->cBuffers = 2;
    pProps->cbBuffer = static_cast<long>(VirtualCam::kFrameBytes);

    ALLOCATOR_PROPERTIES actual{};
    HRESULT hr = pAlloc->SetProperties(pProps, &actual);
    if (FAILED(hr)) return hr;
    if (actual.cbBuffer < pProps->cbBuffer) return E_FAIL;
    return S_OK;
}

// ---- IKsPropertySet -------------------------------------------------------

HRESULT STDMETHODCALLTYPE VirtualCamPin::Set(REFGUID, ULONG, LPVOID, ULONG, LPVOID, ULONG) {
    return E_NOTIMPL;
}

HRESULT STDMETHODCALLTYPE VirtualCamPin::Get(REFGUID PropSet, ULONG Id, LPVOID, ULONG,
                                             LPVOID PropertyData, ULONG DataLength,
                                             ULONG* BytesReturned) {
    if (PropSet != AMPROPSETID_Pin) return E_PROP_SET_UNSUPPORTED;
    if (Id != AMPROPERTY_PIN_CATEGORY) return E_PROP_ID_UNSUPPORTED;
    if (DataLength < sizeof(GUID)) return E_UNEXPECTED;
    *static_cast<GUID*>(PropertyData) = PIN_CATEGORY_CAPTURE;
    if (BytesReturned) *BytesReturned = sizeof(GUID);
    return S_OK;
}

HRESULT STDMETHODCALLTYPE VirtualCamPin::QuerySupported(REFGUID PropSet, ULONG Id, ULONG* pTypeSupport) {
    if (PropSet != AMPROPSETID_Pin) return E_PROP_SET_UNSUPPORTED;
    if (Id != AMPROPERTY_PIN_CATEGORY) return E_PROP_ID_UNSUPPORTED;
    if (pTypeSupport) *pTypeSupport = KSPROPERTY_SUPPORT_GET;
    return S_OK;
}

// ---- IAMStreamConfig ------------------------------------------------------

HRESULT STDMETHODCALLTYPE VirtualCamPin::SetFormat(AM_MEDIA_TYPE* pmt) {
    if (pmt == nullptr) return E_POINTER;
    CMediaType cmt(*pmt);
    return CheckMediaType(&cmt) == S_OK ? S_OK : E_FAIL;
}

HRESULT STDMETHODCALLTYPE VirtualCamPin::GetFormat(AM_MEDIA_TYPE** ppmt) {
    if (ppmt == nullptr) return E_POINTER;
    CMediaType cmt;
    HRESULT hr = GetMediaType(&cmt);
    if (FAILED(hr)) return hr;
    *ppmt = CreateMediaType(&cmt);
    return *ppmt ? S_OK : E_OUTOFMEMORY;
}

HRESULT STDMETHODCALLTYPE VirtualCamPin::GetNumberOfCapabilities(int* piCount, int* piSize) {
    if (piCount == nullptr || piSize == nullptr) return E_POINTER;
    *piCount = 1;
    *piSize = sizeof(VIDEO_STREAM_CONFIG_CAPS);
    return S_OK;
}

HRESULT STDMETHODCALLTYPE VirtualCamPin::GetStreamCaps(int iIndex, AM_MEDIA_TYPE** ppmt, BYTE* pSCC) {
    if (iIndex != 0 || ppmt == nullptr || pSCC == nullptr) return S_FALSE;

    HRESULT hr = GetFormat(ppmt);
    if (FAILED(hr)) return hr;

    VIDEO_STREAM_CONFIG_CAPS caps{};
    caps.guid = FORMAT_VideoInfo;
    caps.VideoStandard = AnalogVideo_None;
    caps.InputSize.cx = static_cast<LONG>(VirtualCam::kFrameWidth);
    caps.InputSize.cy = static_cast<LONG>(VirtualCam::kFrameHeight);
    caps.MinCroppingSize = caps.MaxCroppingSize = caps.InputSize;
    caps.CropGranularityX = caps.CropGranularityY = 1;
    caps.MinOutputSize = caps.MaxOutputSize = caps.InputSize;
    caps.OutputGranularityX = caps.OutputGranularityY = 1;
    caps.MinFrameInterval = caps.MaxFrameInterval = VirtualCam::kFrameDuration;
    caps.MinBitsPerSecond = caps.MaxBitsPerSecond =
        static_cast<LONG>(VirtualCam::kFrameBytes) * 8 * 30;

    std::memcpy(pSCC, &caps, sizeof(caps));
    return S_OK;
}
