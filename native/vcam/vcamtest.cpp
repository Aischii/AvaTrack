// Loads the source straight from the DLL (no registration) and pulls a few frames, checking sizes and pixels.
#include <windows.h>
#include <mfapi.h>
#include <mfidl.h>
#include <cstdio>
#include <vector>
static const CLSID CLSID_V = {0xb3f3a1c2, 0x6e0d, 0x4c55, {0x9a, 0x7e, 0x2f, 0x1d, 0x4e, 0x8a, 0x7c, 0x31}};
typedef HRESULT(__stdcall* GetCO)(REFCLSID, REFIID, void**);
typedef int (*WriteFn)(const unsigned char*, int, int, int);
int main()
{
    CoInitializeEx(nullptr, COINIT_MULTITHREADED);
    MFStartup(MF_VERSION);
    HMODULE m = LoadLibraryW(L"AvaTrackVirtualCamera.dll");
    auto gco = (GetCO)GetProcAddress(m, "DllGetClassObject");
    auto write = (WriteFn)GetProcAddress(m, "avcam_write");
    auto supported = (int (*)())GetProcAddress(m, "avcam_supported");
    printf("MFCreateVirtualCamera available: %d\n", supported());
    IClassFactory* f = nullptr;
    if (FAILED(gco(CLSID_V, IID_IClassFactory, (void**)&f))) { printf("FAIL factory\n"); return 1; }
    IMFMediaSource* src = nullptr;
    if (FAILED(f->CreateInstance(nullptr, IID_IMFMediaSource, (void**)&src))) { printf("FAIL source\n"); return 1; }
    IUnknown* ks = nullptr;
    const IID IID_KS = {0x28f54685, 0x06fd, 0x11d2, {0xb2, 0x7a, 0x00, 0xa0, 0xc9, 0x22, 0x31, 0x96}};
    printf("IKsControl: %s\n", SUCCEEDED(src->QueryInterface(IID_KS, (void**)&ks)) ? "yes" : "no");
    IMFPresentationDescriptor* pd = nullptr;
    src->CreatePresentationDescriptor(&pd);
    PROPVARIANT pos; PropVariantInit(&pos);
    HRESULT hr = src->Start(pd, nullptr, &pos);
    printf("Start: 0x%08lx\n", hr);
    IMFMediaStream* stream = nullptr;
    for (int i = 0; i < 3; i++)
    {
        IMFMediaEvent* e = nullptr;
        if (FAILED(src->GetEvent(MF_EVENT_FLAG_NO_WAIT, &e))) break;
        MediaEventType t; e->GetType(&t);
        printf("source event %lu\n", t);
        if (t == MENewStream) { PROPVARIANT v; e->GetValue(&v); v.punkVal->QueryInterface(IID_IMFMediaStream, (void**)&stream); PropVariantClear(&v); }
        e->Release();
    }
    if (!stream) { printf("FAIL no stream\n"); return 1; }
    // Write a red frame first (the source created the shared memory on Start).
    std::vector<unsigned char> red(1280 * 720 * 4);
    for (size_t i = 0; i < red.size(); i += 4) { red[i] = 255; red[i + 1] = 0; red[i + 2] = 0; red[i + 3] = 255; }
    printf("write: %d\n", write(red.data(), 1280, 720, 0));
    int samples = 0;
    for (int i = 0; i < 3; i++)
    {
        stream->RequestSample(nullptr);
        for (;;)
        {
            IMFMediaEvent* e = nullptr;
            if (FAILED(stream->GetEvent(MF_EVENT_FLAG_NO_WAIT, &e))) break;
            MediaEventType t; e->GetType(&t);
            if (t == MEMediaSample)
            {
                PROPVARIANT v; e->GetValue(&v);
                IMFSample* s = nullptr; v.punkVal->QueryInterface(IID_IMFSample, (void**)&s);
                IMFMediaBuffer* b = nullptr; s->ConvertToContiguousBuffer(&b);
                BYTE* p; DWORD len; b->Lock(&p, nullptr, &len);
                printf("sample %lu bytes, Y=%d U=%d V=%d\n", len, p[0], p[1280 * 720], p[1280 * 720 + 1]);
                b->Unlock(); b->Release(); s->Release(); PropVariantClear(&v);
                samples++;
            }
            e->Release();
        }
    }
    src->Stop();
    src->Shutdown();
    printf(samples == 3 ? "OK\n" : "FAIL samples\n");
    return samples == 3 ? 0 : 1;
}
