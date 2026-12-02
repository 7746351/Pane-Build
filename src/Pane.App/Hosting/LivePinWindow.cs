using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Pane.Contracts;

namespace Pane.Hosting;

internal sealed class LivePinWindow : ILivePin
{
    const uint Popup=0x80000000, PinStyle=0x80088;
    const nuint SourceTimer=1, ZoomTimer=2;
    readonly nint source;
    readonly uint sourcePid;
    readonly ScreenRect selection;
    readonly string className="PaneLivePin"+Guid.NewGuid().ToString("N");
    readonly Native.Proc proc;
    readonly nint[] edges=new nint[4];
    nint hwnd,thumbnail;
    nuint graphics;
    Native.Rect region,pressBounds;
    Native.Point press;
    int width,height,topHeight,bottomHeight;
    double zoom=1,opacity=1;
    bool visible,folded,through,menu,active,pressed,dragging,showPercent,closed;
    uint? group;
    public event EventHandler? Closed;
    public event EventHandler<(int X,int Y)>? MenuRequested;

    LivePinWindow(nint source,uint pid,ScreenRect selection)
    {
        this.source=source;
        sourcePid=pid;
        this.selection=selection;
        proc=WindowProc;
    }

    internal static LivePinWindow? Open(nint source,ScreenRect selection,ScreenRect at)
    {
        GetWindowThreadProcessId(source,out uint pid);
        if(pid==0 || pid==Environment.ProcessId || IsIconic(source) || !Native.IsWindowVisible(source) ||
            selection.Width<=0 || selection.Height<=0 || GetWindowDisplayAffinity(source,out uint affinity) && affinity!=0)
            return null;
        var pin=new LivePinWindow(source,pid,selection);
        try { pin.Create(at); return pin; }
        catch(Exception e) when(e is COMException or Win32Exception or ArgumentException or UnauthorizedAccessException or InvalidOperationException)
        {
            pin.Close();
            return null;
        }
        catch { pin.Close(); throw; }
    }

    void Create(ScreenRect at)
    {
        var instance=Native.GetModuleHandleW(null);
        var wc=new Native.WndClass {size=(uint)Marshal.SizeOf<Native.WndClass>(),proc=proc,name=className,
            instance=instance,style=0x20008,cursor=LoadCursorW(0,32646)}; // CS_DROPSHADOW | CS_DBLCLKS
        if(Native.RegisterClassExW(ref wc)==0) throw new Win32Exception();
        width=selection.Width;
        height=selection.Height;
        hwnd=Native.CreateWindowExW(PinStyle,className,"Pane",Popup,at.X,at.Y,width,height,0,0,instance,0);
        if(hwnd==0) throw new Win32Exception();
        int one=1;
        Native.DwmSetWindowAttribute(hwnd,3,ref one,4);
        Native.DwmSetWindowAttribute(hwnd,33,ref one,4);
        Native.SetLayeredWindowAttributes(hwnd,0,255,2);
        Marshal.ThrowExceptionForHR(PanePinChromeStart(out graphics));
        for(int i=0;i<edges.Length;i++)
        {
            edges[i]=Native.CreateWindowExW(PinStyle|0x08000020,"STATIC","",Popup,at.X,at.Y,1,1,hwnd,0,instance,0);
            if(edges[i]==0) throw new Win32Exception();
        }
        if(DwmRegisterThumbnail(hwnd,source,out thumbnail)<0) throw new InvalidOperationException();
        Marshal.ThrowExceptionForHR(DwmQueryThumbnailSourceSize(thumbnail,out var size));
        if(!Native.GetWindowRect(source,out var bounds)) throw new Win32Exception();
        // 部分源的缩略图只含可见框。其他源有隐形调整边框，使用完整窗口原点。
        if(DwmGetWindowAttribute(source,9,out var frame,16)==0 && frame.Right-frame.Left==size.X && frame.Bottom-frame.Top==size.Y)
            bounds=frame;
        if(bounds.Right<=bounds.Left || bounds.Bottom<=bounds.Top) throw new InvalidOperationException();
        int X(int x)=>Math.Clamp((int)Math.Round((x-bounds.Left)*(double)size.X/(bounds.Right-bounds.Left)),0,size.X);
        int Y(int y)=>Math.Clamp((int)Math.Round((y-bounds.Top)*(double)size.Y/(bounds.Bottom-bounds.Top)),0,size.Y);
        region=new() {Left=X(selection.X),Right=X(selection.Right),Top=Y(selection.Y),Bottom=Y(selection.Bottom)};
        if(region.Right<=region.Left || region.Bottom<=region.Top) throw new InvalidOperationException();
        Marshal.ThrowExceptionForHR(UpdateThumbnail());
        if(Native.SetTimer(hwnd,SourceTimer,1000,0)==0) throw new Win32Exception();
        visible=true;
        Native.ShowWindow(hwnd,4);
        DrawEdges();
    }

