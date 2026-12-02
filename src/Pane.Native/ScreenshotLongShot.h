#pragma once
#include "ScreenshotLongShotAcquire.h"
#include <memory>
#include <vector>
#include <cstring>
#pragma comment(lib,"dxgi.lib")

namespace pane::longshot {
using winrt::com_ptr;
using winrt::check_hresult;

struct DesktopDuplication {
    com_ptr<IDXGIOutputDuplication> duplication;
    com_ptr<ID3D11Device> device;
    com_ptr<ID3D11DeviceContext> context;
    com_ptr<ID3D11Texture2D> staging;
    DXGI_MODE_ROTATION rotation{};
    D3D11_BOX box{};
    std::vector<RECT> dirty;
    std::vector<DXGI_OUTDUPL_MOVE_RECT> moves;

    HRESULT open(RECT area,HMONITOR monitor) {
        com_ptr<IDXGIFactory1> factory;
        check_hresult(CreateDXGIFactory1(__uuidof(IDXGIFactory1),factory.put_void()));
        for (UINT a=0;;a++) {
            com_ptr<IDXGIAdapter1> adapter;
            auto result=factory->EnumAdapters1(a,adapter.put());
            if (result==DXGI_ERROR_NOT_FOUND) return result;
            check_hresult(result);
            for (UINT o=0;;o++) {
                com_ptr<IDXGIOutput> output;
                auto hr=adapter->EnumOutputs(o,output.put());
                if (hr==DXGI_ERROR_NOT_FOUND) break;
                check_hresult(hr);
                DXGI_OUTPUT_DESC desc{};
                check_hresult(output->GetDesc(&desc));
                if (!desc.AttachedToDesktop || desc.Monitor!=monitor) continue;
                const RECT r=desc.DesktopCoordinates;
                if (area.right>r.right || area.bottom>r.bottom) winrt::throw_hresult(E_INVALIDARG);
                check_hresult(D3D11CreateDevice(adapter.get(),D3D_DRIVER_TYPE_UNKNOWN,nullptr,D3D11_CREATE_DEVICE_BGRA_SUPPORT,
                    nullptr,0,D3D11_SDK_VERSION,device.put(),nullptr,context.put()));
                check_hresult(output.as<IDXGIOutput1>()->DuplicateOutput(device.get(),duplication.put()));
                rotation=desc.Rotation;
                LONG x=area.left-r.left, y=area.top-r.top, w=area.right-area.left, h=area.bottom-area.top;
                LONG mw=r.right-r.left, mh=r.bottom-r.top;
                RECT crop{x,y,x+w,y+h};
                if (rotation==DXGI_MODE_ROTATION_ROTATE90) crop={y,mw-x-w,y+h,mw-x};
                if (rotation==DXGI_MODE_ROTATION_ROTATE180) crop={mw-x-w,mh-y-h,mw-x,mh-y};
                if (rotation==DXGI_MODE_ROTATION_ROTATE270) crop={mh-y-h,x,mh-y,x+w};
                box={UINT(crop.left),UINT(crop.top),0,UINT(crop.right),UINT(crop.bottom),1};
                D3D11_TEXTURE2D_DESC texture{};
                texture.Width=box.right-box.left; texture.Height=box.bottom-box.top;
                texture.MipLevels=texture.ArraySize=texture.SampleDesc.Count=1;
                texture.Format=DXGI_FORMAT_B8G8R8A8_UNORM; texture.Usage=D3D11_USAGE_STAGING;
                texture.CPUAccessFlags=D3D11_CPU_ACCESS_READ;
                check_hresult(device->CreateTexture2D(&texture,nullptr,staging.put()));
                return S_OK;
            }
        }
    }
    HRESULT copy(const DXGI_OUTDUPL_FRAME_INFO& info,IDXGIResource* resource,BYTE* dest,bool first,int w,int h) {
        if (!first && rotation==DXGI_MODE_ROTATION_IDENTITY && info.TotalMetadataBufferSize) {
            // 只移动了鼠标或其它窗口刷新时，不下载选区纹理。
            UINT size=info.TotalMetadataBufferSize,dirtyBytes{},moveBytes{};
            dirty.resize((size+sizeof(RECT)-1)/sizeof(RECT));
            moves.resize((size+sizeof(DXGI_OUTDUPL_MOVE_RECT)-1)/sizeof(DXGI_OUTDUPL_MOVE_RECT));
            if (SUCCEEDED(duplication->GetFrameDirtyRects(size,dirty.data(),&dirtyBytes)) &&
                SUCCEEDED(duplication->GetFrameMoveRects(size,moves.data(),&moveBytes))) {
                RECT region{LONG(box.left),LONG(box.top),LONG(box.right),LONG(box.bottom)};
                auto hits=[&](const RECT& r){RECT intersection{};return IntersectRect(&intersection,&region,&r)!=FALSE;};
                bool touched=std::any_of(dirty.begin(),dirty.begin()+dirtyBytes/sizeof(RECT),hits);
                for (size_t i=0;!touched && i<moveBytes/sizeof(DXGI_OUTDUPL_MOVE_RECT);i++) touched=hits(moves[i].DestinationRect);
                if (!touched) return S_FALSE;
            }
        }
        com_ptr<ID3D11Texture2D> texture;
        check_hresult(resource->QueryInterface(IID_PPV_ARGS(texture.put())));
        context->CopySubresourceRegion(staging.get(),0,0,0,0,texture.get(),0,&box);
        D3D11_MAPPED_SUBRESOURCE map{};
        check_hresult(context->Map(staging.get(),0,D3D11_MAP_READ,0,&map));
        for (int y=0;y<h;y++) {
            auto data=static_cast<BYTE*>(map.pData);
            if (rotation<=DXGI_MODE_ROTATION_IDENTITY) memcpy(dest+size_t(y)*w*4,data+size_t(y)*map.RowPitch,w*4);
            else for (int x=0;x<w;x++) {
                int sx=x,sy=y;
                if (rotation==DXGI_MODE_ROTATION_ROTATE90) {sx=y;sy=w-1-x;}
                if (rotation==DXGI_MODE_ROTATION_ROTATE180) {sx=w-1-x;sy=h-1-y;}
                if (rotation==DXGI_MODE_ROTATION_ROTATE270) {sx=h-1-y;sy=x;}
                memcpy(dest+(size_t(y)*w+x)*4,data+size_t(sy)*map.RowPitch+sx*4,4);
            }
        }
        context->Unmap(staging.get(),0);
        return S_OK;
    }

