// AvaTrack virtual camera (Windows 11 Media Foundation, MFCreateVirtualCamera).
//
// One DLL, two roles:
//  * COM media source (CLSID below), loaded by the Windows Camera Frame Server once registered with regsvr32.
//    It reads the newest frame from shared memory and serves it as NV12 or RGB32, 1280x720 at 30 fps.
//    With no frames from AvaTrack it shows a plain dark picture.
//  * App side (exports avcam_*), loaded by AvaTrack: creates the session virtual camera "AvaTrack Camera" while
//    AvaTrack runs, and writes RGBA frames into the shared memory.
//
// Shared memory: "Global\AvaTrackVirtualCamera" (created by the source, which runs as LocalService and may
// create global objects; it allows Everyone read/write). Fallback "Local\..." when both run in one session.
//
// Build (llvm-mingw):
//   x86_64-w64-mingw32-g++ -O2 -std=c++17 -shared -static -o AvaTrackVirtualCamera.dll avatrack_vcam.cpp
//       avatrack_vcam.def -lmfplat -lmfuuid -lmfsensorgroup -lole32 -loleaut32 -luuid -ladvapi32
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <sddl.h>
#include <mfapi.h>
#include <mfidl.h>
#include <mferror.h>
#include <atomic>
#include <cstdint>
#include <cstring>
#include <mutex>

// {B3F3A1C2-6E0D-4C55-9A7E-2F1D4E8A7C31}
static const CLSID CLSID_AvaTrackVCam = {0xb3f3a1c2, 0x6e0d, 0x4c55, {0x9a, 0x7e, 0x2f, 0x1d, 0x4e, 0x8a, 0x7c, 0x31}};
static const wchar_t* kClsidStr = L"{B3F3A1C2-6E0D-4C55-9A7E-2F1D4E8A7C31}";
static const wchar_t* kFriendly = L"AvaTrack Camera";

static const GUID PINNAME_VIDEO_CAPTURE_ = {0xfb6c4281, 0x0353, 0x11d1, {0x90, 0x5f, 0x00, 0x00, 0xc0, 0xcc, 0x16, 0xba}};
static const GUID KSCATEGORY_VIDEO_CAMERA_ = {0xe5323777, 0xf976, 0x4f5b, {0x9b, 0x55, 0xb9, 0x46, 0x99, 0xc4, 0x6e, 0x44}};
static const GUID KSCATEGORY_VIDEO_ = {0x6994ad05, 0x93ef, 0x11d0, {0xa3, 0xcc, 0x00, 0xa0, 0xc9, 0x22, 0x31, 0x96}};
static const GUID KSCATEGORY_CAPTURE_ = {0x65e8773d, 0x8f56, 0x11d0, {0xa3, 0xb9, 0x00, 0xa0, 0xc9, 0x22, 0x31, 0x96}};
// Device stream attributes (mfidl.h, Windows 10+)
static const GUID MF_DEVICESTREAM_STREAM_CATEGORY_ = {0x2939e7b8, 0xa62e, 0x4579, {0xb6, 0x74, 0xd4, 0x07, 0x3d, 0xfa, 0xbb, 0xba}};
static const GUID MF_DEVICESTREAM_STREAM_ID_ = {0x11bd5120, 0xd124, 0x446b, {0x88, 0xe6, 0x17, 0x06, 0x02, 0x57, 0xff, 0xf9}};
static const GUID MF_DEVICESTREAM_FRAMESERVER_SHARED_ = {0x1cb378e9, 0xb279, 0x41d4, {0xaf, 0x97, 0x34, 0xa2, 0x43, 0xe6, 0x83, 0x20}};
static const GUID MF_DEVICESTREAM_ATTRIBUTE_FRAMESOURCE_TYPES_ = {0x17145fd1, 0x1b2b, 0x423c, {0x80, 0x01, 0x2b, 0x68, 0x33, 0xed, 0x35, 0x88}};
static const GUID MFSampleExtension_Token_ = {0x8294da66, 0xf328, 0x4805, {0xb5, 0x51, 0x00, 0xde, 0xb4, 0xc5, 0x7a, 0x61}};
static const IID IID_IKsControl_ = {0x28f54685, 0x06fd, 0x11d2, {0xb2, 0x7a, 0x00, 0xa0, 0xc9, 0x22, 0x31, 0x96}};
static const IID IID_IMFMediaSourceEx_ = {0x3c9b2eb9, 0x86d5, 0x4514, {0xa3, 0x94, 0xf5, 0x66, 0x64, 0xf9, 0xf0, 0xd8}};
static const IID IID_IMFMediaStream2_ = {0xc5bc37d6, 0x75c7, 0x46a1, {0xa1, 0x32, 0x81, 0xb5, 0xf7, 0x23, 0xc2, 0x0f}};
static const IID IID_IMFVirtualCamera_ = {0x1c08a864, 0xef6c, 0x4c75, {0xaf, 0x59, 0x5f, 0x2d, 0x68, 0xda, 0x95, 0x63}};

static const UINT32 W = 1280, H = 720, FPS = 30;
static HMODULE g_module;
static std::atomic<long> g_objects{0}, g_locks{0};

// ---------------------------------------------------------------- shared memory
#pragma pack(push, 1)
struct Shared
{
    uint32_t magic;       // 'AVTC'
    uint32_t width, height;
    volatile uint32_t frame; // incremented after each write
    uint32_t flipY;
    uint32_t reserved[3];
    uint8_t rgba[W * H * 4];
};
#pragma pack(pop)
static const uint32_t kMagic = 0x43545641;
static const wchar_t* kMapGlobal = L"Global\\AvaTrackVirtualCamera";
static const wchar_t* kMapLocal = L"Local\\AvaTrackVirtualCamera";

