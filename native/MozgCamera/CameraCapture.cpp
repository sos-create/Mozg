#include <windows.h>
#include <mfapi.h>
#include <mfidl.h>
#include <mfreadwrite.h>
#include <mferror.h>
#include <wincodec.h>
#include <objbase.h>
#include <algorithm>
#include <cstdint>
#include <cstring>
#include <string>
#include <vector>

#pragma comment(lib, "mfplat.lib")
#pragma comment(lib, "mfreadwrite.lib")
#pragma comment(lib, "mfuuid.lib")
#pragma comment(lib, "ole32.lib")
#pragma comment(lib, "windowscodecs.lib")

template <typename T>
static void ReleaseCom(T*& value) {
    if (value) {
        value->Release();
        value = nullptr;
    }
}

static void SetError(wchar_t* target, int targetChars, const wchar_t* message) {
    if (!target || targetChars <= 0) return;
    wcsncpy_s(target, static_cast<size_t>(targetChars), message ? message : L"Unknown error", _TRUNCATE);
}

static void SetHrError(wchar_t* target, int targetChars, const wchar_t* operation, HRESULT hr) {
    wchar_t buffer[256]{};
    swprintf_s(buffer, L"%s failed (HRESULT 0x%08X)", operation, static_cast<unsigned int>(hr));
    SetError(target, targetChars, buffer);
}

struct MfScope {
    bool comInitialized = false;
    bool mfStarted = false;

    HRESULT Start() {
        HRESULT hr = CoInitializeEx(nullptr, COINIT_MULTITHREADED);
        if (SUCCEEDED(hr)) comInitialized = true;
        else if (hr != RPC_E_CHANGED_MODE) return hr;

        hr = MFStartup(MF_VERSION, MFSTARTUP_FULL);
        if (SUCCEEDED(hr)) mfStarted = true;
        return hr;
    }

    ~MfScope() {
        if (mfStarted) MFShutdown();
        if (comInitialized) CoUninitialize();
    }
};

static HRESULT EnumerateCameras(IMFActivate*** devices, UINT32* count) {
    if (!devices || !count) return E_POINTER;
    *devices = nullptr;
    *count = 0;

    IMFAttributes* attributes = nullptr;
    HRESULT hr = MFCreateAttributes(&attributes, 1);
    if (SUCCEEDED(hr)) {
        hr = attributes->SetGUID(
            MF_DEVSOURCE_ATTRIBUTE_SOURCE_TYPE,
            MF_DEVSOURCE_ATTRIBUTE_SOURCE_TYPE_VIDCAP_GUID);
    }
    if (SUCCEEDED(hr)) hr = MFEnumDeviceSources(attributes, devices, count);
    ReleaseCom(attributes);
    return hr;
}

static void ReleaseDevices(IMFActivate** devices, UINT32 count) {
    if (!devices) return;
    for (UINT32 i = 0; i < count; ++i) ReleaseCom(devices[i]);
    CoTaskMemFree(devices);
}

