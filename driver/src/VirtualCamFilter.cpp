#include "VirtualCamFilter.h"
#include "ClassFactory.h"
#include "FrameShared.h"

#include <new>

CUnknown* WINAPI VirtualCamFilter::CreateInstance(LPUNKNOWN pUnk, HRESULT* phr) {
    auto* filter = new (std::nothrow) VirtualCamFilter(pUnk, phr);
    if (filter == nullptr) {
        if (phr) *phr = E_OUTOFMEMORY;
        return nullptr;
    }
    if (phr && FAILED(*phr)) {
        delete filter;
        return nullptr;
    }
    return filter;
}

VirtualCamFilter::VirtualCamFilter(LPUNKNOWN pUnk, HRESULT* phr)
    : CSource(VirtualCam::kFriendlyName, pUnk, VirtualCam::kFilterClsid, phr) {
    pin_ = new (std::nothrow) VirtualCamPin(phr, this);
    if (pin_ == nullptr) {
        if (phr) *phr = E_OUTOFMEMORY;
    }
    // On a pin construction failure CSource's destructor owns anything the
    // pin managed to add to the filter's list; do not double-delete it here.
}

VirtualCamFilter::~VirtualCamFilter() = default;