static HANDLE CreateShared(Shared** view)
{
    SECURITY_ATTRIBUTES sa{sizeof(sa), nullptr, FALSE};
    PSECURITY_DESCRIPTOR sd = nullptr;
    // Everyone, LocalService and the app (any integrity) may read and write.
    if (ConvertStringSecurityDescriptorToSecurityDescriptorW(L"D:(A;;GA;;;WD)(A;;GA;;;LS)S:(ML;;NW;;;LW)", SDDL_REVISION_1, &sd, nullptr))
        sa.lpSecurityDescriptor = sd;
    HANDLE h = CreateFileMappingW(INVALID_HANDLE_VALUE, &sa, PAGE_READWRITE, 0, sizeof(Shared), kMapGlobal);
    if (!h) h = CreateFileMappingW(INVALID_HANDLE_VALUE, &sa, PAGE_READWRITE, 0, sizeof(Shared), kMapLocal);
    if (sd) LocalFree(sd);
    if (!h) return nullptr;
    *view = (Shared*)MapViewOfFile(h, FILE_MAP_ALL_ACCESS, 0, 0, sizeof(Shared));
    if (!*view) { CloseHandle(h); return nullptr; }
    return h;
}

static HANDLE OpenShared(Shared** view)
{
    HANDLE h = OpenFileMappingW(FILE_MAP_ALL_ACCESS, FALSE, kMapGlobal);
    if (!h) h = OpenFileMappingW(FILE_MAP_ALL_ACCESS, FALSE, kMapLocal);
    if (!h) return nullptr;
    *view = (Shared*)MapViewOfFile(h, FILE_MAP_ALL_ACCESS, 0, 0, sizeof(Shared));
    if (!*view) { CloseHandle(h); return nullptr; }
    return h;
}

// ---------------------------------------------------------------- IKsControl (required on a virtual camera source)
struct IKsControlLite : IUnknown
{
    virtual HRESULT STDMETHODCALLTYPE KsProperty(void* p, ULONG pl, void* d, ULONG dl, ULONG* r) = 0;
    virtual HRESULT STDMETHODCALLTYPE KsMethod(void* p, ULONG pl, void* d, ULONG dl, ULONG* r) = 0;
    virtual HRESULT STDMETHODCALLTYPE KsEvent(void* p, ULONG pl, void* d, ULONG dl, ULONG* r) = 0;
};

// IMFMediaSourceEx / IMFMediaStream2 (declared here so the build does not depend on SDK header versions)
struct IMFMediaSourceExLite : IMFMediaSource
{
    virtual HRESULT STDMETHODCALLTYPE GetSourceAttributes(IMFAttributes** a) = 0;
    virtual HRESULT STDMETHODCALLTYPE GetStreamAttributes(DWORD id, IMFAttributes** a) = 0;
    virtual HRESULT STDMETHODCALLTYPE SetD3DManager(IUnknown* m) = 0;
};
struct IMFMediaStream2Lite : IMFMediaStream
{
    virtual HRESULT STDMETHODCALLTYPE SetStreamState(int state) = 0;
    virtual HRESULT STDMETHODCALLTYPE GetStreamState(int* state) = 0;
};

template <class T> static void SafeRelease(T*& p) { if (p) { p->Release(); p = nullptr; } }

class Source;

// ---------------------------------------------------------------- stream
class Stream : public IMFMediaStream2Lite
{
public:
    Stream(Source* parent, IMFStreamDescriptor* sd) : _parent(parent), _sd(sd)
    {
        _sd->AddRef();
        MFCreateEventQueue(&_queue);
        g_objects++;
    }
    ~Stream()
    {
        SafeRelease(_sd);
        SafeRelease(_queue);
        if (_map) { UnmapViewOfFile(_shared); CloseHandle(_map); }
        g_objects--;
    }

    // IUnknown
    STDMETHODIMP QueryInterface(REFIID riid, void** ppv) override
    {
        if (!ppv) return E_POINTER;
        if (riid == IID_IUnknown || riid == IID_IMFMediaEventGenerator || riid == IID_IMFMediaStream || riid == IID_IMFMediaStream2_)
        { *ppv = static_cast<IMFMediaStream2Lite*>(this); AddRef(); return S_OK; }
        *ppv = nullptr;
        return E_NOINTERFACE;
    }
    STDMETHODIMP_(ULONG) AddRef() override { return ++_ref; }
    STDMETHODIMP_(ULONG) Release() override { long r = --_ref; if (!r) delete this; return r; }

    // IMFMediaEventGenerator
    STDMETHODIMP GetEvent(DWORD f, IMFMediaEvent** e) override { IMFMediaEventQueue* q = Q(); if (!q) return MF_E_SHUTDOWN; HRESULT hr = q->GetEvent(f, e); q->Release(); return hr; }
    STDMETHODIMP BeginGetEvent(IMFAsyncCallback* c, IUnknown* s) override { std::lock_guard<std::mutex> l(_m); return _queue ? _queue->BeginGetEvent(c, s) : MF_E_SHUTDOWN; }
    STDMETHODIMP EndGetEvent(IMFAsyncResult* r, IMFMediaEvent** e) override { std::lock_guard<std::mutex> l(_m); return _queue ? _queue->EndGetEvent(r, e) : MF_E_SHUTDOWN; }
    STDMETHODIMP QueueEvent(MediaEventType t, REFGUID g, HRESULT s, const PROPVARIANT* v) override { std::lock_guard<std::mutex> l(_m); return _queue ? _queue->QueueEventParamVar(t, g, s, v) : MF_E_SHUTDOWN; }

