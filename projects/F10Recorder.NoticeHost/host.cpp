// One fixed loss warning. The only external input is a local cancellation event.
#define WIN32_LEAN_AND_MEAN
#define UNICODE
#define _WIN32_WINNT 0x0A00
#include <windows.h>
#include <aclapi.h>
#include <d3d11.h>
#include <dxgi1_2.h>
#include <dcomp.h>

#ifndef OFFLINE
constexpr DWORD styles = WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_NOACTIVATE |
                         WS_EX_TOOLWINDOW | WS_EX_TOPMOST;
#endif
constexpr int width = 360, height = 112;
static DWORD surface[height][width];
static WCHAR eventName[64] = L"Local\\F10.Loss.";

// Compare the foreground identity locally. Never perform an operation on a
// caller-supplied HWND. USER handles have 32 significant bits on Windows.
static DWORD foregroundId, displayId;
static_assert(ARRAYSIZE(eventName) >= ARRAYSIZE(L"Local\\F10.Loss.") + 48);
static bool request(const WCHAR* line, const WCHAR* image) {
    foregroundId = displayId = 0;
    if (*line++ != L'"' || !*image) return false;
    while (*image) if (*line++ != *image++) return false;
    for (WCHAR c : L"\" --loss-v2 ") if (c && *line++ != c) return false;
    auto suffix = eventName + ARRAYSIZE(L"Local\\F10.Loss.") - 1;
    for (int i = 0; i < 48; ++i) {
        WCHAR c = *line++;
        if (!(c >= '0' && c <= '9') && !(c >= 'a' && c <= 'f')) return false;
        DWORD digit = c <= '9' ? c - '0' : c - 'a' + 10;
        if (i < 8) foregroundId = foregroundId * 16 + digit;
        else if (i < 16) displayId = displayId * 16 + digit;
        suffix[i] = c;
    }
    return !*line && foregroundId && displayId;
}

// Match only a canonical device name from GetMonitorInfoW. The caller
// never supplies a device path or a position.
static bool matchesDisplay(const WCHAR* name) {
    for (WCHAR c : L"\\\\.\\DISPLAY") {
        if (!c) break;
        WCHAR actual = *name++;
        if (actual >= 'a' && actual <= 'z') actual -= 'a' - 'A';
        if (actual != c) return false;
    }
    if (*name < '1' || *name > '9') return false;
    DWORD number = 0;
    while (*name) {
        WCHAR c = *name++;
        if (c < '0' || c > '9') return false;
        DWORD digit = c - '0';
        if (number > (MAXDWORD - digit) / 10) return false;
        number = number * 10 + digit;
    }
    return number == displayId;
}

static bool allowed(DWORD ui, DWORD elevated, DWORD integrity) {
    return ui == EXPECT_UI && !elevated && integrity >= SECURITY_MANDATORY_MEDIUM_RID &&
           integrity < SECURITY_MANDATORY_HIGH_RID;
}


#ifndef OFFLINE
static bool tokenOK() {
    HANDLE token;
    if (!OpenProcessToken(GetCurrentProcess(),TOKEN_QUERY,&token)) return false;
    DWORD ui=0, len=0;
    TOKEN_ELEVATION elevation{};
    alignas(TOKEN_MANDATORY_LABEL) BYTE data[sizeof(TOKEN_MANDATORY_LABEL)+SECURITY_MAX_SID_SIZE];
    bool ok=GetTokenInformation(token,TokenUIAccess,&ui,sizeof ui,&len) &&
            GetTokenInformation(token,TokenElevation,&elevation,sizeof elevation,&len) &&
            GetTokenInformation(token,TokenIntegrityLevel,data,sizeof data,&len);
    CloseHandle(token);
    if (!ok) return false;
    PSID sid=reinterpret_cast<TOKEN_MANDATORY_LABEL*>(data)->Label.Sid;
    return IsValidSid(sid) && *GetSidSubAuthorityCount(sid)==1 &&
           allowed(ui,elevation.TokenIsElevated,*GetSidSubAuthority(sid,0));
}