    public bool Visible
    {
        get=>visible;
        set
        {
            if(closed || value==visible) return;
            if(!value)
            {
                visible=false;
                EndDrag();
                foreach(var edge in edges) Native.ShowWindow(edge,0);
                Native.ShowWindow(hwnd,0);
                Unregister();
                return;
            }
            if(!SourceAlive() || DwmRegisterThumbnail(hwnd,source,out thumbnail)<0 || UpdateThumbnail()<0) { Close(); return; }
            visible=true;
            Native.ShowWindow(hwnd,4);
            DrawEdges();
        }
    }
    public double Opacity
    {
        get=>opacity;
        set
        {
            if(closed || !double.IsFinite(value)) return;
            opacity=Math.Clamp(value,0.2,1);
            Native.SetLayeredWindowAttributes(hwnd,0,Alpha,2);
            DrawEdges();
        }
    }
    byte Alpha=>(byte)Math.Round(opacity*255);
    public bool ClickThrough
    {
        get=>through;
        set
        {
            if(closed || value==through) return;
            if(value) EndDrag();
            ScreenshotWindow.SetMouseTransparent(hwnd,value);
            through=value;
            DrawEdges();
        }
    }
    public uint? GroupColor { get=>group; set { group=value; DrawEdges(); } }
    public bool MenuOpen { get=>menu; set { menu=value; DrawEdges(); } }
    public bool Folded { get=>folded; set { if(value!=folded) { folded=value; Resize(); } } }
    public void ResetSize() { zoom=1; Resize(); }

    int UpdateThumbnail()
    {
        if(thumbnail==0) return 0;
        var crop=region;
        if(folded)
        {
            int w=crop.Right-crop.Left,h=crop.Bottom-crop.Top,side=Math.Min(w,h);
            crop.Left+=(w-side)/2; crop.Top+=(h-side)/2;
            crop.Right=crop.Left+side; crop.Bottom=crop.Top+side;
        }
        var props=new ThumbnailProperties {Flags=31,Source=crop,Destination=new(){Right=width,Bottom=height},
            Visible=1,Opacity=255};
        return DwmUpdateThumbnailProperties(thumbnail,ref props);
    }
    float Dpi=>Native.GetDpiForWindow(hwnd)/96f;
    void Resize()
    {
        if(closed) return;
        int square=Math.Max(1,(int)Math.Round(64*Dpi));
        width=folded ? square : Math.Max(1,(int)Math.Round(selection.Width*zoom));
        height=folded ? square : Math.Max(1,(int)Math.Round(selection.Height*zoom));
        Native.SetWindowPos(hwnd,0,0,0,width,height,0x16);
        if(UpdateThumbnail()<0) { Close(); return; }
        DrawEdges();
    }
    void DrawEdges()
    {
        if(!visible || closed) return;
        float dpi=Dpi;
        topHeight=Math.Min(height,group.HasValue ? (int)Math.Ceiling(17*dpi) : 1);
        bottomHeight=Math.Min(height,showPercent ? (int)Math.Ceiling(25*dpi) : 1);
        int accent=-1;
        if((active || menu) && Application.Current.Resources["PaneAccentBrush"] is SolidColorBrush brush)
            accent=brush.Color.R<<16 | brush.Color.G<<8 | brush.Color.B;
        for(int i=0;i<edges.Length;i++)
        {
            int band=i==0 ? topHeight : bottomHeight;
            int bandHeight=i<2 ? band : height-2;
            if(bandHeight<1) { Native.ShowWindow(edges[i],0); continue; }
            int hr=PanePinChrome(edges[i],i,width,bandHeight,band,dpi,accent,(int?)group??-1,through,
                showPercent ? (int)Math.Round(zoom*100) : 0,Alpha);
            if(hr<0) { Native.ShowWindow(edges[i],0); continue; }
            Native.ShowWindow(edges[i],4);
        }
        PositionEdges();
    }
    void PositionEdges()
    {
        if(!visible || !Native.GetWindowRect(hwnd,out var r)) return;
        for(int i=0;i<edges.Length;i++)
        {
            int x=i==3 ? r.Right-1 : r.Left;
            int y=i switch { 0=>r.Top, 1=>r.Bottom-bottomHeight, _=>r.Top+1 };
            Native.SetWindowPos(edges[i],0,x,y,0,0,0x15);
        }
    }

