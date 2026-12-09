// AvaTrack native webcam capture (Windows Media Foundation).
// Picks the camera's best native format for the requested size/fps (prefers compressed MJPG, which USB 2.0
// cameras need for 720p/30), lets Media Foundation decode it to RGB32, and keeps the newest frame as top-down
// RGBA for Unity to poll. Plain C API for P/Invoke.
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <mfapi.h>
#include <mfidl.h>
#include <mfreadwrite.h>
#include <mferror.h>
#include <atomic>
#include <cstdint>
#include <cstdlib>
#include <cstring>
#include <mutex>
#include <string>
#include <thread>
#include <vector>

#define API extern "C" __declspec(dllexport)

namespace {

template <class T> void SafeRelease(T*& p) { if (p) { p->Release(); p = nullptr; } }

std::once_flag g_mfOnce;
void EnsureMF() {
    std::call_once(g_mfOnce, [] {
        CoInitializeEx(nullptr, COINIT_MULTITHREADED);
        MFStartup(MF_VERSION, MFSTARTUP_LITE);
    });
}

struct DeviceList {
    IMFActivate** items = nullptr;
    UINT32 count = 0;
    ~DeviceList() { for (UINT32 i = 0; i < count; i++) SafeRelease(items[i]); CoTaskMemFree(items); }
};

HRESULT Enumerate(DeviceList& list) {
    IMFAttributes* attr = nullptr;
    HRESULT hr = MFCreateAttributes(&attr, 1);
    if (SUCCEEDED(hr)) hr = attr->SetGUID(MF_DEVSOURCE_ATTRIBUTE_SOURCE_TYPE, MF_DEVSOURCE_ATTRIBUTE_SOURCE_TYPE_VIDCAP_GUID);
    if (SUCCEEDED(hr)) hr = MFEnumDeviceSources(attr, &list.items, &list.count);
    SafeRelease(attr);
    return hr;
}

std::wstring FriendlyName(IMFActivate* a) {
    WCHAR* name = nullptr; UINT32 len = 0;
    std::wstring out;
    if (SUCCEEDED(a->GetAllocatedString(MF_DEVSOURCE_ATTRIBUTE_FRIENDLY_NAME, &name, &len))) { out.assign(name, len); CoTaskMemFree(name); }
    return out;
}

struct Camera {
    IMFSourceReader* reader = nullptr;
    IMFMediaSource* source = nullptr;
    int width = 0, height = 0, fps = 0;
    char format[16] = {0};
    std::thread thread;
    std::atomic<bool> running{false};
    std::mutex lock;
    std::vector<uint8_t> frame;      // RGBA, top-down
    int64_t frameId = 0;
    int64_t frameTime100ns = 0;
    std::atomic<int64_t> delivered{0};
    std::atomic<long> lastError{0};
    std::atomic<long> lastFlags{0};
    LONG stride = 0;
};

const char* SubtypeName(const GUID& g) {
    if (g == MFVideoFormat_MJPG) return "MJPG";
    if (g == MFVideoFormat_YUY2) return "YUY2";
    if (g == MFVideoFormat_NV12) return "NV12";
    if (g == MFVideoFormat_RGB24) return "RGB24";
    if (g == MFVideoFormat_RGB32) return "RGB32";
    if (g == MFVideoFormat_H264) return "H264";
    return "other";
}

void CaptureLoop(Camera* cam) {
    CoInitializeEx(nullptr, COINIT_MULTITHREADED);
    std::vector<uint8_t> scratch((size_t)cam->width * cam->height * 4);
    while (cam->running) {
        DWORD stream = 0, flags = 0; LONGLONG ts = 0;
        IMFSample* sample = nullptr;
        HRESULT hr = cam->reader->ReadSample(MF_SOURCE_READER_FIRST_VIDEO_STREAM, 0, &stream, &flags, &ts, &sample);
        cam->lastFlags = (long)flags;
        if (FAILED(hr) || (flags & (MF_SOURCE_READERF_ERROR | MF_SOURCE_READERF_ENDOFSTREAM))) { cam->lastError = (long)hr; SafeRelease(sample); cam->running = false; break; }
        if (!sample) continue;
        IMFMediaBuffer* buf = nullptr;
        if (SUCCEEDED(sample->ConvertToContiguousBuffer(&buf))) {
            BYTE* data = nullptr; DWORD len = 0;
            if (SUCCEEDED(buf->Lock(&data, nullptr, &len))) {
                const int w = cam->width, h = cam->height;
                LONG stride = cam->stride != 0 ? cam->stride : w * 4;
                if ((DWORD)(std::abs(stride) * h) <= len) {
                    // RGB32 from Media Foundation is BGRX; a negative stride means bottom-up rows.
                    const BYTE* row0 = stride > 0 ? data : data + (size_t)(-stride) * (h - 1);
                    for (int y = 0; y < h; y++) {
                        const BYTE* src = row0 + (ptrdiff_t)stride * y;
                        uint8_t* dst = scratch.data() + (size_t)y * w * 4;
                        for (int x = 0; x < w; x++) {
                            dst[x * 4 + 0] = src[x * 4 + 2];
                            dst[x * 4 + 1] = src[x * 4 + 1];
                            dst[x * 4 + 2] = src[x * 4 + 0];
                            dst[x * 4 + 3] = 255;
                        }
                    }
                    std::lock_guard<std::mutex> g(cam->lock);
                    cam->frame.swap(scratch);
                    if (scratch.size() != cam->frame.size()) scratch.resize(cam->frame.size());
                    cam->frameId++;
                    cam->frameTime100ns = ts;
                    cam->delivered++;
                }
                buf->Unlock();
            }
            SafeRelease(buf);
        }
        SafeRelease(sample);
    }
    CoUninitialize();
}

// Score a native format: right size first, then reaching the fps, then preferring compressed MJPG.
double Score(int w, int h, double fps, const GUID& sub, int wantW, int wantH, int wantFps) {
    double s = 0;
    if (w == wantW && h == wantH) s += 1000; else s -= std::abs(w * h - wantW * wantH) / 1000.0;
    s += (fps >= wantFps - 0.5) ? 300 : fps * 5;
    if (fps > wantFps + 0.5) s -= (fps - wantFps); // don't chase 60 when 30 was asked
    if (sub == MFVideoFormat_MJPG) s += 20;
    if (sub == MFVideoFormat_H264) s -= 200;       // needs a heavier decoder
    return s;
}

} // namespace