static bool sameUser(HANDLE event) {
    HANDLE token;
    if (!OpenProcessToken(GetCurrentProcess(), TOKEN_QUERY, &token)) return false;
    alignas(TOKEN_USER) BYTE user[sizeof(TOKEN_USER) + SECURITY_MAX_SID_SIZE];
    DWORD size;
    bool ok = GetTokenInformation(token, TokenUser, user, sizeof user, &size);
    CloseHandle(token);
    PSID owner = nullptr;
    PSECURITY_DESCRIPTOR descriptor = nullptr;
    if (!ok || GetSecurityInfo(event, SE_KERNEL_OBJECT, OWNER_SECURITY_INFORMATION,
                               &owner, nullptr, nullptr, nullptr, &descriptor) != ERROR_SUCCESS)
        return false;
    ok = owner && EqualSid(owner, reinterpret_cast<TOKEN_USER*>(user)->User.Sid);
    LocalFree(descriptor);
    return ok;
}

#endif

// The 96% neutral background is premultiplied for DirectComposition.
// Keep the caution strip and text opaque, as on the dismissible card.
static DWORD cardPixel(int x, int y, DWORD rgb) {
    constexpr int radius = 12;
    int dx = radius - (x < width / 2 ? x : width - 1 - x);
    int dy = radius - (y < height / 2 ? y : height - 1 - y);
    if (dx > 0 && dy > 0 && dx * dx + dy * dy > radius * radius) return 0;
    if (x < 5) return 0xffe8b35a;
    return rgb == 0x1e1e1e ? 0xf51d1d1d : rgb | 0xff000000;
}

// Draw only built-in copy. No files, markup, caller graphics or window handles.
static bool prepare() {
    BITMAPINFO info{};
    info.bmiHeader.biSize = sizeof(BITMAPINFOHEADER);
    info.bmiHeader.biWidth = width;
    info.bmiHeader.biHeight = -height;
    info.bmiHeader.biPlanes = 1;
    info.bmiHeader.biBitCount = 32;
    void* bits = nullptr;
    HDC dc = CreateCompatibleDC(nullptr);
    if (!dc) return false;
    HBITMAP image = CreateDIBSection(dc, &info, DIB_RGB_COLORS, &bits, nullptr, 0);
    HFONT headingFont = CreateFontW(-14, 0, 0, 0, FW_SEMIBOLD, FALSE, FALSE, FALSE,
        DEFAULT_CHARSET, 0, 0, ANTIALIASED_QUALITY, 0, L"Segoe UI");
    HFONT detailFont = CreateFontW(-12, 0, 0, 0, FW_NORMAL, FALSE, FALSE, FALSE,
        DEFAULT_CHARSET, 0, 0, ANTIALIASED_QUALITY, 0, L"Segoe UI");
    bool ok = false;
    if (image && headingFont && detailFont && SelectObject(dc, image) && SelectObject(dc, headingFont)) {
        auto pixels = static_cast<DWORD*>(bits);
        for (int i = 0; i < width * height; ++i)
            pixels[i] = 0x1e1e1e;
        SetBkMode(dc, TRANSPARENT);
        SetTextColor(dc, RGB(242, 242, 242));
        constexpr WCHAR heading[] = L"F10   Selected window was unavailable";
        constexpr WCHAR detail[] = L"Check replay status in F10.";
        ok = TextOutW(dc, 20, 36, heading, ARRAYSIZE(heading)-1) &&
             SelectObject(dc, detailFont) &&
             SetTextColor(dc, RGB(184, 184, 184)) != CLR_INVALID &&
             TextOutW(dc, 20, 60, detail, ARRAYSIZE(detail)-1) && GdiFlush();
        if (ok) for (int y = 0; y < height; ++y) for (int x = 0; x < width; ++x)
            surface[y][x] = cardPixel(x, y, pixels[y * width + x] & 0x00ffffff);
    }
    DeleteDC(dc);
    if (headingFont) DeleteObject(headingFont);
    if (detailFont) DeleteObject(detailFont);
    if (image) DeleteObject(image);
    return ok;
}

// A passive copy must leave the right hand column free for ordinary
// actions. Use the same logical card size and top inset as the UI.
static bool placement(const RECT& bounds, UINT dpi, RECT& card) {
    if (dpi < 96 || dpi > 480) return false;
    int w = MulDiv(width, dpi, 96), h = MulDiv(height, dpi, 96);
    int gap = MulDiv(12, dpi, 96), top = MulDiv(105, dpi, 96);
    int available = bounds.right - bounds.left;
    if (available < w * 2 + gap || bounds.bottom - bounds.top < h + top) return false;
    int x = bounds.left + (available - w) / 2;
    if (x + w + gap > bounds.right - w) x = bounds.right - w * 2 - gap;
    card = { x, bounds.top + top, x + w, bounds.top + top + h };
    return true;
}