    HRESULT read(BYTE* dest,bool first,int w,int h) {
        com_ptr<IDXGIResource> resource;
        return readPresentedFrame(first,300,GetTickCount64,[&](DWORD timeout,DXGI_OUTDUPL_FRAME_INFO& info) {
            return duplication->AcquireNextFrame(timeout,&info,resource.put());
        },[&] { resource=nullptr; duplication->ReleaseFrame(); },[&](const DXGI_OUTDUPL_FRAME_INFO& info) {
            return copy(info,resource.get(),dest,first,w,h);
        });
    }
};

struct Dib {
    HDC dc{};
    HBITMAP bitmap{};
    HGDIOBJ old{};
    BYTE* bits{};
    int stride{};
    ~Dib() {
        if (old) SelectObject(dc,old);
        if (bitmap) DeleteObject(bitmap);
        if (dc) DeleteDC(dc);
    }
    void open(int w,int h) {
        dc=CreateCompatibleDC(nullptr);
        winrt::check_bool(dc);
        BITMAPINFO info{};
        info.bmiHeader={sizeof(BITMAPINFOHEADER),w,-h,1,32,BI_RGB};
        bitmap=CreateDIBSection(dc,&info,DIB_RGB_COLORS,reinterpret_cast<void**>(&bits),nullptr,0);
        winrt::check_bool(bitmap);
        old=SelectObject(dc,bitmap);
        winrt::check_bool(old);
        stride=w*4;
    }
};

struct Source {
    HWND hwnd{};
    DWORD pid{};
    RECT area{},initial{};
    std::unique_ptr<DesktopDuplication> desktop;
    std::unique_ptr<pane_record::Capture> graphics;
    std::unique_ptr<Dib> dib;
    std::unique_ptr<Source> region;
    int width() const { return area.right-area.left; }
    int height() const { return area.bottom-area.top; }
    size_t bytes() const { return size_t(width())*height()*4; }

