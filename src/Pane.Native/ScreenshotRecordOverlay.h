#pragma once
#include <gdiplus.h>
#include <mutex>
#include <string>
#include <commctrl.h>
#pragma comment(lib,"comctl32.lib")
#pragma comment(lib,"gdiplus.lib")

namespace pane_record {
using namespace Gdiplus;

struct Sprite {
    HWND hwnd=nullptr;
    HDC dc=nullptr;
    HBITMAP bitmap=nullptr;
    HGDIOBJ previous=nullptr;
    BYTE* pixels=nullptr;
    int w=0,h=0,x=0,y=0;
    bool visible=false;
    BYTE opacity=255;
    RECT clip{};
    void open(bool exclude) {
        hwnd=CreateWindowExW(WS_EX_LAYERED|WS_EX_TRANSPARENT|WS_EX_NOACTIVATE|WS_EX_TOPMOST|WS_EX_TOOLWINDOW,
            L"STATIC",L"",WS_POPUP,0,0,0,0,nullptr,nullptr,GetModuleHandleW(nullptr),nullptr);
        check_bool(hwnd);
        if (exclude) SetWindowDisplayAffinity(hwnd,WDA_EXCLUDEFROMCAPTURE);
        dc=CreateCompatibleDC(nullptr); check_bool(dc);
    }
    void buffer(int width,int height) {
        if (w!=width || h!=height) {
            release();
            BITMAPINFO info{};
            info.bmiHeader={sizeof(BITMAPINFOHEADER),width,-height,1,32,BI_RGB};
            bitmap=CreateDIBSection(dc,&info,DIB_RGB_COLORS,reinterpret_cast<void**>(&pixels),nullptr,0);
            check_bool(bitmap);
            previous=SelectObject(dc,bitmap);
            w=width; h=height;
        }
        memset(pixels,0,size_t(w)*h*4);
    }
    void present(int left,int top,const RECT* limit=nullptr,BYTE alpha=255) {
        if(limit) {
            RECT r{std::max(0L,limit->left-left),std::max(0L,limit->top-top),
                std::min(LONG(w),limit->right-left),std::min(LONG(h),limit->bottom-top)};
            if(!EqualRect(&r,&clip)) {
                HRGN region=CreateRectRgn(r.left,r.top,r.right,r.bottom);
                if(!SetWindowRgn(hwnd,region,FALSE)) DeleteObject(region);
                clip=r;
            }
        }
        POINT pos{left,top}, origin{}; SIZE size{w,h};
        BLENDFUNCTION blend{AC_SRC_OVER,0,alpha,AC_SRC_ALPHA};
        check_bool(UpdateLayeredWindow(hwnd,nullptr,&pos,&size,dc,&origin,0,&blend,ULW_ALPHA));
        if (!visible) ShowWindow(hwnd,SW_SHOWNOACTIVATE);
        x=left;y=top;visible=true;opacity=alpha;
    }
    void hide() { if (visible) ShowWindow(hwnd,SW_HIDE); visible=false; }
    void release() {
        if (bitmap) {SelectObject(dc,previous);DeleteObject(bitmap);bitmap=nullptr;}
    }
    ~Sprite() {release();if(dc)DeleteDC(dc);if(hwnd)DestroyWindow(hwnd);}
};

inline void roundFill(Graphics& g,Brush& brush,RectF r,REAL radius) {
    GraphicsPath path; REAL d=radius*2;
    path.AddArc(r.X,r.Y,d,d,180,90); path.AddArc(r.GetRight()-d,r.Y,d,d,270,90);
    path.AddArc(r.GetRight()-d,r.GetBottom()-d,d,d,0,90);path.AddArc(r.X,r.GetBottom()-d,d,d,90,90);
    path.CloseFigure();g.FillPath(&brush,&path);
}

struct Overlay {
    ULONG_PTR gdip=0;
    struct Click { Sprite sprite; POINT point{}; ULONGLONG time=0; bool right=false; };
    Sprite border,keys;
    std::array<Click,16> clicks;
    size_t nextClick=0;
    RECT area{};
    int state=-1;
    DWORD accent,danger;
    HHOOK mouse=nullptr,keyboard=nullptr;
    bool showInput;
    ULONGLONG pressed=0;
    unsigned combo=0;
    std::wstring labels;
    std::mutex images;
    std::atomic_uint64_t revision{0};
    bool displayChanged=false;
    static LRESULT CALLBACK observe(HWND hwnd,UINT msg,WPARAM w,LPARAM l,UINT_PTR,DWORD_PTR context) {
        if(msg==WM_DISPLAYCHANGE) reinterpret_cast<Overlay*>(context)->displayChanged=true;
        return DefSubclassProc(hwnd,msg,w,l);
    }
    inline static thread_local Overlay* listening=nullptr;
    Overlay(bool show,DWORD a,DWORD d) : accent(a),danger(d),showInput(show) {
        GdiplusStartupInput input;
        if (GdiplusStartup(&gdip,&input,nullptr)!=Ok) throw hresult_error(E_FAIL);
        try {
            border.open(true);
            check_bool(SetWindowSubclass(border.hwnd,observe,1,reinterpret_cast<DWORD_PTR>(this)));
            if(show) keys.open(false);
        } catch (...) {GdiplusShutdown(gdip);throw;}
    }
    static LRESULT CALLBACK mouseProc(int n,WPARAM w,LPARAM l) {
        auto p=listening;
        if(n>=0 && p && (w==WM_LBUTTONDOWN || w==WM_RBUTTONDOWN || w==WM_MBUTTONDOWN)) {
            auto pt=reinterpret_cast<MSLLHOOKSTRUCT*>(l)->pt;
            if (PtInRect(&p->area,pt)) {
                auto& click=p->clicks[p->nextClick++%p->clicks.size()];
                click.point=pt;click.right=w==WM_RBUTTONDOWN;click.time=GetTickCount64();
            }
        }
        return CallNextHookEx(nullptr,n,w,l);
    }
    static unsigned allowed(unsigned vk,unsigned mods) {
        if(vk==VK_SHIFT || vk==VK_MENU || vk==VK_CONTROL || vk==VK_LWIN || vk==VK_RWIN ||
           (vk>=VK_LSHIFT && vk<=VK_RMENU)) return 0;
        return ((mods&11)!=0 || (vk>=VK_F1 && vk<=VK_F12)) ? (mods<<16)|vk : 0;
    }
    static LRESULT CALLBACK keyProc(int n,WPARAM w,LPARAM l) {
        auto p=listening;
        if(n>=0 && p && (w==WM_KEYDOWN || w==WM_SYSKEYDOWN)) {
            auto down=[](int vk){return GetAsyncKeyState(vk)<0;};
            unsigned mods=down(VK_CONTROL)|(down(VK_MENU)<<1)|(down(VK_SHIFT)<<2)|((down(VK_LWIN)||down(VK_RWIN))<<3);
            p->key(reinterpret_cast<KBDLLHOOKSTRUCT*>(l)->vkCode,mods);
        }
        return CallNextHookEx(nullptr,n,w,l);
    }
    void key(unsigned vk,unsigned mods) {
        auto chord=allowed(vk,mods);
        if(chord) {combo=chord;pressed=GetTickCount64();}
    }
    void stopHooks() {
        if(mouse) UnhookWindowsHookEx(mouse);
        if(keyboard) UnhookWindowsHookEx(keyboard);
        mouse=keyboard=nullptr;listening=nullptr;
        pressed=combo=0;labels.clear();
        for(auto& c:clicks) {c.time=0;c.sprite.hide();}
        keys.hide();++revision;
    }
    void update(RECT rect,int status) {
        std::lock_guard lock(images);
        if(state==status && EqualRect(&area,&rect)) return;
        if(state!=status && showInput) {
            if(status==1) {
                listening=this;
                mouse=SetWindowsHookExW(WH_MOUSE_LL,mouseProc,GetModuleHandleW(nullptr),0);
                keyboard=SetWindowsHookExW(WH_KEYBOARD_LL,keyProc,GetModuleHandleW(nullptr),0);
                if(!mouse || !keyboard) {stopHooks();throw_last_error();}
            } else stopHooks();
        }
        if(!EqualRect(&area,&rect) && keys.visible) {keys.hide();++revision;}
        state=status;area=rect;
        if(status>2) {border.hide();return;}
        int width=rect.right-rect.left+4,height=rect.bottom-rect.top+4;
        border.buffer(width,height);
        uint32_t rgb=status==0?accent:danger;
        auto stroke=[&](int x,int y,int pos) {
            if(status==2 && pos%10>=6) return;
            BYTE* dst=border.pixels+(size_t(y)*width+x)*4;
            int alpha=status==2?153:255;
            for(int c=0;c<3;c++) dst[c]=BYTE(((rgb>>(8*c))&255)*alpha/255);
            dst[3]=BYTE(alpha);
        };
        for(int d=0;d<2;d++) {
            for(int i=0;i<width;i++){stroke(i,d,i);stroke(i,height-1-d,i);}
            for(int i=0;i<height;i++){stroke(d,i,i);stroke(width-1-d,i,i);}
        }
        border.present(rect.left-2,rect.top-2);
    }
    void animate(const wchar_t* text) {
        std::lock_guard lock(images);
        if(!showInput || state!=1) return;
        if(text && *text) labels=text;
        auto now=GetTickCount64();
        float scale=GetDpiForWindow(border.hwnd)/96.f;
        auto surface=[&](Sprite& sprite,int width,int height,auto draw,int x,int y,BYTE opacity=255) {
            sprite.buffer(width,height);
            { Bitmap surface(width,height,width*4,PixelFormat32bppPARGB,sprite.pixels);
              Graphics g(&surface);g.SetSmoothingMode(SmoothingModeAntiAlias);g.ScaleTransform(scale,scale);
              draw(g); }
            sprite.present(x,y,&area,opacity);++revision;
        };
        for(auto& click:clicks) {
            if(!click.time || now-click.time>=450) {
                if(click.sprite.visible) {click.sprite.hide();++revision;}
                continue;
            }
            if(!click.sprite.hwnd) click.sprite.open(false);
            float t=(now-click.time)/450.f, radius=16*(.45f+.55f*t);
            int size=int(ceil(36*scale));DWORD fill=click.right?0xf5a524:accent;
            surface(click.sprite,size,size,[&](Graphics& g){
                SolidBrush paint(Color(BYTE((click.right?82:77)*(1-t)),BYTE(fill>>16),BYTE(fill>>8),BYTE(fill)));
                Pen outer(Color(BYTE(77*(1-t)),0,0,0),4),inner(Color(BYTE(255*(1-t)),255,255,255),2);
                RectF r(18-radius,18-radius,2*radius,2*radius);
                g.FillEllipse(&paint,r);g.DrawEllipse(&outer,r);g.DrawEllipse(&inner,r);
            },click.point.x-size/2,click.point.y-size/2);
        }
        if(pressed && now-pressed<1500 && !labels.empty()) {
            auto age=now-pressed;
            BYTE opacity=age<=1200?255:BYTE((1500-age)*255/300);
            if (keys.visible && !text) {
                if (keys.opacity!=opacity) {
                    keys.present(keys.x,keys.y,&area,opacity);
                    ++revision;
                }
                return;
            }
            Font font(L"Segoe UI",13,FontStyleRegular,UnitPixel);
            std::vector<std::wstring> names;
            size_t start=0,end;
            while((end=labels.find(L'\t',start))!=std::wstring::npos){names.push_back(labels.substr(start,end-start));start=end+1;}
            names.push_back(labels.substr(start));
            std::vector<float> widths;
            float total=16;
            Bitmap sample(1,1); Graphics measure(&sample);
            for(auto& s:names){RectF bounds;measure.MeasureString(s.c_str(),-1,&font,PointF{},&bounds);
                widths.push_back(ceilf(bounds.Width)+10);total+=widths.back()+4;}
            int w=int(ceil(total*scale)),h=int(ceil(36*scale));
            surface(keys,w,h,[&](Graphics& g){
                g.SetTextRenderingHint(TextRenderingHintAntiAlias);
                SolidBrush background(Color(199,20,20,24)),cap(Color(41,255,255,255)),ink(Color(255,255,255,255));
                roundFill(g,background,{0,0,total,36},10);float x=10;
                for(size_t i=0;i<names.size();i++){roundFill(g,cap,{x,6,widths[i],24},6);
                    g.DrawString(names[i].c_str(),-1,&font,PointF{x+5,9},&ink);x+=widths[i]+4;}
            },area.left+int(16*scale),area.bottom-h-int(16*scale),opacity);
        } else if(keys.visible) {keys.hide();++revision;}
    }
    // 窗口 WGC 不含另一个顶层窗口。把刚提交给桌面合成器的同一份预乘像素画入窗口帧。
    void blend(BYTE* dest,int w,int h,const RECT& rect) {
        std::lock_guard lock(images);
        float s=std::min(float(w)/(rect.right-rect.left),float(h)/(rect.bottom-rect.top));
        int dx=int((w-(rect.right-rect.left)*s)/2),dy=int((h-(rect.bottom-rect.top)*s)/2);
        auto composite=[&](const Sprite* sprite) {
            if(!sprite->visible) return;
            int ox=dx+int((sprite->x-rect.left)*s),oy=dy+int((sprite->y-rect.top)*s);
            for(int y=std::max(dy,oy);y<std::min(h-dy,oy+int(sprite->h*s));y++)
                for(int x=std::max(dx,ox);x<std::min(w-dx,ox+int(sprite->w*s));x++){
                    auto src=sprite->pixels+4*(size_t(int((y-oy)/s))*sprite->w+int((x-ox)/s));
                    auto d=dest+4*(size_t(y)*w+x);
                    // 与分层窗口相同，在按键各层完成合成后才对整张预乘位图应用透明度。
                    auto scaled=[&](int value){return (value*sprite->opacity+127)/255;};
                    int alpha=scaled(src[3]);
                    for(int i=0;i<3;i++) d[i]=BYTE(scaled(src[i])+d[i]*(255-alpha)/255);
                }
        };
        for(auto& click:clicks) composite(&click.sprite);
        composite(&keys);
    }
    ~Overlay(){stopHooks();RemoveWindowSubclass(border.hwnd,observe,1);GdiplusShutdown(gdip);}
};
}
RECORD_API HRESULT PaneRecordOverlayOpen(int show,DWORD accent,DWORD danger,pane_record::Overlay** p) noexcept {
    try{*p=new pane_record::Overlay(show!=0,accent,danger);return S_OK;}catch(...){return to_hresult();}
}
RECORD_API HRESULT PaneRecordOverlayState(pane_record::Overlay* p,RECT area,int status) noexcept {
    try{p->update(area,status);return S_OK;}catch(...){return to_hresult();}
}
RECORD_API unsigned PaneRecordCombo(pane_record::Overlay* p) noexcept {auto k=p->combo;p->combo=0;return k;}
RECORD_API void PaneRecordEchoKey(pane_record::Overlay* p,unsigned vk,unsigned modifiers) noexcept {p->key(vk,modifiers);}
RECORD_API int PaneRecordDisplayChanged(pane_record::Overlay* p) noexcept {return p->displayChanged;}
RECORD_API uint64_t PaneRecordEchoRevision(pane_record::Overlay* p) noexcept {return p->revision.load();}
RECORD_API HRESULT PaneRecordAnimate(pane_record::Overlay* p,const wchar_t* keys) noexcept {
    try{p->animate(keys);return S_OK;}catch(...){return to_hresult();}
}
RECORD_API void PaneRecordBlend(pane_record::Overlay* p,BYTE* dest,int w,int h,RECT area) noexcept {p->blend(dest,w,h,area);}
RECORD_API void PaneRecordOverlayClose(pane_record::Overlay* p) noexcept {delete p;}