    // IMFMediaStream
    STDMETHODIMP GetMediaSource(IMFMediaSource** s) override;
    STDMETHODIMP GetStreamDescriptor(IMFStreamDescriptor** sd) override
    {
        if (!sd) return E_POINTER;
        std::lock_guard<std::mutex> l(_m);
        if (!_sd) return MF_E_SHUTDOWN;
        *sd = _sd; _sd->AddRef();
        return S_OK;
    }
    STDMETHODIMP RequestSample(IUnknown* token) override
    {
        IMFSample* sample = nullptr;
        HRESULT hr;
        {
            std::lock_guard<std::mutex> l(_m);
            if (!_queue) return MF_E_SHUTDOWN;
            if (_state != 2 /*run*/) return MF_E_INVALIDREQUEST;
            hr = MakeSample(&sample);
            if (SUCCEEDED(hr) && token) sample->SetUnknown(MFSampleExtension_Token_, token);
        }
        if (SUCCEEDED(hr)) hr = QueueEventUnk(MEMediaSample, sample);
        SafeRelease(sample);
        return hr;
    }

    // IMFMediaStream2
    STDMETHODIMP SetStreamState(int state) override { std::lock_guard<std::mutex> l(_m); _state = state; return S_OK; }
    STDMETHODIMP GetStreamState(int* state) override { if (!state) return E_POINTER; std::lock_guard<std::mutex> l(_m); *state = _state; return S_OK; }

    HRESULT Start()
    {
        {
            std::lock_guard<std::mutex> l(_m);
            _state = 2;
            _t0 = MFGetSystemTime();
            _frames = 0;
            if (!_map) _map = CreateShared(&_shared);
            if (!_map) _map = OpenShared(&_shared);
        }
        PROPVARIANT v; PropVariantInit(&v);
        return QueueEvent(MEStreamStarted, GUID_NULL, S_OK, &v);
    }
    HRESULT Stop()
    {
        { std::lock_guard<std::mutex> l(_m); _state = 0; }
        PROPVARIANT v; PropVariantInit(&v);
        return QueueEvent(MEStreamStopped, GUID_NULL, S_OK, &v);
    }
    void Shutdown()
    {
        std::lock_guard<std::mutex> l(_m);
        if (_queue) { _queue->Shutdown(); SafeRelease(_queue); }
        _state = 0;
    }

private:
    IMFMediaEventQueue* Q() { std::lock_guard<std::mutex> l(_m); if (_queue) _queue->AddRef(); return _queue; }
    HRESULT QueueEventUnk(MediaEventType t, IUnknown* u)
    {
        std::lock_guard<std::mutex> l(_m);
        return _queue ? _queue->QueueEventParamUnk(t, GUID_NULL, S_OK, u) : MF_E_SHUTDOWN;
    }

    bool IsNv12()
    {
        IMFMediaTypeHandler* th = nullptr;
        IMFMediaType* mt = nullptr;
        GUID sub = MFVideoFormat_NV12;
        if (SUCCEEDED(_sd->GetMediaTypeHandler(&th)) && SUCCEEDED(th->GetCurrentMediaType(&mt))) mt->GetGUID(MF_MT_SUBTYPE, &sub);
        SafeRelease(mt); SafeRelease(th);
        return sub == MFVideoFormat_NV12;
    }

    // Reads one RGBA pixel (x, y) of the shared frame, or a dark placeholder when nothing is sending.
    inline void Px(const uint8_t* src, bool flip, UINT32 x, UINT32 y, int& r, int& g, int& b)
    {
        if (!src) { r = 24; g = 26; b = 32; return; }
        const uint8_t* p = src + ((size_t)(flip ? H - 1 - y : y) * W + x) * 4;
        r = p[0]; g = p[1]; b = p[2];
    }

    HRESULT MakeSample(IMFSample** out)
    {
        bool nv12 = IsNv12();
        DWORD size = nv12 ? W * H * 3 / 2 : W * H * 4;
        IMFMediaBuffer* buf = nullptr;
        HRESULT hr = MFCreateMemoryBuffer(size, &buf);
        if (FAILED(hr)) return hr;
        BYTE* dst = nullptr;
        buf->Lock(&dst, nullptr, nullptr);
        const uint8_t* src = nullptr;
        bool flip = false;
        if (_shared && _shared->magic == kMagic && _shared->width == W && _shared->height == H && _shared->frame != 0)
        {
            src = _shared->rgba;
            flip = _shared->flipY != 0;
        }
        if (nv12)
        {
            BYTE* yp = dst;
            BYTE* uv = dst + W * H;
            for (UINT32 y = 0; y < H; y++)
                for (UINT32 x = 0; x < W; x++)
                {
                    int r, g, b; Px(src, flip, x, y, r, g, b);
                    yp[y * W + x] = (BYTE)(((66 * r + 129 * g + 25 * b + 128) >> 8) + 16);
                }
            for (UINT32 y = 0; y < H; y += 2)
                for (UINT32 x = 0; x < W; x += 2)
                {
                    int r, g, b; Px(src, flip, x, y, r, g, b);
                    uv[(y / 2) * W + x] = (BYTE)(((-38 * r - 74 * g + 112 * b + 128) >> 8) + 128);
                    uv[(y / 2) * W + x + 1] = (BYTE)(((112 * r - 94 * g - 18 * b + 128) >> 8) + 128);
                }
        }
        else
        {
            // RGB32 (BGRA in memory), bottom-up is not used: positive stride, top row first.
            for (UINT32 y = 0; y < H; y++)
                for (UINT32 x = 0; x < W; x++)
                {
                    int r, g, b; Px(src, flip, x, y, r, g, b);
                    BYTE* p = dst + ((size_t)y * W + x) * 4;
                    p[0] = (BYTE)b; p[1] = (BYTE)g; p[2] = (BYTE)r; p[3] = 255;
                }
        }
        buf->Unlock();
        buf->SetCurrentLength(size);
        IMFSample* s = nullptr;
        hr = MFCreateSample(&s);
        if (SUCCEEDED(hr)) hr = s->AddBuffer(buf);
        SafeRelease(buf);
        if (FAILED(hr)) { SafeRelease(s); return hr; }
        LONGLONG now = MFGetSystemTime();
        s->SetSampleTime(now);
        s->SetSampleDuration(10000000LL / FPS);
        _frames++;
        *out = s;
        return S_OK;
    }

