// Creates the session camera via the app exports, keeps it 8 s, prints the result. Needs the camera installed.
#include <windows.h>
#include <cstdio>
int main()
{
    CoInitializeEx(nullptr, COINIT_MULTITHREADED);
    HMODULE m = LoadLibraryW(L"AvaTrackVirtualCamera.dll");
    auto installed = (int (*)())GetProcAddress(m, "avcam_installed");
    auto start = (int (*)())GetProcAddress(m, "avcam_start");
    auto err = (int (*)())GetProcAddress(m, "avcam_last_error");
    auto stop = (void (*)())GetProcAddress(m, "avcam_stop");
    printf("installed=%d\n", installed());
    int ok = start();
    printf("start=%d hr=0x%08x\n", ok, (unsigned)err());
    fflush(stdout);
    if (ok) Sleep(8000);
    stop();
    printf("stopped\n");
    return ok ? 0 : 1;
}
