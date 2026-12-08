#include "ClassFactory.h"
#include "VirtualCamFilter.h"
#include "FrameShared.h"

#include <atomic>
#include <new>

namespace {
std::atomic<LONG> g_lockCount{0};
}

ClassFactory::ClassFactory() = default;

HRESULT STDMETHODCALLTYPE ClassFactory::QueryInterface(REFIID riid, void** ppv) {
    if (ppv == nullptr) return E_POINTER;
    if (riid == IID_IUnknown || riid == IID_IClassFactory) {
        *ppv = static_cast<IClassFactory*>(this);
        AddRef();
        return S_OK;
    }
    *ppv = nullptr;
    return E_NOINTERFACE;
}

ULONG STDMETHODCALLTYPE ClassFactory::AddRef() {
    return static_cast<ULONG>(InterlockedIncrement(&refs_));
}

ULONG STDMETHODCALLTYPE ClassFactory::Release() {
    LONG refs = InterlockedDecrement(&refs_);
    if (refs == 0) delete this;
    return static_cast<ULONG>(refs);
}

HRESULT STDMETHODCALLTYPE ClassFactory::CreateInstance(IUnknown* pUnkOuter, REFIID riid, void** ppv) {
    if (ppv == nullptr) return E_POINTER;
    *ppv = nullptr;
    if (pUnkOuter != nullptr) return CLASS_E_NOAGGREGATION;

    HRESULT hr = S_OK;
    CUnknown* punk = VirtualCamFilter::CreateInstance(pUnkOuter, &hr);
    if (punk == nullptr) return FAILED(hr) ? hr : E_FAIL;

    punk->NonDelegatingAddRef();
    hr = punk->NonDelegatingQueryInterface(riid, ppv);
    punk->NonDelegatingRelease();
    return hr;
}

HRESULT STDMETHODCALLTYPE ClassFactory::LockServer(BOOL fLock) {
    if (fLock) g_lockCount.fetch_add(1, std::memory_order_relaxed);
    else g_lockCount.fetch_sub(1, std::memory_order_relaxed);
    return S_OK;
}

STDAPI DllGetClassObject(REFCLSID rclsid, REFIID riid, LPVOID* ppv) {
    if (ppv == nullptr) return E_POINTER;
    if (!IsEqualCLSID(rclsid, VirtualCam::kFilterClsid)) return CLASS_E_CLASSNOTAVAILABLE;

    auto* factory = new (std::nothrow) ClassFactory();
    if (factory == nullptr) return E_OUTOFMEMORY;

    HRESULT hr = factory->QueryInterface(riid, ppv);
    factory->Release();
    return hr;
}

STDAPI DllCanUnloadNow() {
    const bool idle = CBaseObject::ObjectsActive() == 0 &&
                      g_lockCount.load(std::memory_order_relaxed) == 0;
    return idle ? S_OK : S_FALSE;
}
