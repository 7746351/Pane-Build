#pragma once
#include <gdiplus.h>
#pragma comment(lib,"gdiplus.lib")

extern "C" __declspec(dllexport) HRESULT PanePinChromeStart(ULONG_PTR* token) noexcept {
    Gdiplus::GdiplusStartupInput input;
    return Gdiplus::GdiplusStartup(token,&input,nullptr)==Gdiplus::Ok ? S_OK : E_FAIL;
}

// 四条互不重叠的窄分层窗，随宿主移动。即便贴图放到四倍，也无需复制整幅桌面像素。
extern "C" __declspec(dllexport) HRESULT PanePinChrome(HWND window, int side, int width, int height,
        int thickness, float dpi, int accent, int group, bool dashed, int percent, BYTE alpha) noexcept {
    using namespace Gdiplus;
    int w=side<2 ? width : 1;
    int h=side<2 ? thickness : height;
    if(w<=0 || h<=0) return S_FALSE;
    BITMAPINFO info{};
    info.bmiHeader={sizeof(BITMAPINFOHEADER),w,-h,1,32,BI_RGB};
    void* pixels=nullptr;
    HDC dc=CreateCompatibleDC(nullptr);
    HBITMAP dib=CreateDIBSection(dc,&info,DIB_RGB_COLORS,&pixels,nullptr,0);
    if(!dc || !dib) { if(dib) DeleteObject(dib); if(dc) DeleteDC(dc); return E_OUTOFMEMORY; }
    HGDIOBJ prev=SelectObject(dc,dib);
    {
        Bitmap bitmap(w,h,w*4,PixelFormat32bppPARGB,static_cast<BYTE*>(pixels));
        Graphics g(&bitmap);
        g.Clear(Color(0,0,0,0));
        SolidBrush line(dashed ? Color(191,255,255,255) : accent<0 ? Color(128,255,255,255) :
            Color(0xff000000u|static_cast<UINT>(accent)));
        int n=side<2 ? w : h;
        int y=side==1 ? h-1 : 0;
        if(!dashed) g.FillRectangle(&line,0,y,w,side<2 ? 1 : h);
        else for(int i=0;i<n;i+=7) {
            int count=std::min(4,n-i);
            g.FillRectangle(&line,side<2 ? i : 0,side<2 ? y : i,side<2 ? count : 1,side<2 ? 1 : count);
        }
        g.SetSmoothingMode(SmoothingModeAntiAlias);
        if(side==0 && group>=0) {
            SolidBrush white(Color(255,255,255)),fill(Color(0xff000000u|static_cast<UINT>(group)));
            g.FillEllipse(&white,5*dpi,5*dpi,11*dpi,11*dpi);
            g.FillEllipse(&fill,6.5f*dpi,6.5f*dpi,8*dpi,8*dpi);
        }
        if(side==1 && percent>0) {
            wchar_t text[12]; swprintf_s(text,L"%d%%",percent);
            Font font(L"Segoe UI",11*dpi,FontStyleRegular,UnitPixel);
            RectF measured;
            g.MeasureString(text,-1,&font,PointF{},&measured);
            float tw=measured.Width+12*dpi, th=18*dpi, right=w-6*dpi, bottom=h-6*dpi;
            float left=right-tw,top=bottom-th,d=12*dpi;
            GraphicsPath path;
            path.AddArc(left,top,d,d,180,90); path.AddArc(right-d,top,d,d,270,90);
            path.AddArc(right-d,bottom-d,d,d,0,90); path.AddArc(left,bottom-d,d,d,90,90); path.CloseFigure();
            SolidBrush bg(Color(153,0,0,0)),fg(Color(255,255,255));
            g.FillPath(&bg,&path);
            g.SetTextRenderingHint(TextRenderingHintAntiAliasGridFit);
            g.DrawString(text,-1,&font,PointF(left+6*dpi,top+(th-measured.Height)/2),&fg);
        }
    }
    SIZE size{w,h}; POINT origin{};
    BLENDFUNCTION blend{AC_SRC_OVER,0,alpha,AC_SRC_ALPHA};
    BOOL ok=UpdateLayeredWindow(window,nullptr,nullptr,&size,dc,&origin,0,&blend,ULW_ALPHA);
    HRESULT hr=ok ? S_OK : HRESULT_FROM_WIN32(GetLastError());
    SelectObject(dc,prev); DeleteObject(dib); DeleteDC(dc);
    return hr;
}