    RECT location() const {
        if (!hwnd) return area;
        RECT now{};
        DWORD owner{};
        if (!GetWindowThreadProcessId(hwnd,&owner) || owner!=pid || IsIconic(hwnd) || IsHungAppWindow(hwnd) || !IsWindowVisible(hwnd) ||
            !GetWindowRect(hwnd,&now) || now.right-now.left!=initial.right-initial.left ||
            now.bottom-now.top!=initial.bottom-initial.top) winrt::throw_hresult(HRESULT_FROM_WIN32(ERROR_INVALID_WINDOW_HANDLE));
        RECT r=area;
        OffsetRect(&r,now.left-initial.left,now.top-initial.top);
        return r;
    }
    void openDib(int w,int h) {
        DWORD affinity{};
        if (hwnd && GetWindowDisplayAffinity(hwnd,&affinity) && affinity!=WDA_NONE)
            winrt::throw_hresult(E_ACCESSDENIED);
        dib=std::make_unique<Dib>();
        dib->open(w,h);
    }
    bool openGraphics() {
        try {
            graphics=std::make_unique<pane_record::Capture>(hwnd,area,width(),height(),false);
            return true;
        } catch (const winrt::hresult_error&) { return false; }
    }
    void open() {
        if (hwnd) {
            if (!GetWindowThreadProcessId(hwnd,&pid) || !GetWindowRect(hwnd,&initial) || IsIconic(hwnd)) winrt::throw_hresult(E_INVALIDARG);
            RECT clipped{};
            if (!IntersectRect(&clipped,&area,&initial) || !EqualRect(&clipped,&area)) winrt::throw_hresult(E_INVALIDARG);
            if (!openGraphics()) openDib(initial.right-initial.left,initial.bottom-initial.top);
            return;
        }
        auto monitor=MonitorFromPoint({area.left,area.top},MONITOR_DEFAULTTONULL);
        if (!monitor) winrt::throw_hresult(DXGI_ERROR_NOT_FOUND);
        MONITORINFO info{sizeof(info)};
        winrt::check_bool(GetMonitorInfoW(monitor,&info));
        if (area.right>info.rcMonitor.right || area.bottom>info.rcMonitor.bottom) winrt::throw_hresult(E_INVALIDARG);
        desktop=std::make_unique<DesktopDuplication>();
        try {
            if (SUCCEEDED(desktop->open(area,monitor))) return;
        } catch (const winrt::hresult_error&) {}
        desktop.reset();
        if (!openGraphics()) openDib(width(),height());
    }
    HRESULT readGraphics(BYTE* dest,bool first,const RECT& current) {
        const auto deadline=GetTickCount64()+500;
        RECT bounds{};
        for (;;) {
            auto hr=graphics->read(dest,&bounds,hwnd?&current:nullptr);
            if (hr!=S_FALSE || !first) return hr;
            if (GetTickCount64()>=deadline) return DXGI_ERROR_WAIT_TIMEOUT;
            Sleep(4);
        }
    }
    HRESULT screenCopy(BYTE* dest) {
        HDC screen=GetDC(nullptr);
        if (!screen) return E_FAIL;
        BOOL ok=BitBlt(dib->dc,0,0,width(),height(),screen,area.left,area.top,SRCCOPY|CAPTUREBLT);
        ReleaseDC(nullptr,screen);
        if (!ok || !GdiFlush()) return E_FAIL;
        memcpy(dest,dib->bits,bytes());
        return S_OK;
    }
    HRESULT readRegion(BYTE* dest,bool first,const RECT& current) {
        if (!region || !EqualRect(&current,&region->area)) {
            region=std::make_unique<Source>();
            region->area=current;
            check_hresult(DwmFlush());
            region->open();
            first=true;
        }
        return region->readPixels(dest,first,current);
    }
    HRESULT readPixels(BYTE* dest,bool first,const RECT& current) {
        if (region) return readRegion(dest,first,current);
        if (desktop) {
            if (!first) return desktop->read(dest,false,width(),height());
            HRESULT hr;
            try { hr=desktop->read(dest,true,width(),height()); }
            catch (const winrt::hresult_error& e) { hr=e.code(); }
            // 即使驱动报告有桌面更新，首帧全黑也用独立的合成面确认。真黑在回读后照常保留。
            if (hr==S_OK) {
                auto pixels=reinterpret_cast<const DWORD*>(dest);
                if (std::any_of(pixels,pixels+bytes()/4,[](DWORD pixel){return (pixel&0xffffff)!=0;})) return S_OK;
            }
            desktop.reset();
            if (!openGraphics()) openDib(width(),height());
        }
        if (graphics) {
            HRESULT hr;
            try { hr=readGraphics(dest,first,current); }
            catch (const winrt::hresult_error& e) { hr=e.code(); }
            if (!first) return hr;
            if (hr==S_OK && std::any_of(dest,dest+bytes(),[](BYTE value){return value!=0;})) return hr;
            graphics.reset();
            if (hwnd) openDib(initial.right-initial.left,initial.bottom-initial.top);
            else openDib(width(),height());
        }
        if (!hwnd) return screenCopy(dest);

        auto start=dib->bits+size_t(area.top-initial.top)*dib->stride+(area.left-initial.left)*4;
        if (readPrintedArea(start,dib->stride,dest,width()*4,height(),[&]{return PrintWindow(hwnd,dib->dc,2) && GdiFlush();}))
            return S_OK;
        dib.reset();
        return readRegion(dest,true,current);
    }
    HRESULT read(BYTE* dest,bool first) {
        auto hr=readPixels(dest,first,location());
        if (hr==S_OK)
            for (size_t i=3;i<bytes();i+=4) dest[i]=255;
        return hr;
    }
};

struct Png {
    com_ptr<IWICStream> stream;
    com_ptr<IWICBitmapEncoder> encoder;
    com_ptr<IWICBitmapFrameEncode> frame;
};
}