    std::atomic<long> _ref{1};
    std::mutex _m;
    Source* _parent;
    IMFStreamDescriptor* _sd = nullptr;
    IMFMediaEventQueue* _queue = nullptr;
    int _state = 0; // MF_STREAM_STATE_STOPPED=0, PAUSED=1, RUNNING=2
    LONGLONG _t0 = 0;
    uint64_t _frames = 0;
    HANDLE _map = nullptr;
    Shared* _shared = nullptr;
};

// ---------------------------------------------------------------- source
class Source : public IMFMediaSourceExLite, public IKsControlLite
{
public:
    Source() { g_objects++; }
    ~Source()
    {
        SafeRelease(_pd);
        SafeRelease(_attrs);
        SafeRelease(_queue);
        g_objects--;
    }

    HRESULT Init()
    {
        HRESULT hr = MFCreateEventQueue(&_queue);
        if (FAILED(hr)) return hr;
        MFCreateAttributes(&_attrs, 4);

        IMFMediaType* types[2] = {};
        const GUID subs[2] = {MFVideoFormat_NV12, MFVideoFormat_RGB32};
        for (int i = 0; i < 2; i++)
        {
            MFCreateMediaType(&types[i]);
            types[i]->SetGUID(MF_MT_MAJOR_TYPE, MFMediaType_Video);
            types[i]->SetGUID(MF_MT_SUBTYPE, subs[i]);
            MFSetAttributeSize(types[i], MF_MT_FRAME_SIZE, W, H);
            MFSetAttributeRatio(types[i], MF_MT_FRAME_RATE, FPS, 1);
            MFSetAttributeRatio(types[i], MF_MT_PIXEL_ASPECT_RATIO, 1, 1);
            types[i]->SetUINT32(MF_MT_INTERLACE_MODE, MFVideoInterlace_Progressive);
            types[i]->SetUINT32(MF_MT_ALL_SAMPLES_INDEPENDENT, TRUE);
            types[i]->SetUINT32(MF_MT_DEFAULT_STRIDE, i == 0 ? W : W * 4);
            types[i]->SetUINT32(MF_MT_SAMPLE_SIZE, i == 0 ? W * H * 3 / 2 : W * H * 4);
            UINT64 avg = (UINT64)W * H * (i == 0 ? 12 : 32) * FPS;
            types[i]->SetUINT32(MF_MT_AVG_BITRATE, (UINT32)(avg > 0xffffffffULL ? 0xffffffffULL : avg));
        }
        IMFStreamDescriptor* sd = nullptr;
        hr = MFCreateStreamDescriptor(0, 2, types, &sd);
        SafeRelease(types[0]); SafeRelease(types[1]);
        if (FAILED(hr)) return hr;
        IMFMediaTypeHandler* th = nullptr;
        if (SUCCEEDED(sd->GetMediaTypeHandler(&th)))
        {
            IMFMediaType* first = nullptr;
            if (SUCCEEDED(th->GetMediaTypeByIndex(0, &first))) { th->SetCurrentMediaType(first); first->Release(); }
            th->Release();
        }
        sd->SetGUID(MF_DEVICESTREAM_STREAM_CATEGORY_, PINNAME_VIDEO_CAPTURE_);
        sd->SetUINT32(MF_DEVICESTREAM_STREAM_ID_, 0);
        sd->SetUINT32(MF_DEVICESTREAM_FRAMESERVER_SHARED_, 1);
        sd->SetUINT32(MF_DEVICESTREAM_ATTRIBUTE_FRAMESOURCE_TYPES_, 1 /*color*/);

        hr = MFCreatePresentationDescriptor(1, &sd, &_pd);
        if (SUCCEEDED(hr)) _pd->SelectStream(0);
        _stream = new Stream(this, sd);
        sd->Release();
        return hr;
    }

    // IUnknown
    STDMETHODIMP QueryInterface(REFIID riid, void** ppv) override
    {
        if (!ppv) return E_POINTER;
        if (riid == IID_IUnknown || riid == IID_IMFMediaEventGenerator || riid == IID_IMFMediaSource || riid == IID_IMFMediaSourceEx_)
            *ppv = static_cast<IMFMediaSourceExLite*>(this);
        else if (riid == IID_IKsControl_)
            *ppv = static_cast<IKsControlLite*>(this);
        else { *ppv = nullptr; return E_NOINTERFACE; }
        AddRef();
        return S_OK;
    }
    STDMETHODIMP_(ULONG) AddRef() override { return ++_ref; }
    STDMETHODIMP_(ULONG) Release() override { long r = --_ref; if (!r) delete this; return r; }

