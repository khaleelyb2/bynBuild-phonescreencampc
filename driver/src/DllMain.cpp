#include <windows.h>
#include <dshow.h>
#include <uuids.h>

#include <string>

#include "FrameShared.h"

namespace {

std::wstring ClsidKeyPath() {
    wchar_t clsid[64]{};
    StringFromGUID2(VirtualCam::kFilterClsid, clsid, 64);
    return std::wstring(L"Software\\Classes\\CLSID\\") + clsid;
}

bool WriteString(HKEY root, const std::wstring& subkey, const wchar_t* name, const wchar_t* value) {
    HKEY key = nullptr;
    if (RegCreateKeyExW(root, subkey.c_str(), 0, nullptr, 0, KEY_WRITE, nullptr, &key, nullptr)
        != ERROR_SUCCESS) {
        return false;
    }
    const DWORD bytes = static_cast<DWORD>((wcslen(value) + 1) * sizeof(wchar_t));
    const LONG result = RegSetValueExW(key, name, 0, REG_SZ,
                                       reinterpret_cast<const BYTE*>(value), bytes);
    RegCloseKey(key);
    return result == ERROR_SUCCESS;
}

} // namespace

BOOL WINAPI DllMain(HINSTANCE instance, DWORD reason, LPVOID) {
    if (reason == DLL_PROCESS_ATTACH) {
        DisableThreadLibraryCalls(instance);
    }
    return TRUE;
}

STDAPI DllRegisterServer() {
    wchar_t modulePath[MAX_PATH]{};
    if (GetModuleFileNameW(GetModuleHandleW(nullptr), modulePath, MAX_PATH) == 0) {
        return HRESULT_FROM_WIN32(GetLastError());
    }

    const std::wstring clsidKey = ClsidKeyPath();
    if (!WriteString(HKEY_LOCAL_MACHINE, clsidKey, nullptr, VirtualCam::kFriendlyName)) {
        return E_FAIL;
    }
    if (!WriteString(HKEY_LOCAL_MACHINE, clsidKey + L"\\InProcServer32", nullptr, modulePath)) {
        return E_FAIL;
    }
    if (!WriteString(HKEY_LOCAL_MACHINE, clsidKey + L"\\InProcServer32", L"ThreadingModel", L"Both")) {
        return E_FAIL;
    }

    // Also register the filter in the VideoInputDeviceCategory so
    // ICreateDevEnum / consumer apps list it as a camera.
    const HRESULT coHr = CoInitializeEx(nullptr, COINIT_APARTMENTTHREADED);
    const bool shouldUninitialize = SUCCEEDED(coHr);

    IFilterMapper2* mapper = nullptr;
    HRESULT hr = CoCreateInstance(CLSID_FilterMapper2, nullptr, CLSCTX_INPROC_SERVER,
                                  IID_IFilterMapper2, reinterpret_cast<void**>(&mapper));
    if (SUCCEEDED(hr) && mapper != nullptr) {
        REGFILTERPINS pin{};
        pin.bRendered = FALSE;
        pin.bOutput = TRUE;
        pin.bZero = FALSE;
        pin.bMany = FALSE;
        pin.nMediaTypes = 0;

        REGFILTER2 filter{};
        filter.dwVersion = 1;
        filter.dwMerit = MERIT_DO_NOT_USE + 1;
        filter.cPins = 1;
        filter.rgPins = &pin;

        hr = mapper->RegisterFilter(VirtualCam::kFilterClsid, VirtualCam::kFriendlyName,
                                    nullptr, &CLSID_VideoInputDeviceCategory, nullptr, &filter);
        mapper->Release();
    }

    if (shouldUninitialize) CoUninitialize();
    return hr;
}

STDAPI DllUnregisterServer() {
    const HRESULT coHr = CoInitializeEx(nullptr, COINIT_APARTMENTTHREADED);
    const bool shouldUninitialize = SUCCEEDED(coHr);

    IFilterMapper2* mapper = nullptr;
    if (SUCCEEDED(CoCreateInstance(CLSID_FilterMapper2, nullptr, CLSCTX_INPROC_SERVER,
                                   IID_IFilterMapper2, reinterpret_cast<void**>(&mapper))) &&
        mapper != nullptr) {
        mapper->UnregisterFilter(&CLSID_VideoInputDeviceCategory, nullptr, VirtualCam::kFilterClsid);
        mapper->Release();
    }

    if (shouldUninitialize) CoUninitialize();

    const std::wstring clsidKey = ClsidKeyPath();
    RegDeleteKeyW(HKEY_LOCAL_MACHINE, (clsidKey + L"\\InProcServer32").c_str());
    RegDeleteKeyW(HKEY_LOCAL_MACHINE, clsidKey.c_str());
    return S_OK;
}
