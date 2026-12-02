#pragma once
#include <dxgi1_2.h>
#include <memory>
#include <vector>
#include <cstring>
#pragma comment(lib,"dxgi.lib")

namespace pane::longshot {
using winrt::com_ptr;
using winrt::check_hresult;

struct Source {
    HWND hwnd{};
    DWORD pid{};
    RECT area{}, initial{};
    HMONITOR monitor{};
    HDC dc{};
    HBITMAP dib{};
    HGDIOBJ old{};
    BYTE* bits{};
    com_ptr<IDXGIOutputDuplication> duplication;
    com_ptr<ID3D11Device> device;
    com_ptr<ID3D11DeviceContext> context;
    com_ptr<ID3D11Texture2D> staging;
    DXGI_MODE_ROTATION rotation{};
    D3D11_BOX box{};
    std::vector<RECT> dirty;
    std::vector<DXGI_OUTDUPL_MOVE_RECT> moves;
    int width() const { return area.right-area.left; }
    int height() const { return area.bottom-area.top; }

    ~Source() {
        if (old) SelectObject(dc,old);
        if (dib) DeleteObject(dib);
        if (dc) DeleteDC(dc);
    }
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
    void open() {
        if (hwnd) {
            if (!GetWindowThreadProcessId(hwnd,&pid) || !GetWindowRect(hwnd,&initial) || IsIconic(hwnd)) winrt::throw_hresult(E_INVALIDARG);
            RECT clipped{};
            if (!IntersectRect(&clipped,&area,&initial) || !EqualRect(&clipped,&area)) winrt::throw_hresult(E_INVALIDARG);
            dc=CreateCompatibleDC(nullptr);
            BITMAPINFO info{};
            info.bmiHeader={sizeof(BITMAPINFOHEADER),initial.right-initial.left,initial.top-initial.bottom,1,32,BI_RGB};
            dib=CreateDIBSection(dc,&info,DIB_RGB_COLORS,reinterpret_cast<void**>(&bits),nullptr,0);
            if (!dc || !dib) winrt::throw_hresult(E_OUTOFMEMORY);
            old=SelectObject(dc,dib);
            return;
        }
        monitor=MonitorFromPoint({area.left,area.top},MONITOR_DEFAULTTONULL);
        com_ptr<IDXGIFactory1> factory;
        check_hresult(CreateDXGIFactory1(__uuidof(IDXGIFactory1),factory.put_void()));
        for (UINT a=0;;a++) {
            com_ptr<IDXGIAdapter1> adapter;
            check_hresult(factory->EnumAdapters1(a,adapter.put()));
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
                LONG x=area.left-r.left, y=area.top-r.top, w=width(), h=height();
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
                return;
            }
        }
    }
    HRESULT read(BYTE* dest,bool first) {
        location();
        int w=width(), h=height();
        if (hwnd) {
            if (!PrintWindow(hwnd,dc,2)) return E_FAIL;
            GdiFlush();
            int pitch=(initial.right-initial.left)*4;
            auto start=bits+size_t(area.top-initial.top)*pitch+(area.left-initial.left)*4;
            for (int y=0;y<h;y++) memcpy(dest+size_t(y)*w*4,start+size_t(y)*pitch,w*4);
        } else {
            DXGI_OUTDUPL_FRAME_INFO info{};
            com_ptr<IDXGIResource> resource;
            auto hr=duplication->AcquireNextFrame(first?1000:0,&info,resource.put());
            if (hr==DXGI_ERROR_WAIT_TIMEOUT) return first?hr:S_FALSE;
            check_hresult(hr);
            struct Release { IDXGIOutputDuplication* dup; ~Release(){dup->ReleaseFrame();} } release{duplication.get()};
            if (!first && !info.LastPresentTime.QuadPart) return S_FALSE;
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
            context->CopySubresourceRegion(staging.get(),0,0,0,0,resource.as<ID3D11Texture2D>().get(),0,&box);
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
        }
        for (size_t i=3;i<size_t(w)*h*4;i+=4) dest[i]=255;
        return S_OK;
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
