#pragma once

#include <streams.h>

#include "VirtualCamPin.h"

// CSource already implements IBaseFilter/IPersist and pin enumeration; this
// class only owns the single output pin.
class VirtualCamFilter : public CSource {
public:
    static CUnknown* WINAPI CreateInstance(LPUNKNOWN pUnk, HRESULT* phr);

private:
    VirtualCamFilter(LPUNKNOWN pUnk, HRESULT* phr);
    ~VirtualCamFilter() override;

    VirtualCamPin* pin_ = nullptr; // lifetime is owned by CSource's pin list
};