    nint WindowProc(nint window,uint message,nuint w,nint l)
    {
        if(hwnd==0 || closed) return Native.DefWindowProcW(window,message,w,l);
        switch(message)
        {
            case 0x10: case 0x203: Close(); return 0;
            case 0x100 when w==27: Close(); return 0;
            case 6: active=(w&0xffff)!=0; DrawEdges(); break;
            case 3: PositionEdges(); break;
            case 0x2e0: DrawEdges(); return 0;
            case 0x2e4:
                Marshal.WriteInt32(l,width); Marshal.WriteInt32(l,4,height); return 1;
            case 0x201:
                pressed=Native.GetCursorPos(out press) && Native.GetWindowRect(hwnd,out pressBounds);
                if(pressed) SetCapture(hwnd);
                return 0;
            case 0x200 when pressed:
                if((w&1)==0) { EndDrag(); return 0; }
                if(Native.GetCursorPos(out var now))
                {
                    int dx=now.X-press.X,dy=now.Y-press.Y;
                    dragging |= Math.Max(Math.Abs(dx),Math.Abs(dy))>=3*Dpi;
                    if(dragging) Native.SetWindowPos(hwnd,0,pressBounds.Left+dx,pressBounds.Top+dy,0,0,0x15);
                }
                return 0;
            case 0x202:
                bool expand=pressed && !dragging && folded;
                EndDrag();
                if(expand) Folded=false;
                return 0;
            case 0x215: pressed=dragging=false; return 0;
            case 0x1f: EndDrag(); return 0;
            case 0x205:
                if(Native.GetCursorPos(out var pt)) MenuRequested?.Invoke(this,(pt.X,pt.Y));
                return 0;
            case 0x20a when !folded:
                zoom=Math.Clamp(zoom*Math.Pow(1.1,unchecked((short)(w>>16))/120d),0.2,4);
                showPercent=true;
                Native.SetTimer(hwnd,ZoomTimer,800,0);
                Resize();
                return 0;
            case 0x113 when w==ZoomTimer:
                Native.KillTimer(hwnd,ZoomTimer); showPercent=false; DrawEdges(); return 0;
            case 0x113 when w==SourceTimer:
                if(!SourceAlive()) Close();
                return 0;
        }
        return Native.DefWindowProcW(window,message,w,l);
    }
    bool SourceAlive()=>GetWindowThreadProcessId(source,out uint pid)!=0 && pid==sourcePid;
    void EndDrag()
    {
        pressed=dragging=false;
        if(hwnd!=0 && GetCapture()==hwnd) ReleaseCapture();
    }
    void Unregister()
    {
        if(thumbnail!=0) { DwmUnregisterThumbnail(thumbnail); thumbnail=0; }
    }
    public void Close()
    {
        if(closed) return;
        closed=true;
        visible=false;
        EndDrag();
        Unregister();
        if(hwnd!=0) { Native.DestroyWindow(hwnd); hwnd=0; } // 同时销毁所拥有的装饰窗及窗口定时器。
        if(graphics!=0) { GdiplusShutdown(graphics); graphics=0; }
        Native.UnregisterClassW(className,Native.GetModuleHandleW(null));
        Closed?.Invoke(this,EventArgs.Empty);
    }

    // dwmapi.h 在整段声明周围使用 pshpack1.h；两个 BOOL 紧跟单字节 opacity。
    [StructLayout(LayoutKind.Sequential,Pack=1)] struct ThumbnailProperties
    {
        internal uint Flags;
        internal Native.Rect Destination,Source;
        internal byte Opacity;
        internal int Visible,ClientOnly;
    }
    [DllImport("dwmapi")] static extern int DwmRegisterThumbnail(nint dest,nint source,out nint thumbnail);
    [DllImport("dwmapi")] static extern int DwmUnregisterThumbnail(nint thumbnail);
    [DllImport("dwmapi")] static extern int DwmQueryThumbnailSourceSize(nint thumbnail,out Native.Point size);
    [DllImport("dwmapi")] static extern int DwmUpdateThumbnailProperties(nint thumbnail,ref ThumbnailProperties properties);
    [DllImport("dwmapi")] static extern int DwmGetWindowAttribute(nint source,int attribute,out Native.Rect rect,int bytes);
    [DllImport("user32")] static extern bool IsIconic(nint h);
    [DllImport("user32")] static extern bool GetWindowDisplayAffinity(nint h,out uint affinity);
    [DllImport("user32")] static extern uint GetWindowThreadProcessId(nint h,out uint pid);
    [DllImport("user32")] static extern nint LoadCursorW(nint instance,nint cursor);
    [DllImport("user32")] static extern nint SetCapture(nint h);
    [DllImport("user32")] static extern nint GetCapture();
    [DllImport("user32")] static extern bool ReleaseCapture();
    [DllImport("Pane.Screenshot.dll")] static extern int PanePinChromeStart(out nuint token);
    [DllImport("gdiplus")] static extern void GdiplusShutdown(nuint token);
    [DllImport("Pane.Screenshot.dll")] static extern int PanePinChrome(nint window,int side,int width,int height,
        int thickness,float dpi,int accent,int group,[MarshalAs(UnmanagedType.I1)] bool dashed,int percent,byte alpha);
}
