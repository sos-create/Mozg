#include <windows.h>
#include <cstdio>

using GetCameraCountFn = int(__stdcall*)(wchar_t*, int);
using CaptureCameraFn = int(__stdcall*)(int, const wchar_t*, wchar_t*, int);

int wmain() {
    HMODULE library = LoadLibraryW(L"MozgCamera.dll");
    if (!library) {
        fwprintf(stderr, L"LoadLibrary failed: %lu\n", GetLastError());
        return 1;
    }

    auto getCount = reinterpret_cast<GetCameraCountFn>(
        GetProcAddress(library, "MozgGetCameraCount"));
    auto capture = reinterpret_cast<CaptureCameraFn>(
        GetProcAddress(library, "MozgCaptureCamera"));
    if (!getCount || !capture) {
        fwprintf(stderr, L"Camera module exports are missing.\n");
        FreeLibrary(library);
        return 2;
    }

    wchar_t error[512]{};
    const int count = getCount(error, 512);
    if (count < 0) {
        fwprintf(stderr, L"Camera enumeration failed: %s\n", error);
        FreeLibrary(library);
        return 3;
    }

    wprintf(L"Media Foundation camera module loaded. Camera count: %d\n", count);
    if (count > 0) {
        const wchar_t* smokePath = L"MozgCameraSmoke.png";
        error[0] = L'\0';
        if (capture(0, smokePath, error, 512) != 0) {
            fwprintf(stderr, L"Camera capture smoke test failed: %s\n", error);
            FreeLibrary(library);
            return 4;
        }

        WIN32_FILE_ATTRIBUTE_DATA fileInfo{};
        if (!GetFileAttributesExW(smokePath, GetFileExInfoStandard, &fileInfo) ||
            fileInfo.nFileSizeHigh != 0 || fileInfo.nFileSizeLow < 1024) {
            fwprintf(stderr, L"Camera capture did not create a valid PNG frame.\n");
            DeleteFileW(smokePath);
            FreeLibrary(library);
            return 5;
        }

        DeleteFileW(smokePath);
        wprintf(L"Physical camera capture smoke test passed.\n");
    } else {
        wprintf(L"No physical camera is attached to this CI runner; enumeration path passed.\n");
    }

    FreeLibrary(library);
    return 0;
}
