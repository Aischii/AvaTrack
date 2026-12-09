#include <windows.h>
#include <cstdio>
#include <cstdint>
#include <vector>
extern "C" {
int avt_cam_count(); int avt_cam_name(int, wchar_t*, int);
void* avt_cam_open(const wchar_t*, int, int, int, int*, int*, int*, char*);
int avt_cam_read(void*, uint8_t*, int, int64_t*); void avt_cam_close(void*); long avt_cam_error(void*); int avt_cam_running(void*);
}
int main(int argc, char** argv) {
  int n = avt_cam_count(); printf("cameras: %d\n", n);
  for (int i = 0; i < n; i++) { wchar_t b[256]; avt_cam_name(i, b, 256); wprintf(L"  %d: %ls\n", i, b); }
  int sizes[][2] = {{1280,720},{640,480}};
  for (auto& s : sizes) {
    int w=0,h=0,f=0; char fmt[16]={0};
    void* c = avt_cam_open(L"Brio 100", s[0], s[1], 30, &w, &h, &f, fmt);
    if (!c) { printf("open %dx%d failed\n", s[0], s[1]); continue; }
    std::vector<uint8_t> buf((size_t)w*h*4); int64_t id=0; int frames=0;
    DWORD t0=GetTickCount(); while (GetTickCount()-t0 < 3000) { if (avt_cam_read(c, buf.data(), (int)buf.size(), &id)) frames++; Sleep(2);} 
    printf("err=%08lx running=%d ", avt_cam_error(c), avt_cam_running(c)); printf("asked %dx%d -> %dx%d %s %d fps nominal, measured %.1f fps, centre pixel %d,%d,%d\n", s[0], s[1], w, h, fmt, f, frames/3.0,
      buf[(h/2*w+w/2)*4], buf[(h/2*w+w/2)*4+1], buf[(h/2*w+w/2)*4+2]);
    avt_cam_close(c);
  }
}