static HRESULT SaveRgb32AsPng(
    const wchar_t* path, UINT32 width, UINT32 height, LONG sourceStride,
    BYTE* source, DWORD sourceLength) {

    if (!path || !source || width == 0 || height == 0) return E_INVALIDARG;

    const UINT32 rowBytes = width * 4;
    const UINT32 stride = sourceStride == 0
        ? rowBytes
        : static_cast<UINT32>(sourceStride < 0 ? -static_cast<int64_t>(sourceStride) : sourceStride);
    if (stride < rowBytes || static_cast<uint64_t>(sourceLength) < static_cast<uint64_t>(stride) * height)
        return E_FAIL;

    std::vector<BYTE> pixels(static_cast<size_t>(rowBytes) * height);
    for (UINT32 row = 0; row < height; ++row) {
        const UINT32 sourceRow = sourceStride < 0 ? (height - 1 - row) : row;
        std::memcpy(
            pixels.data() + static_cast<size_t>(row) * rowBytes,
            source + static_cast<size_t>(sourceRow) * stride,
            rowBytes);
    }
    // MFVideoFormat_RGB32 leaves the alpha byte undefined; PNG BGRA needs opaque alpha.
    for (size_t offset = 3; offset < pixels.size(); offset += 4)
        pixels[offset] = 0xFF;

    IWICImagingFactory* factory = nullptr;
    IWICStream* stream = nullptr;
    IWICBitmapEncoder* encoder = nullptr;
    IWICBitmapFrameEncode* frame = nullptr;
    IPropertyBag2* properties = nullptr;

    HRESULT hr = CoCreateInstance(CLSID_WICImagingFactory, nullptr, CLSCTX_INPROC_SERVER, IID_PPV_ARGS(&factory));
    if (SUCCEEDED(hr)) hr = factory->CreateStream(&stream);
    if (SUCCEEDED(hr)) hr = stream->InitializeFromFilename(path, GENERIC_WRITE);
    if (SUCCEEDED(hr)) hr = factory->CreateEncoder(GUID_ContainerFormatPng, nullptr, &encoder);
    if (SUCCEEDED(hr)) hr = encoder->Initialize(stream, WICBitmapEncoderNoCache);
    if (SUCCEEDED(hr)) hr = encoder->CreateNewFrame(&frame, &properties);
    if (SUCCEEDED(hr)) hr = frame->Initialize(properties);
    if (SUCCEEDED(hr)) hr = frame->SetSize(width, height);

    WICPixelFormatGUID pixelFormat = GUID_WICPixelFormat32bppBGRA;
    if (SUCCEEDED(hr)) hr = frame->SetPixelFormat(&pixelFormat);
    if (SUCCEEDED(hr) && pixelFormat != GUID_WICPixelFormat32bppBGRA)
        hr = WINCODEC_ERR_UNSUPPORTEDPIXELFORMAT;
    if (SUCCEEDED(hr)) {
        hr = frame->WritePixels(height, rowBytes, static_cast<UINT>(pixels.size()), pixels.data());
    }
    if (SUCCEEDED(hr)) hr = frame->Commit();
    if (SUCCEEDED(hr)) hr = encoder->Commit();

    ReleaseCom(properties);
    ReleaseCom(frame);
    ReleaseCom(encoder);
    ReleaseCom(stream);
    ReleaseCom(factory);
    return hr;
}

extern "C" __declspec(dllexport) int __stdcall MozgGetCameraCount(wchar_t* error, int errorChars) {
    SetError(error, errorChars, L"");
    MfScope scope;
    HRESULT hr = scope.Start();
    if (FAILED(hr)) {
        SetHrError(error, errorChars, L"MFStartup", hr);
        return -1;
    }

    IMFActivate** devices = nullptr;
    UINT32 count = 0;
    hr = EnumerateCameras(&devices, &count);
    if (FAILED(hr)) {
        SetHrError(error, errorChars, L"MFEnumDeviceSources", hr);
        return -1;
    }

    ReleaseDevices(devices, count);
    return static_cast<int>(count);
}

extern "C" __declspec(dllexport) int __stdcall MozgGetCameraName(
    int index, wchar_t* output, int outputChars, wchar_t* error, int errorChars) {
    SetError(error, errorChars, L"");
    if (!output || outputChars <= 0 || index < 0) {
        SetError(error, errorChars, L"Invalid camera index or output buffer.");
        return -1;
    }
    output[0] = L'\0';

    MfScope scope;
    HRESULT hr = scope.Start();
    if (FAILED(hr)) {
        SetHrError(error, errorChars, L"MFStartup", hr);
        return -1;
    }

    IMFActivate** devices = nullptr;
    UINT32 count = 0;
    hr = EnumerateCameras(&devices, &count);
    if (FAILED(hr)) {
        SetHrError(error, errorChars, L"MFEnumDeviceSources", hr);
        return -1;
    }

    if (static_cast<UINT32>(index) >= count) {
        ReleaseDevices(devices, count);
        SetError(error, errorChars, L"Camera index is out of range.");
        return -1;
    }

    WCHAR* allocatedName = nullptr;
    UINT32 nameChars = 0;
    hr = devices[index]->GetAllocatedString(MF_DEVSOURCE_ATTRIBUTE_FRIENDLY_NAME, &allocatedName, &nameChars);
    if (SUCCEEDED(hr) && allocatedName) {
        wcsncpy_s(output, static_cast<size_t>(outputChars), allocatedName, _TRUNCATE);
        CoTaskMemFree(allocatedName);
    }

    ReleaseDevices(devices, count);
    if (FAILED(hr)) {
        SetHrError(error, errorChars, L"Get camera name", hr);
        return -1;
    }
    return 0;
}