#ifndef OFFLINE
// Minimal COM ownership. No runtime, plug-in or dynamically selected renderer.
template<class T> struct Ref {
    T* p=nullptr;
    ~Ref(){if(p) p->Release();}
    T* operator->() const {return p;}
};
struct Compositor {
    Ref<ID3D11Device> dev;
    Ref<ID3D11DeviceContext> context;
    Ref<IDXGIDevice> dxgi;
    Ref<IDXGIAdapter> adapter;
    Ref<IDXGIFactory2> factory;
    Ref<IDXGISwapChain1> chain;
    Ref<IDCompositionDevice> compositor;
    Ref<IDCompositionTarget> target;
    Ref<IDCompositionVisual> visual;
    Ref<ID3D11Texture2D> texture;

    bool bind(HWND window, const RECT& card){
        D2D_MATRIX_3X2_F scale{};
        scale.m11 = float(card.right - card.left) / width;
        scale.m22 = float(card.bottom - card.top) / height;
        DXGI_SWAP_CHAIN_DESC1 desc{};
        desc.Width=width; desc.Height=height; desc.Format=DXGI_FORMAT_B8G8R8A8_UNORM;
        desc.SampleDesc.Count=1; desc.BufferUsage=DXGI_USAGE_RENDER_TARGET_OUTPUT;
        desc.BufferCount=2; desc.SwapEffect=DXGI_SWAP_EFFECT_FLIP_SEQUENTIAL;
        desc.AlphaMode=DXGI_ALPHA_MODE_PREMULTIPLIED;
        if(D3D11CreateDevice(nullptr,D3D_DRIVER_TYPE_HARDWARE,nullptr,D3D11_CREATE_DEVICE_BGRA_SUPPORT,
             nullptr,0,D3D11_SDK_VERSION,&dev.p,nullptr,&context.p)!=S_OK ||
           dev->QueryInterface(IID_PPV_ARGS(&dxgi.p))!=S_OK ||
           dxgi->GetAdapter(&adapter.p)!=S_OK || adapter->GetParent(IID_PPV_ARGS(&factory.p))!=S_OK ||
           factory->CreateSwapChainForComposition(dev.p,&desc,nullptr,&chain.p)!=S_OK ||
           DCompositionCreateDevice(dxgi.p,IID_PPV_ARGS(&compositor.p))!=S_OK ||
           compositor->CreateTargetForHwnd(window,TRUE,&target.p)!=S_OK ||
           compositor->CreateVisual(&visual.p)!=S_OK || visual->SetContent(chain.p)!=S_OK ||
           visual->SetTransform(scale)!=S_OK ||
           target->SetRoot(visual.p)!=S_OK || chain->GetBuffer(0,IID_PPV_ARGS(&texture.p))!=S_OK)
            return false;
        context->UpdateSubresource(texture.p,0,nullptr,surface,sizeof surface[0],0);
        return chain->Present(1,0)==S_OK && compositor->Commit()==S_OK &&
               compositor->WaitForCommitCompletion()==S_OK;
    }
};


static bool fullscreen(HWND source, RECT& bounds) {
    MONITORINFOEXW info{};
    info.cbSize = sizeof info;
    return source && DWORD(reinterpret_cast<ULONG_PTR>(source)) == foregroundId &&
        source != GetDesktopWindow() && source != GetShellWindow() &&
        source == GetForegroundWindow() && !IsIconic(source) && IsWindowVisible(source) &&
        GetMonitorInfoW(MonitorFromWindow(source, MONITOR_DEFAULTTONULL), &info) &&
        matchesDisplay(info.szDevice) &&
        GetWindowRect(source, &bounds) && EqualRect(&bounds, &info.rcMonitor) &&
        bounds.right - bounds.left >= width && bounds.bottom - bounds.top >= height + 32;
}