API int avt_cam_count() {
    EnsureMF();
    DeviceList list;
    if (FAILED(Enumerate(list))) return 0;
    return (int)list.count;
}

API int avt_cam_name(int index, wchar_t* buffer, int capacity) {
    EnsureMF();
    DeviceList list;
    if (FAILED(Enumerate(list)) || index < 0 || (UINT32)index >= list.count) return 0;
    std::wstring n = FriendlyName(list.items[index]);
    int len = (int)n.size();
    if (buffer && capacity > 0) {
        int c = len < capacity - 1 ? len : capacity - 1;
        std::memcpy(buffer, n.data(), c * sizeof(wchar_t));
        buffer[c] = 0;
    }
    return len;
}

API void* avt_cam_open(const wchar_t* name, int wantW, int wantH, int wantFps, int* outW, int* outH, int* outFps, char* outFormat) {
    EnsureMF();
    DeviceList list;
    if (FAILED(Enumerate(list)) || list.count == 0) return nullptr;
    IMFActivate* chosen = list.items[0];
    if (name && name[0]) {
        for (UINT32 i = 0; i < list.count; i++) if (FriendlyName(list.items[i]) == name) { chosen = list.items[i]; break; }
    }

    auto* cam = new Camera();
    IMFAttributes* attr = nullptr;
    HRESULT hr = chosen->ActivateObject(IID_PPV_ARGS(&cam->source));
    if (SUCCEEDED(hr)) hr = MFCreateAttributes(&attr, 2);
    if (SUCCEEDED(hr)) hr = attr->SetUINT32(MF_SOURCE_READER_ENABLE_ADVANCED_VIDEO_PROCESSING, TRUE);
    if (SUCCEEDED(hr)) hr = MFCreateSourceReaderFromMediaSource(cam->source, attr, &cam->reader);
    SafeRelease(attr);
    if (FAILED(hr)) { SafeRelease(cam->reader); if (cam->source) cam->source->Shutdown(); SafeRelease(cam->source); delete cam; return nullptr; }

    // Pick the best native format.
    IMFMediaType* best = nullptr; double bestScore = -1e18;
    for (DWORD i = 0;; i++) {
        IMFMediaType* t = nullptr;
        if (FAILED(cam->reader->GetNativeMediaType(MF_SOURCE_READER_FIRST_VIDEO_STREAM, i, &t))) break;
        UINT32 w = 0, h = 0, num = 0, den = 1; GUID sub = GUID_NULL;
        MFGetAttributeSize(t, MF_MT_FRAME_SIZE, &w, &h);
        MFGetAttributeRatio(t, MF_MT_FRAME_RATE, &num, &den);
        t->GetGUID(MF_MT_SUBTYPE, &sub);
        double fps = den ? (double)num / den : 0;
        double sc = Score((int)w, (int)h, fps, sub, wantW, wantH, wantFps);
        if (sc > bestScore) { bestScore = sc; SafeRelease(best); best = t; } else SafeRelease(t);
    }
    GUID sub = GUID_NULL;
    if (best) {
        best->GetGUID(MF_MT_SUBTYPE, &sub);
        cam->reader->SetCurrentMediaType(MF_SOURCE_READER_FIRST_VIDEO_STREAM, nullptr, best);
        UINT32 num = 0, den = 1; MFGetAttributeRatio(best, MF_MT_FRAME_RATE, &num, &den);
        cam->fps = den ? (int)((num + den / 2) / den) : 0;
        SafeRelease(best);
    }
    std::strncpy(cam->format, SubtypeName(sub), sizeof(cam->format) - 1);

    // Ask for decoded RGB32 output.
    IMFMediaType* outType = nullptr;
    hr = MFCreateMediaType(&outType);
    if (SUCCEEDED(hr)) hr = outType->SetGUID(MF_MT_MAJOR_TYPE, MFMediaType_Video);
    if (SUCCEEDED(hr)) hr = outType->SetGUID(MF_MT_SUBTYPE, MFVideoFormat_RGB32);
    if (SUCCEEDED(hr)) hr = cam->reader->SetCurrentMediaType(MF_SOURCE_READER_FIRST_VIDEO_STREAM, nullptr, outType);
    SafeRelease(outType);
    IMFMediaType* cur = nullptr;
    if (SUCCEEDED(hr)) hr = cam->reader->GetCurrentMediaType(MF_SOURCE_READER_FIRST_VIDEO_STREAM, &cur);
    if (SUCCEEDED(hr)) {
        UINT32 w = 0, h = 0; MFGetAttributeSize(cur, MF_MT_FRAME_SIZE, &w, &h);
        cam->width = (int)w; cam->height = (int)h;
        UINT32 st = 0;
        if (SUCCEEDED(cur->GetUINT32(MF_MT_DEFAULT_STRIDE, &st))) cam->stride = (LONG)(INT32)st; else cam->stride = (LONG)w * 4;
    }
    SafeRelease(cur);
    if (FAILED(hr) || cam->width <= 0 || cam->height <= 0) {
        SafeRelease(cam->reader); if (cam->source) cam->source->Shutdown(); SafeRelease(cam->source); delete cam; return nullptr;
    }

    cam->frame.assign((size_t)cam->width * cam->height * 4, 0);
    cam->running = true;
    cam->thread = std::thread(CaptureLoop, cam);
    if (outW) *outW = cam->width;
    if (outH) *outH = cam->height;
    if (outFps) *outFps = cam->fps;
    if (outFormat) std::strcpy(outFormat, cam->format);
    return cam;
}