    // IMFMediaEventGenerator
    STDMETHODIMP GetEvent(DWORD f, IMFMediaEvent** e) override
    {
        IMFMediaEventQueue* q;
        { std::lock_guard<std::mutex> l(_m); q = _queue; if (!q) return MF_E_SHUTDOWN; q->AddRef(); }
        HRESULT hr = q->GetEvent(f, e);
        q->Release();
        return hr;
    }
    STDMETHODIMP BeginGetEvent(IMFAsyncCallback* c, IUnknown* s) override { std::lock_guard<std::mutex> l(_m); return _queue ? _queue->BeginGetEvent(c, s) : MF_E_SHUTDOWN; }
    STDMETHODIMP EndGetEvent(IMFAsyncResult* r, IMFMediaEvent** e) override { std::lock_guard<std::mutex> l(_m); return _queue ? _queue->EndGetEvent(r, e) : MF_E_SHUTDOWN; }
    STDMETHODIMP QueueEvent(MediaEventType t, REFGUID g, HRESULT s, const PROPVARIANT* v) override { std::lock_guard<std::mutex> l(_m); return _queue ? _queue->QueueEventParamVar(t, g, s, v) : MF_E_SHUTDOWN; }

    // IMFMediaSource
    STDMETHODIMP GetCharacteristics(DWORD* c) override { if (!c) return E_POINTER; *c = MFMEDIASOURCE_IS_LIVE; return S_OK; }
    STDMETHODIMP CreatePresentationDescriptor(IMFPresentationDescriptor** pd) override
    {
        if (!pd) return E_POINTER;
        std::lock_guard<std::mutex> l(_m);
        if (!_pd) return MF_E_SHUTDOWN;
        return _pd->Clone(pd);
    }
    STDMETHODIMP Start(IMFPresentationDescriptor* pd, const GUID* fmt, const PROPVARIANT* pos) override
    {
        if (!pd || !pos) return E_INVALIDARG;
        if (fmt && *fmt != GUID_NULL) return MF_E_UNSUPPORTED_TIME_FORMAT;
        Stream* st;
        { std::lock_guard<std::mutex> l(_m); if (!_queue || !_stream) return MF_E_SHUTDOWN; st = _stream; st->AddRef(); }

        // Mirror the caller's selected media type into our descriptor.
        DWORD count = 0;
        pd->GetStreamDescriptorCount(&count);
        for (DWORD i = 0; i < count; i++)
        {
            BOOL selected = FALSE;
            IMFStreamDescriptor* sd = nullptr;
            if (SUCCEEDED(pd->GetStreamDescriptorByIndex(i, &selected, &sd)) && selected)
            {
                IMFMediaTypeHandler* th = nullptr; IMFMediaType* mt = nullptr;
                if (SUCCEEDED(sd->GetMediaTypeHandler(&th)) && SUCCEEDED(th->GetCurrentMediaType(&mt)))
                {
                    IMFStreamDescriptor* mine = nullptr; IMFMediaTypeHandler* mth = nullptr;
                    if (SUCCEEDED(st->GetStreamDescriptor(&mine)) && SUCCEEDED(mine->GetMediaTypeHandler(&mth))) mth->SetCurrentMediaType(mt);
                    SafeRelease(mth); SafeRelease(mine);
                }
                SafeRelease(mt); SafeRelease(th);
            }
            SafeRelease(sd);
        }

        HRESULT hr = QueueEventUnk(_started ? MEUpdatedStream : MENewStream, static_cast<IMFMediaStream2Lite*>(st));
        _started = true;
        if (SUCCEEDED(hr)) hr = st->Start();
        PROPVARIANT t; PropVariantInit(&t); t.vt = VT_I8; t.hVal.QuadPart = MFGetSystemTime();
        if (SUCCEEDED(hr)) hr = QueueEvent(MESourceStarted, GUID_NULL, S_OK, &t);
        st->Release();
        return hr;
    }
    STDMETHODIMP Stop() override
    {
        Stream* st;
        { std::lock_guard<std::mutex> l(_m); if (!_queue || !_stream) return MF_E_SHUTDOWN; st = _stream; st->AddRef(); }
        HRESULT hr = st->Stop();
        st->Release();
        PROPVARIANT v; PropVariantInit(&v);
        if (SUCCEEDED(hr)) hr = QueueEvent(MESourceStopped, GUID_NULL, S_OK, &v);
        return hr;
    }
    STDMETHODIMP Pause() override { return MF_E_INVALID_STATE_TRANSITION; }
    STDMETHODIMP Shutdown() override
    {
        std::lock_guard<std::mutex> l(_m);
        if (_queue) { _queue->Shutdown(); SafeRelease(_queue); }
        if (_stream) { _stream->Shutdown(); _stream->Release(); _stream = nullptr; }
        SafeRelease(_pd);
        return S_OK;
    }

    // IMFMediaSourceEx
    STDMETHODIMP GetSourceAttributes(IMFAttributes** a) override { if (!a) return E_POINTER; std::lock_guard<std::mutex> l(_m); if (!_attrs) return MF_E_SHUTDOWN; *a = _attrs; _attrs->AddRef(); return S_OK; }
    STDMETHODIMP GetStreamAttributes(DWORD id, IMFAttributes** a) override
    {
        if (!a) return E_POINTER;
        if (id != 0) return E_INVALIDARG;
        IMFStreamDescriptor* sd = nullptr;
        { std::lock_guard<std::mutex> l(_m); if (!_stream) return MF_E_SHUTDOWN; }
        HRESULT hr = _stream->GetStreamDescriptor(&sd);
        if (SUCCEEDED(hr)) { *a = sd; return S_OK; } // a stream descriptor is an IMFAttributes
        return hr;
    }
    STDMETHODIMP SetD3DManager(IUnknown*) override { return S_OK; }