extern "C" __declspec(dllexport) int __stdcall MozgCaptureCamera(
    int index, const wchar_t* outputPath, wchar_t* error, int errorChars) {
    SetError(error, errorChars, L"");
    if (index < 0 || !outputPath || outputPath[0] == L'\0') {
        SetError(error, errorChars, L"Invalid camera index or output path.");
        return -1;
    }

    MfScope scope;
    HRESULT hr = scope.Start();
    if (FAILED(hr)) {
        SetHrError(error, errorChars, L"MFStartup", hr);
        return -1;
    }

    IMFActivate** devices = nullptr;
    UINT32 count = 0;
    hr = EnumerateCameras(&devices, &count);
    if (FAILED(hr)) {
        SetHrError(error, errorChars, L"MFEnumDeviceSources", hr);
        return -1;
    }

    if (static_cast<UINT32>(index) >= count) {
        ReleaseDevices(devices, count);
        SetError(error, errorChars, L"Camera index is out of range.");
        return -1;
    }

    IMFMediaSource* source = nullptr;
    IMFSourceReader* reader = nullptr;
    IMFMediaType* mediaType = nullptr;
    IMFMediaType* currentType = nullptr;
    IMFSample* sample = nullptr;
    IMFMediaBuffer* buffer = nullptr;

    hr = devices[index]->ActivateObject(IID_PPV_ARGS(&source));
    ReleaseDevices(devices, count);

    if (SUCCEEDED(hr)) hr = MFCreateSourceReaderFromMediaSource(source, nullptr, &reader);
    if (SUCCEEDED(hr)) hr = MFCreateMediaType(&mediaType);
    if (SUCCEEDED(hr)) hr = mediaType->SetGUID(MF_MT_MAJOR_TYPE, MFMediaType_Video);
    if (SUCCEEDED(hr)) hr = mediaType->SetGUID(MF_MT_SUBTYPE, MFVideoFormat_RGB32);
    if (SUCCEEDED(hr)) hr = reader->SetCurrentMediaType(MF_SOURCE_READER_FIRST_VIDEO_STREAM, nullptr, mediaType);
    if (SUCCEEDED(hr)) hr = reader->GetCurrentMediaType(MF_SOURCE_READER_FIRST_VIDEO_STREAM, &currentType);

    UINT32 width = 0;
    UINT32 height = 0;
    if (SUCCEEDED(hr)) hr = MFGetAttributeSize(currentType, MF_MT_FRAME_SIZE, &width, &height);

    UINT32 strideBits = 0;
    LONG strideValue = static_cast<LONG>(width * 4);
    if (SUCCEEDED(hr)) {
        HRESULT strideHr = currentType->GetUINT32(MF_MT_DEFAULT_STRIDE, &strideBits);
        if (SUCCEEDED(strideHr)) strideValue = static_cast<LONG>(strideBits);
    }

    for (int attempt = 0; SUCCEEDED(hr) && attempt < 30 && !sample; ++attempt) {
        DWORD streamIndex = 0;
        DWORD flags = 0;
        LONGLONG timestamp = 0;
        hr = reader->ReadSample(
            MF_SOURCE_READER_FIRST_VIDEO_STREAM, 0,
            &streamIndex, &flags, &timestamp, &sample);
        if (FAILED(hr) || (flags & MF_SOURCE_READERF_ENDOFSTREAM)) break;
        if (!sample) Sleep(50);
    }

    if (SUCCEEDED(hr) && !sample) hr = MF_E_NO_SAMPLE_TIMESTAMP;
    if (SUCCEEDED(hr)) hr = sample->ConvertToContiguousBuffer(&buffer);

    BYTE* data = nullptr;
    DWORD maxLength = 0;
    DWORD currentLength = 0;
    if (SUCCEEDED(hr)) hr = buffer->Lock(&data, &maxLength, &currentLength);
    if (SUCCEEDED(hr)) {
        hr = SaveRgb32AsPng(outputPath, width, height, strideValue, data, currentLength);
        buffer->Unlock();
    }

    ReleaseCom(buffer);
    ReleaseCom(sample);
    ReleaseCom(currentType);
    ReleaseCom(mediaType);
    ReleaseCom(reader);

    if (source) {
        source->Shutdown();
        ReleaseCom(source);
    }

    if (FAILED(hr)) {
        SetHrError(error, errorChars, L"Camera capture", hr);
        return -1;
    }
    return 0;
}
