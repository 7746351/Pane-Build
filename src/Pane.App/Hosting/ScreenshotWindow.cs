using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using Pane.Contracts;
using Windows.Graphics;

namespace Pane.Hosting;

// 设计视图可以从指针事件调用 BeginDrag、Resize，从完成按钮调用 App.CloseScreenshot。
public sealed class ScreenshotWindow
{
    internal const string OverlayClassPrefix="PaneScreenshotOverlay";
    readonly string className;
    readonly Native.Proc proc;
    readonly bool pin;
    nint hwnd,child;
    bool closed;
    Microsoft.UI.Xaml.Hosting.DesktopWindowXamlSource? island;
    internal event Action? Closed;
    public event Action<bool>? ActiveChanged;
    internal nint Handle=>hwnd;
    internal ScreenshotWindow(ScreenRect bounds,bool pin)
    {
        this.pin=pin;
        className=(pin?"PaneScreenshotPin":OverlayClassPrefix)+Guid.NewGuid().ToString("N");
        proc=WindowProc;
        var wc=new Native.WndClass {size=(uint)Marshal.SizeOf<Native.WndClass>(),proc=proc,
            name=className,instance=Native.GetModuleHandleW(null),style=pin?0x20000u:0}; // CS_DROPSHADOW
        if(Native.RegisterClassExW(ref wc)==0) throw new Win32Exception();
        try
        {
            // WS_EX_TOOLWINDOW、WS_EX_TOPMOST，保留激活与键盘焦点。
            hwnd=Native.CreateWindowExW(pin?0x80088u:0x88u,className,"Pane",0x80000000,bounds.X,bounds.Y,
                bounds.Width,bounds.Height,0,0,wc.instance,0);
            if(hwnd==0) throw new Win32Exception();
            int noTransition=1,noRound=1;
            Native.DwmSetWindowAttribute(hwnd,3,ref noTransition,4);
            if(OperatingSystem.IsWindowsVersionAtLeast(10,0,22000))
                Native.DwmSetWindowAttribute(hwnd,33,ref noRound,4);
            if(pin) SetOpacity(1);
            island=new();
            island.Initialize(Microsoft.UI.Win32Interop.GetWindowIdFromWindow(hwnd));
            island.SiteBridge.MoveAndResize(new RectInt32(0,0,bounds.Width,bounds.Height));
            child=Microsoft.UI.Win32Interop.GetWindowFromWindowId(island.SiteBridge.WindowId);
            island.SiteBridge.Show();
        }
        catch { Close(); throw; }
    }
    nint WindowProc(nint window,uint message,nuint w,nint l)
    {
        if(message==0x10) { Close(); return 0; }
        if(message==5 && island!=null)
            island.SiteBridge.MoveAndResize(new RectInt32(0,0,(int)l&0xffff,((int)l>>16)&0xffff));
        if(message==0x2e0 && pin)
        {
            var rect=Marshal.PtrToStructure<Native.Rect>(l);
            Native.SetWindowPos(window,-1,rect.Left,rect.Top,rect.Right-rect.Left,rect.Bottom-rect.Top,0x10);
        }
        if(message==6 && pin)
        {
            bool active=(w&0xffff)!=0;
            if(active && child!=0) Native.SetFocus(child);
            ActiveChanged?.Invoke(active);
        }
        if(message==7 && child!=0) Native.SetFocus(child);
        return Native.DefWindowProcW(window,message,w,l);
    }
    internal void SetContent(UIElement view) => island!.Content=view;
    internal void Show(bool focus)
    {
        Native.ShowWindow(hwnd,focus?5:4);
        if(focus)
        {
            Native.SetForegroundWindow(hwnd);
            Native.SetFocus(child);
            if(island!.Content is FrameworkElement root) root.Focus(FocusState.Programmatic);
        }
    }
    public void Close()
    {
        if(closed) return;
        closed=true;
        child=0;
        var source=island;
        island=null;
        if(source!=null) { source.Content=null; source.Dispose(); }
        if(hwnd!=0) { Native.DestroyWindow(hwnd); hwnd=0; }
        Native.UnregisterClassW(className,Native.GetModuleHandleW(null));
        Closed?.Invoke();
    }
    public void Resize(int width,int height)
    {
        if(pin && width>0 && height>0) Native.SetWindowPos(hwnd,-1,0,0,width,height,0x12);
    }
    public void BeginDrag()
    {
        if(!pin) return;
        ReleaseCapture();
        SendMessageW(hwnd,0xA1,2,0);
    }
    public void SetOpacity(double opacity)
    {
        if(!pin || closed) return;
        if(double.IsNaN(opacity)) throw new ArgumentOutOfRangeException(nameof(opacity));
        byte alpha=(byte)Math.Round(Math.Clamp(opacity,0.2,1)*255);
        if(!SetLayeredWindowAttributes(hwnd,0,alpha,2)) throw new Win32Exception();
    }
    [DllImport("user32",SetLastError=true)] static extern bool SetLayeredWindowAttributes(nint window,uint key,byte alpha,uint flags);
    [DllImport("user32")] static extern bool ReleaseCapture();
    [DllImport("user32")] static extern nint SendMessageW(nint hwnd,uint msg,nuint w,nint l);
}