    // IKsControl: no camera controls.
    STDMETHODIMP KsProperty(void*, ULONG, void*, ULONG, ULONG*) override { return HRESULT_FROM_WIN32(ERROR_SET_NOT_FOUND); }
    STDMETHODIMP KsMethod(void*, ULONG, void*, ULONG, ULONG*) override { return HRESULT_FROM_WIN32(ERROR_SET_NOT_FOUND); }
    STDMETHODIMP KsEvent(void*, ULONG, void*, ULONG, ULONG*) override { return HRESULT_FROM_WIN32(ERROR_SET_NOT_FOUND); }

private:
    HRESULT QueueEventUnk(MediaEventType t, IUnknown* u)
    {
        std::lock_guard<std::mutex> l(_m);
        return _queue ? _queue->QueueEventParamUnk(t, GUID_NULL, S_OK, u) : MF_E_SHUTDOWN;
    }

    std::atomic<long> _ref{1};
    std::mutex _m;
    IMFMediaEventQueue* _queue = nullptr;
    IMFPresentationDescriptor* _pd = nullptr;
    IMFAttributes* _attrs = nullptr;
    Stream* _stream = nullptr;
    bool _started = false;
};

STDMETHODIMP Stream::GetMediaSource(IMFMediaSource** s)
{
    if (!s) return E_POINTER;
    return _parent->QueryInterface(IID_IMFMediaSource, (void**)s);
}

// ---------------------------------------------------------------- activator
// The Frame Server creates the registered class and asks for IMFActivate, then ActivateObject for the source.
class Activator : public IMFActivate
{
public:
    Activator() { MFCreateAttributes(&_a, 1); g_objects++; }
    ~Activator() { SafeRelease(_src); SafeRelease(_a); g_objects--; }
    STDMETHODIMP QueryInterface(REFIID riid, void** ppv) override
    {
        if (!ppv) return E_POINTER;
        if (riid == IID_IUnknown || riid == IID_IMFAttributes || riid == IID_IMFActivate) { *ppv = static_cast<IMFActivate*>(this); AddRef(); return S_OK; }
        *ppv = nullptr; return E_NOINTERFACE;
    }
    STDMETHODIMP_(ULONG) AddRef() override { return ++_ref; }
    STDMETHODIMP_(ULONG) Release() override { long r = --_ref; if (!r) delete this; return r; }

    STDMETHODIMP ActivateObject(REFIID riid, void** ppv) override
    {
        if (!ppv) return E_POINTER;
        std::lock_guard<std::mutex> l(_m);
        if (!_src)
        {
            Source* s = new Source();
            HRESULT hr = s->Init();
            if (FAILED(hr)) { s->Release(); return hr; }
            _src = s;
        }
        return _src->QueryInterface(riid, ppv);
    }
    STDMETHODIMP ShutdownObject() override
    {
        std::lock_guard<std::mutex> l(_m);
        if (_src) { _src->Shutdown(); SafeRelease(_src); }
        return S_OK;
    }
    STDMETHODIMP DetachObject() override { std::lock_guard<std::mutex> l(_m); SafeRelease(_src); return S_OK; }

    // IMFAttributes, delegated to a plain attribute store.
    STDMETHODIMP GetItem(REFGUID k, PROPVARIANT* v) override { return _a->GetItem(k, v); }
    STDMETHODIMP GetItemType(REFGUID k, MF_ATTRIBUTE_TYPE* t) override { return _a->GetItemType(k, t); }
    STDMETHODIMP CompareItem(REFGUID k, REFPROPVARIANT v, BOOL* r) override { return _a->CompareItem(k, v, r); }
    STDMETHODIMP Compare(IMFAttributes* o, MF_ATTRIBUTES_MATCH_TYPE m, BOOL* r) override { return _a->Compare(o, m, r); }
    STDMETHODIMP GetUINT32(REFGUID k, UINT32* v) override { return _a->GetUINT32(k, v); }
    STDMETHODIMP GetUINT64(REFGUID k, UINT64* v) override { return _a->GetUINT64(k, v); }
    STDMETHODIMP GetDouble(REFGUID k, double* v) override { return _a->GetDouble(k, v); }
    STDMETHODIMP GetGUID(REFGUID k, GUID* v) override { return _a->GetGUID(k, v); }
    STDMETHODIMP GetStringLength(REFGUID k, UINT32* l) override { return _a->GetStringLength(k, l); }
    STDMETHODIMP GetString(REFGUID k, LPWSTR v, UINT32 n, UINT32* l) override { return _a->GetString(k, v, n, l); }
    STDMETHODIMP GetAllocatedString(REFGUID k, LPWSTR* v, UINT32* l) override { return _a->GetAllocatedString(k, v, l); }
    STDMETHODIMP GetBlobSize(REFGUID k, UINT32* n) override { return _a->GetBlobSize(k, n); }
    STDMETHODIMP GetBlob(REFGUID k, UINT8* b, UINT32 n, UINT32* l) override { return _a->GetBlob(k, b, n, l); }
    STDMETHODIMP GetAllocatedBlob(REFGUID k, UINT8** b, UINT32* n) override { return _a->GetAllocatedBlob(k, b, n); }
    STDMETHODIMP GetUnknown(REFGUID k, REFIID r, LPVOID* v) override { return _a->GetUnknown(k, r, v); }
    STDMETHODIMP SetItem(REFGUID k, REFPROPVARIANT v) override { return _a->SetItem(k, v); }
    STDMETHODIMP DeleteItem(REFGUID k) override { return _a->DeleteItem(k); }
    STDMETHODIMP DeleteAllItems() override { return _a->DeleteAllItems(); }
    STDMETHODIMP SetUINT32(REFGUID k, UINT32 v) override { return _a->SetUINT32(k, v); }
    STDMETHODIMP SetUINT64(REFGUID k, UINT64 v) override { return _a->SetUINT64(k, v); }
    STDMETHODIMP SetDouble(REFGUID k, double v) override { return _a->SetDouble(k, v); }
    STDMETHODIMP SetGUID(REFGUID k, REFGUID v) override { return _a->SetGUID(k, v); }
    STDMETHODIMP SetString(REFGUID k, LPCWSTR v) override { return _a->SetString(k, v); }
    STDMETHODIMP SetBlob(REFGUID k, const UINT8* b, UINT32 n) override { return _a->SetBlob(k, b, n); }
    STDMETHODIMP SetUnknown(REFGUID k, IUnknown* u) override { return _a->SetUnknown(k, u); }
    STDMETHODIMP LockStore() override { return _a->LockStore(); }
    STDMETHODIMP UnlockStore() override { return _a->UnlockStore(); }
    STDMETHODIMP GetCount(UINT32* n) override { return _a->GetCount(n); }
    STDMETHODIMP GetItemByIndex(UINT32 i, GUID* k, PROPVARIANT* v) override { return _a->GetItemByIndex(i, k, v); }
    STDMETHODIMP CopyAllItems(IMFAttributes* d) override { return _a->CopyAllItems(d); }

private:
    std::atomic<long> _ref{1};
    std::mutex _m;
    IMFAttributes* _a = nullptr;
    Source* _src = nullptr;
};

