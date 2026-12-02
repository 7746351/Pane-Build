#pragma once
#include <wtsapi32.h>
#include <memory>
#pragma comment(lib,"wtsapi32.lib")

namespace pane::longshot {
struct Border {
    HWND window{};
    HHOOK hook{};
    HWINEVENTHOOK values{};
    RECT area{};
    ULONGLONG activity{};
    unsigned down{};
    bool lost{},watched{};
    int oldTop=-1,oldBottom=-1,oldThickness{};
    DWORD oldColor{},oldAccent{};
};
inline thread_local Border* current{};
inline void CALLBACK valueChanged(HWINEVENTHOOK,DWORD,HWND,LONG,LONG,DWORD,DWORD) {
    if (current) current->activity=GetTickCount64();
}

inline LRESULT CALLBACK mouse(int code,WPARAM msg,LPARAM param) {
    if (code==HC_ACTION && current) {
        auto data=reinterpret_cast<const MSLLHOOKSTRUCT*>(param);
        if (PtInRect(&current->area,data->pt) && (msg==WM_MOUSEWHEEL || msg==WM_LBUTTONUP ||
            (msg==WM_MOUSEMOVE && (GetAsyncKeyState(VK_LBUTTON)&0x8000)))) {
            current->activity=GetTickCount64();
            if (msg==WM_MOUSEWHEEL && GET_WHEEL_DELTA_WPARAM(data->mouseData)<0) current->down++;
        }
    }
    return CallNextHookEx(nullptr,code,msg,param);
}
inline LRESULT CALLBACK borderProc(HWND hwnd,UINT msg,WPARAM w,LPARAM l) {
    auto b=reinterpret_cast<Border*>(GetWindowLongPtrW(hwnd,GWLP_USERDATA));
    if (msg==WM_NCCREATE) SetWindowLongPtrW(hwnd,GWLP_USERDATA,reinterpret_cast<LONG_PTR>(reinterpret_cast<CREATESTRUCTW*>(l)->lpCreateParams));
    if (b && (msg==WM_DISPLAYCHANGE || (msg==WM_WTSSESSION_CHANGE && (w==WTS_SESSION_LOCK || w==WTS_REMOTE_DISCONNECT ||
        w==WTS_CONSOLE_DISCONNECT)))) b->lost=true;
    if (msg==WM_NCHITTEST) return HTTRANSPARENT;
    return DefWindowProcW(hwnd,msg,w,l);
}
inline HRESULT draw(Border& b,RECT area,int top,int bottom,DWORD color,DWORD accent) {
    bool moved=!EqualRect(&b.area,&area);
    b.area=area;
    UINT dpi=GetDpiForWindow(b.window);
    int t=std::max(1,MulDiv(2,dpi,96)), dash=std::max(1,MulDiv(6,dpi,96));
    int w=area.right-area.left+2*t,h=area.bottom-area.top+2*t;
    if (t==b.oldThickness && top==b.oldTop && bottom==b.oldBottom && color==b.oldColor && accent==b.oldAccent) {
        if (moved) SetWindowPos(b.window,HWND_TOPMOST,area.left-t,area.top-t,w,h,SWP_NOACTIVATE);
        return S_OK;
    }
    HDC dc=CreateCompatibleDC(nullptr);
    BITMAPINFO info{}; info.bmiHeader={sizeof(BITMAPINFOHEADER),w,-h,1,32,BI_RGB};
    DWORD* pixels{};
    HBITMAP dib=CreateDIBSection(dc,&info,DIB_RGB_COLORS,reinterpret_cast<void**>(&pixels),nullptr,0);
    if (!dc || !dib) { if(dc) DeleteDC(dc); if(dib) DeleteObject(dib); return E_OUTOFMEMORY; }
    auto old=SelectObject(dc,dib);
    auto line=0xff000000u|color;
    DWORD hatch=0x42000000u|(((accent>>16&255)*66/255)<<16)|(((accent>>8&255)*66/255)<<8)|((accent&255)*66/255);
    for (int y=0;y<h;y++) {
        DWORD* row=pixels+size_t(y)*w;
        if (y<t || y>=h-t) std::fill(row,row+w,line);
        else {
            std::fill(row,row+t,line); std::fill(row+w-t,row+w,line);
            if (y<t+top || y>=h-t-bottom)
                for (int x=t;x<w-t;x++) row[x]=(x+y)%(2*dash)<dash?hatch:0;
            else std::fill(row+t,row+w-t,0);
        }
    }
    POINT at{area.left-t,area.top-t},zero{}; SIZE sz{w,h}; BLENDFUNCTION blend{AC_SRC_OVER,0,255,AC_SRC_ALPHA};
    BOOL ok=UpdateLayeredWindow(b.window,nullptr,&at,&sz,dc,&zero,0,&blend,ULW_ALPHA);
    SelectObject(dc,old); DeleteObject(dib); DeleteDC(dc);
    if (!ok) return E_FAIL;
    SetWindowPos(b.window,HWND_TOPMOST,0,0,0,0,SWP_NOMOVE|SWP_NOSIZE|SWP_NOACTIVATE|SWP_SHOWWINDOW);
    b.oldThickness=t; b.oldTop=top; b.oldBottom=bottom; b.oldColor=color; b.oldAccent=accent;
    return S_OK;
}
}
extern "C" __declspec(dllexport) HRESULT PaneLongBorderOpen(RECT area,HWND source,pane::longshot::Border** out) noexcept {
    using namespace pane::longshot;
    try {
        auto b=std::make_unique<Border>();
        WNDCLASSW cls{}; cls.hInstance=GetModuleHandleW(nullptr); cls.lpfnWndProc=borderProc; cls.lpszClassName=L"PaneLongShotBorder";
        if (!RegisterClassW(&cls) && GetLastError()!=ERROR_CLASS_ALREADY_EXISTS) return HRESULT_FROM_WIN32(GetLastError());
        b->area=area;
        b->window=CreateWindowExW(WS_EX_LAYERED|WS_EX_TRANSPARENT|WS_EX_TOOLWINDOW|WS_EX_NOACTIVATE|WS_EX_TOPMOST,
            cls.lpszClassName,L"",WS_POPUP,area.left,area.top,1,1,nullptr,nullptr,cls.hInstance,b.get());
        if (!b->window) return HRESULT_FROM_WIN32(GetLastError());
        if (!SetWindowDisplayAffinity(b->window,WDA_EXCLUDEFROMCAPTURE)) {
            auto error=HRESULT_FROM_WIN32(GetLastError()); DestroyWindow(b->window); return error;
        }
        b->watched=WTSRegisterSessionNotification(b->window,NOTIFY_FOR_THIS_SESSION)!=FALSE;
        b->hook=SetWindowsHookExW(WH_MOUSE_LL,mouse,GetModuleHandleW(nullptr),0);
        if (!b->hook || !b->watched) {
            if (b->hook) UnhookWindowsHookEx(b->hook);
            if (b->watched) WTSUnRegisterSessionNotification(b->window);
            DestroyWindow(b->window); return E_FAIL;
        }
        DWORD pid{};
        if (source && GetWindowThreadProcessId(source,&pid))
            b->values=SetWinEventHook(EVENT_OBJECT_VALUECHANGE,EVENT_OBJECT_VALUECHANGE,nullptr,valueChanged,pid,0,WINEVENT_OUTOFCONTEXT);
        current=b.get(); *out=b.release(); return S_OK;
    } catch (...) { return winrt::to_hresult(); }
}
extern "C" __declspec(dllexport) HRESULT PaneLongBorderDraw(pane::longshot::Border* b,RECT area,int top,int bottom,DWORD color,DWORD accent) {
    return pane::longshot::draw(*b,area,top,bottom,color,accent);
}
extern "C" __declspec(dllexport) int PaneLongActivity(pane::longshot::Border* b,unsigned* down) {
    *down=b->down; b->down=0;
    return b->lost?-1:(GetTickCount64()-b->activity<650?1:0);
}
extern "C" __declspec(dllexport) void PaneLongBorderClose(pane::longshot::Border* b) {
    if (pane::longshot::current==b) pane::longshot::current=nullptr;
    if (b->values) UnhookWinEvent(b->values);
    UnhookWindowsHookEx(b->hook); WTSUnRegisterSessionNotification(b->window); DestroyWindow(b->window); delete b;
}
extern "C" __declspec(dllexport) BOOL PaneLongWheel() {
    INPUT input{}; input.type=INPUT_MOUSE; input.mi.dwFlags=MOUSEEVENTF_WHEEL; input.mi.mouseData=DWORD(-WHEEL_DELTA);
    return SendInput(1,&input,sizeof(input))==1;
}