static bool valid(HWND window, BOOL shown) {
    DWORD affinity = 0;
    return (DWORD(GetWindowLongPtrW(window, GWL_EXSTYLE)) & styles) == styles &&
        GetWindowDisplayAffinity(window, &affinity) && affinity == 0x11 &&
        !!IsWindowVisible(window) == !!shown;
}
static LRESULT CALLBACK passive(HWND window, UINT msg, WPARAM w, LPARAM l){
    switch(msg){
        case WM_MOUSEACTIVATE: return MA_NOACTIVATE;
        case WM_NCHITTEST: return HTTRANSPARENT;
        case WM_CLOSE: case WM_DISPLAYCHANGE: case WM_DPICHANGED: PostQuitMessage(1);return 0;
        case WM_SYSCOMMAND: case WM_GETOBJECT: case WM_HELP: return 0;
        case WM_SETTEXT: case WM_COPYDATA: case WM_DROPFILES: case WM_COMMAND: return 0;
        default: return DefWindowProcW(window,msg,w,l);
    }
}
static bool visibility(HWND window,bool show){
    return SetWindowPos(window,nullptr,0,0,0,0,SWP_NOACTIVATE | SWP_NOMOVE |
        SWP_NOSIZE | SWP_NOZORDER | (show ? SWP_SHOWWINDOW : SWP_HIDEWINDOW))!=FALSE;
}

static DWORD display(HWND window, HWND source, HANDLE stop, const RECT& bounds) {
    Compositor compositor;
    if (!SetLayeredWindowAttributes(window, 0, 255, LWA_ALPHA) ||
        !SetWindowDisplayAffinity(window, 0x11) || !valid(window, FALSE)) return 5;
    RECT card{}, current{};
    if (!placement(bounds, GetDpiForWindow(window), card) ||
        !SetWindowPos(window, nullptr, card.left, card.top, card.right - card.left, card.bottom - card.top,
                      SWP_NOZORDER | SWP_NOACTIVATE) ||
        !GetWindowRect(window, &current) || !EqualRect(&current, &card) ||
        !compositor.bind(window, card)) return 6;
    if (!fullscreen(source, current) || !EqualRect(&current, &bounds) ||
        WaitForSingleObject(stop, 0) != WAIT_TIMEOUT || !valid(window, FALSE)) return 7;
    ULONGLONG start = GetTickCount64();
    if (!visibility(window, true)) return 8;
    DWORD result = 8;
    while (valid(window, TRUE) && fullscreen(source, current) && EqualRect(&current, &bounds)) {
        MSG message;
        for (int i = 0; i < 16 && PeekMessageW(&message, nullptr, 0, 0, PM_REMOVE); ++i) {
            if (message.message == WM_QUIT) return 8;
            if (message.hwnd == window && (message.message == WM_PAINT || message.message == WM_CLOSE))
                DispatchMessageW(&message);
        }
        DWORD wait = WaitForSingleObject(stop, 32);
        if (wait == WAIT_OBJECT_0 || GetTickCount64() - start >= 4000) { result = 0; break; }
        if (wait != WAIT_TIMEOUT) break;
    }
    return visibility(window, false) ? result : 9;
}

static DWORD show(HANDLE stop) {
    RECT bounds{};
    HWND source = GetForegroundWindow();
    if (!sameUser(stop) || WaitForSingleObject(stop, 0) != WAIT_TIMEOUT ||
        !fullscreen(source, bounds) || !prepare()) return 4;
    WNDCLASSW cls{};
    cls.hInstance = GetModuleHandleW(nullptr);
    cls.lpfnWndProc = passive;
    cls.lpszClassName = L"F10LossV2";
    if (!RegisterClassW(&cls)) return 5;
    HWND window = CreateWindowExW(styles, cls.lpszClassName, L"", WS_POPUP,
        bounds.left, bounds.top, width, height, nullptr, nullptr, cls.hInstance, nullptr);
    if (!window) return 5;
    DWORD result = display(window, source, stop, bounds);
    DestroyWindow(window);
    return result;
}

