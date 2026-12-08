#pragma once

#include <streams.h>
#include <ks.h>
#include <ksproxy.h>

#include <vector>

#include "FramePipeClient.h"

// The single RGB24 output pin. CSourceStream owns the streaming thread and
// the allocator negotiation; FillBuffer just copies the newest frame from the
// receiver (flipping top-down -> bottom-up) or black when nothing is connected.
class VirtualCamPin : public CSourceStream,
                      public IAMStreamConfig,
                      public IKsPropertySet {
public:
    VirtualCamPin(HRESULT* phr, CSource* pFilter);
    ~VirtualCamPin() override;

    DECLARE_IUNKNOWN;
    STDMETHODIMP NonDelegatingQueryInterface(REFIID riid, void** ppv) override;

    // ---- CSourceStream ----
    HRESULT FillBuffer(IMediaSample* pSample) override;
    HRESULT GetMediaType(CMediaType* pmt) override;
    HRESULT CheckMediaType(const CMediaType* pmt) override;
    HRESULT DecideBufferSize(IMemAllocator* pAlloc, ALLOCATOR_PROPERTIES* pProps) override;

    // ---- IKsPropertySet (report PIN_CATEGORY_CAPTURE) ----
    HRESULT STDMETHODCALLTYPE Set(REFGUID PropSet, ULONG Id, LPVOID InstanceData,
                                  ULONG InstanceLength, LPVOID PropertyData, ULONG DataLength) override;
    HRESULT STDMETHODCALLTYPE Get(REFGUID PropSet, ULONG Id, LPVOID InstanceData,
                                  ULONG InstanceLength, LPVOID PropertyData, ULONG DataLength,
                                  ULONG* BytesReturned) override;
    HRESULT STDMETHODCALLTYPE QuerySupported(REFGUID PropSet, ULONG Id, ULONG* pTypeSupport) override;

    // ---- IAMStreamConfig (one fixed format) ----
    HRESULT STDMETHODCALLTYPE SetFormat(AM_MEDIA_TYPE* pmt) override;
    HRESULT STDMETHODCALLTYPE GetFormat(AM_MEDIA_TYPE** ppmt) override;
    HRESULT STDMETHODCALLTYPE GetNumberOfCapabilities(int* piCount, int* piSize) override;
    HRESULT STDMETHODCALLTYPE GetStreamCaps(int iIndex, AM_MEDIA_TYPE** ppmt, BYTE* pSCC) override;

private:
    FramePipeClient pipe_;
    std::vector<uint8_t> scratch_;
    LONGLONG frameIndex_ = 0;
};