extern "C" __declspec(dllexport) HRESULT PaneLongOpen(HWND window,RECT area,pane::longshot::Source** out) noexcept {
    try {
        auto src=std::make_unique<pane::longshot::Source>();
        src->hwnd=window; src->area=area;
        src->open();
        *out=src.release();
        return S_OK;
    } catch (...) { return winrt::to_hresult(); }
}
extern "C" __declspec(dllexport) HRESULT PaneLongRead(pane::longshot::Source* src,BYTE* dest,bool first) noexcept {
    try { return src->read(dest,first); } catch (...) { return winrt::to_hresult(); }
}
extern "C" __declspec(dllexport) void PaneLongClose(pane::longshot::Source* src) noexcept { delete src; }

extern "C" __declspec(dllexport) HRESULT PaneLongPngOpen(const wchar_t* path,UINT width,UINT height,pane::longshot::Png** out) noexcept {
    using namespace winrt;
    try {
        auto p=std::make_unique<pane::longshot::Png>();
        auto factory=create_instance<IWICImagingFactory>(CLSID_WICImagingFactory);
        check_hresult(factory->CreateStream(p->stream.put()));
        check_hresult(p->stream->InitializeFromFilename(path,GENERIC_WRITE));
        check_hresult(factory->CreateEncoder(GUID_ContainerFormatPng,nullptr,p->encoder.put()));
        check_hresult(p->encoder->Initialize(p->stream.get(),WICBitmapEncoderNoCache));
        check_hresult(p->encoder->CreateNewFrame(p->frame.put(),nullptr));
        check_hresult(p->frame->Initialize(nullptr));
        check_hresult(p->frame->SetSize(width,height));
        auto format=GUID_WICPixelFormat32bppBGRA;
        check_hresult(p->frame->SetPixelFormat(&format));
        if (format!=GUID_WICPixelFormat32bppBGRA) return WINCODEC_ERR_UNSUPPORTEDPIXELFORMAT;
        *out=p.release(); return S_OK;
    } catch (...) { return winrt::to_hresult(); }
}
extern "C" __declspec(dllexport) HRESULT PaneLongPngRows(pane::longshot::Png* p,BYTE* bytes,UINT rows,UINT stride) noexcept {
    return p->frame->WritePixels(rows,stride,rows*stride,bytes);
}
extern "C" __declspec(dllexport) HRESULT PaneLongPngCommit(pane::longshot::Png* p) noexcept {
    auto hr=p->frame->Commit(); return FAILED(hr)?hr:p->encoder->Commit();
}
extern "C" __declspec(dllexport) void PaneLongPngClose(pane::longshot::Png* p) noexcept { delete p; }