// ---------------------------------------------------------------- COM plumbing
class Factory : public IClassFactory
{
public:
    STDMETHODIMP QueryInterface(REFIID riid, void** ppv) override
    {
        if (riid == IID_IUnknown || riid == IID_IClassFactory) { *ppv = this; AddRef(); return S_OK; }
        *ppv = nullptr; return E_NOINTERFACE;
    }
    STDMETHODIMP_(ULONG) AddRef() override { return 2; }
    STDMETHODIMP_(ULONG) Release() override { return 1; }
    STDMETHODIMP CreateInstance(IUnknown* outer, REFIID riid, void** ppv) override
    {
        if (outer) return CLASS_E_NOAGGREGATION;
        MFStartup(MF_VERSION, MFSTARTUP_NOSOCKET);
        if (riid == IID_IMFActivate || riid == IID_IMFAttributes || riid == IID_IUnknown)
        {
            Activator* a = new Activator();
            HRESULT hr = a->QueryInterface(riid, ppv);
            a->Release();
            return hr;
        }
        Source* s = new Source(); // direct source (tests)
        HRESULT hr = s->Init();
        if (SUCCEEDED(hr)) hr = s->QueryInterface(riid, ppv);
        s->Release();
        return hr;
    }
    STDMETHODIMP LockServer(BOOL lock) override { if (lock) g_locks++; else g_locks--; return S_OK; }
};
static Factory g_factory;

BOOL WINAPI DllMain(HINSTANCE h, DWORD reason, void*)
{
    if (reason == DLL_PROCESS_ATTACH) { g_module = h; DisableThreadLibraryCalls(h); }
    return TRUE;
}

extern "C" HRESULT __stdcall DllGetClassObject(REFCLSID clsid, REFIID riid, void** ppv)
{
    if (clsid != CLSID_AvaTrackVCam) return CLASS_E_CLASSNOTAVAILABLE;
    return g_factory.QueryInterface(riid, ppv);
}

extern "C" HRESULT __stdcall DllCanUnloadNow() { return g_objects == 0 && g_locks == 0 ? S_OK : S_FALSE; }

static HRESULT SetKey(HKEY root, const wchar_t* path, const wchar_t* name, const wchar_t* value)
{
    HKEY k;
    LONG r = RegCreateKeyExW(root, path, 0, nullptr, 0, KEY_WRITE, nullptr, &k, nullptr);
    if (r != ERROR_SUCCESS) return HRESULT_FROM_WIN32(r);
    r = RegSetValueExW(k, name, 0, REG_SZ, (const BYTE*)value, (DWORD)((wcslen(value) + 1) * sizeof(wchar_t)));
    RegCloseKey(k);
    return HRESULT_FROM_WIN32(r);
}

extern "C" HRESULT __stdcall DllRegisterServer()
{
    wchar_t path[MAX_PATH];
    GetModuleFileNameW(g_module, path, MAX_PATH);
    wchar_t key[128];
    wsprintfW(key, L"Software\\Classes\\CLSID\\%s", kClsidStr);
    HRESULT hr = SetKey(HKEY_LOCAL_MACHINE, key, nullptr, kFriendly);
    wchar_t inproc[160];
    wsprintfW(inproc, L"%s\\InprocServer32", key);
    if (SUCCEEDED(hr)) hr = SetKey(HKEY_LOCAL_MACHINE, inproc, nullptr, path);
    if (SUCCEEDED(hr)) hr = SetKey(HKEY_LOCAL_MACHINE, inproc, L"ThreadingModel", L"Both");
    return hr;
}

extern "C" HRESULT __stdcall DllUnregisterServer()
{
    wchar_t key[128];
    wsprintfW(key, L"Software\\Classes\\CLSID\\%s", kClsidStr);
    LONG r = RegDeleteTreeW(HKEY_LOCAL_MACHINE, key);
    return r == ERROR_SUCCESS || r == ERROR_FILE_NOT_FOUND ? S_OK : HRESULT_FROM_WIN32(r);
}