static DWORD run() {
    WCHAR path[MAX_PATH];
    DWORD size = GetModuleFileNameW(nullptr, path, MAX_PATH);
    if (!size || size >= MAX_PATH || !request(GetCommandLineW(), path)) return 2;
    if (!tokenOK() || !SetProcessDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2))
        return 3;
    HANDLE stop = OpenEventW(SYNCHRONIZE | READ_CONTROL, FALSE, eventName);
    if (!stop) return 4;
    DWORD result = show(stop);
    CloseHandle(stop);
    return result;
}
#else
static DWORD run() {
    constexpr WCHAR image[] = L"F10.exe";
    if (!request(L"\"F10.exe\" --loss-v2 89abcdef000000020123456789abcdef0123456789abcdef", image) ||
        foregroundId != 0x89abcdef || displayId != 2 ||
        lstrcmpW(eventName, L"Local\\F10.Loss.89abcdef000000020123456789abcdef0123456789abcdef") ||
        !matchesDisplay(L"\\\\.\\DISPLAY2") || !matchesDisplay(L"\\\\.\\display2") ||
        matchesDisplay(L"\\\\.\\DISPLAY3") || matchesDisplay(L"\\\\.\\DISPLAY02") ||
        matchesDisplay(L"\\\\.\\DISPLAY4294967298") || matchesDisplay(L"\\\\.\\DISPLAY2 ") ||
        matchesDisplay(L"DISPLAY2") || matchesDisplay(L"") ||
        request(L"\"F10.exe\" --loss-v1 89abcdef0123456789abcdef0123456789abcdef", image) ||
        request(L"\"F10.exe\" --loss-v2 89abcdef000000000123456789abcdef0123456789abcdef", image) ||
        request(L"\"F10.exe\" --loss-v2 00000000000000020123456789abcdef0123456789abcdef", image) ||
        request(L"\"F10.exe\" --loss-v2 89abcdef000000020123456789abcdef0123456789abcdef ", image) ||
        request(L"\"F10.exe\" --loss-v2 89abcdef000000020123456789abcdef0123456789abcde/", image) ||
        request(L"\"F10.exe\" --loss-v2 89abcdef000000020123456789abcdef0123456789abcde", image) ||
        request(L"\"F10.exe\" --other", image) || request(L"\"F10.exe\" --loss-v2 ", image))
        return 2;
    if (!allowed(EXPECT_UI, 0, 0x2100) || allowed(1-EXPECT_UI, 0, 0x2100) ||
        allowed(EXPECT_UI, 1, 0x2100) || allowed(EXPECT_UI, 0, 0x3000) ||
        allowed(EXPECT_UI, 0, 0x1000)) return 3;
    RECT card{};
    if (!placement({0, 0, 1920, 1080}, 96, card) || card.left != 780 || card.top != 105 ||
        !placement({-1600, 0, 0, 900}, 144, card) || card.left != -1098 || card.top != 158 ||
        card.right != -558 || card.bottom != 326 ||
        placement({0, 0, 720, 1080}, 96, card) || placement({0, 0, 1920, 1080}, 0, card)) return 6;
    if (!prepare() || surface[0][0] != 0 || surface[height - 1][width - 1] != 0 ||
        surface[height / 2][0] != 0xffe8b35a || surface[height / 2][width - 1] != 0xf51d1d1d)
        return 4;
    bool title = false, detail = false;
    for (int y = 0; y < height; ++y) {
        for (int x = 20; x < width - 12; ++x) {
            title |= y < height / 2 && surface[y][x] == 0xfff2f2f2;
            detail |= y >= height / 2 && surface[y][x] == 0xffb8b8b8;
        }
    }
    if (!title || !detail) return 5;
    return 0;
}
#endif
// Run the presentation on one dedicated thread. The entry thread never
// acquires a window or device and can stop only this process on timeout.
static DWORD WINAPI presentOnce(void*){
    DWORD result=run();

    return result;
}
extern "C" void entry(){
    if(!SetDefaultDllDirectories(LOAD_LIBRARY_SEARCH_SYSTEM32)) ExitProcess(1);
    HANDLE task=CreateThread(nullptr,0,presentOnce,nullptr,0,nullptr);
    if(!task) ExitProcess(10);
    DWORD wait=WaitForSingleObject(task,8000);
    if(wait!=WAIT_OBJECT_0){
        DWORD reason=wait==WAIT_TIMEOUT ? 11u : 12u;
        TerminateProcess(GetCurrentProcess(),reason);
        ExitProcess(reason);
    }
    DWORD result=0;
    bool ok=GetExitCodeThread(task,&result)!=FALSE;
    CloseHandle(task);
    ExitProcess(ok ? result : 13u);
}
