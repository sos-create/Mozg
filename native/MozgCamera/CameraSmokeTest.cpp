#include <windows.h>
#include <cstdio>

using GetCameraCountFn = int(__stdcall*)(wchar_t*, int);

int wmain() {
    HMODULE library = LoadLibraryW(L"MozgCamera.dll");
    if (!library) {
        std::fwprintf(stderr, L"LoadLibrary failed: %lu\n", GetLastError());
        return 1;
    }

    auto getCount = reinterpret_cast<GetCameraCountFn>(
        GetProcAddress(library, "MozgGetCameraCount"));
    if (!getCount) {
        std::fwprintf(stderr, L"Camera enumeration export not found.\n");
        FreeLibrary(library);
        return 2;
    }

    wchar_t error[512]{};
    const int count = getCount(error, 512);
    if (count < 0) {
        std::fwprintf(stderr, L"Camera enumeration failed: %s\n", error);
        FreeLibrary(library);
        return 3;
    }

    std::wprintf(L"Media Foundation camera module loaded. Camera count: %d\n", count);
    FreeLibrary(library);
    return 0;
}