// ---------------------------------------------------------------- app side
struct IMFVirtualCameraLite : IMFAttributes
{
    virtual HRESULT STDMETHODCALLTYPE AddDeviceSourceInfo(LPCWSTR) = 0;
    virtual HRESULT STDMETHODCALLTYPE AddProperty(const void*, ULONG, const BYTE*, ULONG) = 0;
    virtual HRESULT STDMETHODCALLTYPE AddRegistryEntry(LPCWSTR, LPCWSTR, DWORD, const BYTE*, ULONG) = 0;
    virtual HRESULT STDMETHODCALLTYPE Start(IMFAsyncCallback*) = 0;
    virtual HRESULT STDMETHODCALLTYPE Stop() = 0;
    virtual HRESULT STDMETHODCALLTYPE Remove() = 0;
    virtual HRESULT STDMETHODCALLTYPE GetMediaSource(IMFMediaSource**) = 0;
    // Order as in mfvirtualcamera.h (Windows SDK 10.0.22000+).
    virtual HRESULT STDMETHODCALLTYPE SendCameraProperty(REFGUID, ULONG, ULONG, void*, ULONG, void*, ULONG, ULONG*) = 0;
    virtual HRESULT STDMETHODCALLTYPE CreateSyncEvent(REFGUID, ULONG, ULONG, HANDLE, void**) = 0;
    virtual HRESULT STDMETHODCALLTYPE CreateSyncSemaphore(REFGUID, ULONG, ULONG, HANDLE, LONG, void**) = 0;
    virtual HRESULT STDMETHODCALLTYPE Shutdown() = 0;
};
typedef HRESULT(WINAPI* PFN_MFCreateVirtualCamera)(int type, int lifetime, int access, LPCWSTR friendlyName, LPCWSTR sourceId,
                                                   const GUID* categories, ULONG categoryCount, IMFVirtualCameraLite** vc);

static IMFVirtualCameraLite* g_vcam;
static HANDLE g_appMap;
static Shared* g_appShared;
static HRESULT g_lastError;

/// 1 when the COM source is registered (installed), else 0.
extern "C" __declspec(dllexport) int avcam_installed()
{
    wchar_t key[160];
    wsprintfW(key, L"Software\\Classes\\CLSID\\%s\\InprocServer32", kClsidStr);
    HKEY k;
    if (RegOpenKeyExW(HKEY_LOCAL_MACHINE, key, 0, KEY_READ, &k) != ERROR_SUCCESS) return 0;
    RegCloseKey(k);
    return 1;
}

/// 1 when this Windows has MFCreateVirtualCamera (Windows 11).
extern "C" __declspec(dllexport) int avcam_supported()
{
    HMODULE m = LoadLibraryW(L"mfsensorgroup.dll");
    return m && GetProcAddress(m, "MFCreateVirtualCamera") ? 1 : 0;
}

extern "C" __declspec(dllexport) int avcam_last_error() { return (int)g_lastError; }

/// Creates and starts the session camera (exists while AvaTrack runs). Returns 1 on success.
extern "C" __declspec(dllexport) int avcam_start()
{
    if (g_vcam) return 1;
    HMODULE m = LoadLibraryW(L"mfsensorgroup.dll");
    auto create = m ? (PFN_MFCreateVirtualCamera)GetProcAddress(m, "MFCreateVirtualCamera") : nullptr;
    if (!create) { g_lastError = E_NOTIMPL; return 0; }
    MFStartup(MF_VERSION, MFSTARTUP_NOSOCKET);
    GUID cats[3] = {KSCATEGORY_VIDEO_CAMERA_, KSCATEGORY_VIDEO_, KSCATEGORY_CAPTURE_};
    HRESULT hr = create(0 /*SoftwareCameraSource*/, 0 /*Session*/, 0 /*CurrentUser*/, kFriendly, kClsidStr, cats, 3, &g_vcam);
    if (SUCCEEDED(hr)) hr = g_vcam->Start(nullptr);
    if (FAILED(hr))
    {
        g_lastError = hr;
        if (g_vcam) { g_vcam->Shutdown(); g_vcam->Release(); g_vcam = nullptr; }
        return 0;
    }
    g_lastError = S_OK;
    return 1;
}

extern "C" __declspec(dllexport) void avcam_stop()
{
    if (g_vcam) { g_vcam->Remove(); g_vcam->Shutdown(); g_vcam->Release(); g_vcam = nullptr; }
    if (g_appShared) { UnmapViewOfFile(g_appShared); g_appShared = nullptr; }
    if (g_appMap) { CloseHandle(g_appMap); g_appMap = nullptr; }
}

/// Writes one 1280x720 RGBA frame (bottom-up when flipY). Returns 1 when a reader's shared memory exists.
extern "C" __declspec(dllexport) int avcam_write(const uint8_t* rgba, int width, int height, int flipY)
{
    if (!rgba || width != (int)W || height != (int)H) return 0;
    if (!g_appShared)
    {
        static DWORD lastTry;
        DWORD now = GetTickCount();
        if (now - lastTry < 1000) return 0;
        lastTry = now;
        g_appMap = OpenShared(&g_appShared);
        if (!g_appMap) return 0;
    }
    g_appShared->magic = kMagic;
    g_appShared->width = W;
    g_appShared->height = H;
    g_appShared->flipY = flipY ? 1 : 0;
    memcpy(g_appShared->rgba, rgba, (size_t)W * H * 4);
    MemoryBarrier();
    g_appShared->frame = g_appShared->frame + 1;
    return 1;
}