// Copies the newest frame if it is newer than *lastId. Returns 1 when copied.
API int avt_cam_read(void* handle, uint8_t* dst, int capacity, int64_t* lastId) {
    auto* cam = static_cast<Camera*>(handle);
    if (!cam || !dst || !lastId) return 0;
    std::lock_guard<std::mutex> g(cam->lock);
    if (cam->frameId == *lastId || cam->frameId == 0) return 0;
    if ((size_t)capacity < cam->frame.size()) return 0;
    std::memcpy(dst, cam->frame.data(), cam->frame.size());
    *lastId = cam->frameId;
    return 1;
}

API int avt_cam_running(void* handle) {
    auto* cam = static_cast<Camera*>(handle);
    return cam && cam->running ? 1 : 0;
}

// Last Media Foundation error from the capture thread (0 = none), for diagnostics.
API long avt_cam_error(void* handle) {
    auto* cam = static_cast<Camera*>(handle);
    return cam ? (long)cam->lastError : 0;
}

API void avt_cam_close(void* handle) {
    auto* cam = static_cast<Camera*>(handle);
    if (!cam) return;
    cam->running = false;
    if (cam->reader) cam->reader->Flush(MF_SOURCE_READER_ALL_STREAMS);
    if (cam->thread.joinable()) cam->thread.join();
    SafeRelease(cam->reader);
    if (cam->source) cam->source->Shutdown();
    SafeRelease(cam->source);
    delete cam;
}
