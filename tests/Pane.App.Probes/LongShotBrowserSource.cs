using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;

// 独立配置目录中的 Edge WebView2，只显示本地生成的像素页。直接滚动 DOM，不向桌面发送输入。
public sealed class LongShotBrowserSource : Form
{
    CoreWebView2Controller controller;
    int scrollY;
    static Thread worker;
    static LongShotBrowserSource active;
    public static string Renderer;
    [DllImport("kernel32")] static extern uint SetErrorMode(uint mode);
    [DllImport("user32")] static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
    protected override bool ShowWithoutActivation { get { return true; } }
    protected override CreateParams CreateParams {
        get { var p=base.CreateParams; p.ExStyle |= 0x08200080; return p; }
    }
    const string Page=@"<!doctype html><meta charset=utf-8><style>
        *{margin:0}body{background:black;overflow:hidden}canvas{display:block}</style>
        <canvas width=128 height=256></canvas><script>
        let canvas=document.querySelector('canvas'),ctx=canvas.getContext('2d'),img=ctx.createImageData(128,256);
        for(let y=0;y<256;y++) for(let x=0;x<128;x++){
          let i=(y*128+x)*4;
          img.data[i]=x<12?0:(7*y+41)&255;
          img.data[i+1]=x<12?0:(3*x+17)&255;
          img.data[i+2]=x<12?0:(17*y+5*x+3)&255;
          img.data[i+3]=255;
        }
        ctx.putImageData(img,0,0);
        let gl=document.createElement('canvas').getContext('webgl');
        let ext=gl && gl.getExtension('WEBGL_debug_renderer_info');
        requestAnimationFrame(()=>requestAnimationFrame(()=>chrome.webview.postMessage(
          devicePixelRatio+' '+(ext?gl.getParameter(ext.UNMASKED_RENDERER_WEBGL):'unknown'))));
        </script>";

    protected override void WndProc(ref Message m)
    {
        if (m.Msg==0x8001 && controller!=null) {
            scrollY=-1;
            controller.CoreWebView2.ExecuteScriptAsync("scrollTo(0,"+m.WParam.ToInt32()+
                ");requestAnimationFrame(()=>requestAnimationFrame(()=>chrome.webview.postMessage(String(scrollY))))");
            return;
        }
        if (m.Msg==0x8002) {m.Result=new IntPtr(scrollY); return;}
        base.WndProc(ref m);
    }
    public static IntPtr Start(string folder,string loader)
    {
        SetErrorMode(3);
        CoreWebView2Environment.SetLoaderDllFolderPath(loader);
        var ready=new System.Threading.Tasks.TaskCompletionSource<IntPtr>();
        worker=new Thread(delegate() {
            try {
                SetThreadDpiAwarenessContext(new IntPtr(-4));
                Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
                using(var form=new LongShotBrowserSource()) {
                    active=form;
                    form.FormBorderStyle=FormBorderStyle.None;
                    form.StartPosition=FormStartPosition.Manual;
                    form.AutoScaleMode=AutoScaleMode.None;
                    form.ShowInTaskbar=false;
                    form.TopMost=true;
                    var work=Screen.PrimaryScreen.WorkingArea;
                    form.Bounds=new Rectangle(work.Right-144,work.Bottom-112,128,96);
                    form.Shown+=async (s,e)=>{
                        try {
                            var options=new CoreWebView2EnvironmentOptions();
                            options.AdditionalBrowserArguments="--force-color-profile=srgb --force-device-scale-factor=1";
                            var env=await CoreWebView2Environment.CreateAsync(null,folder,options);
                            var c=form.controller=await env.CreateCoreWebView2ControllerAsync(form.Handle);
                            c.ShouldDetectMonitorScaleChanges=false;
                            c.RasterizationScale=1;
                            c.Bounds=form.ClientRectangle;
                            c.CoreWebView2.WebMessageReceived+=(sender,args)=>{
                                string message=args.TryGetWebMessageAsString();
                                int offset;
                                if (int.TryParse(message,out offset)) form.scrollY=offset;
                                else {
                                    Renderer=message;
                                    ready.TrySetResult(form.Handle);
                                }
                            };
                            c.CoreWebView2.NavigateToString(Page);
                        } catch(Exception ex) {ready.TrySetException(ex); form.Close();}
                    };
                    Application.Run(form);
                    if(form.controller!=null) form.controller.Close();
                }
            } catch(Exception ex) {ready.TrySetException(ex);}
        });
        worker.IsBackground=true;
        worker.SetApartmentState(ApartmentState.STA);
        worker.Start();
        try {
            if(!ready.Task.Wait(15000))throw new TimeoutException("WebView2 初始化超时");
            return ready.Task.Result;
        } catch { Stop(); throw; }
    }
    public static void Stop()
    {
        if(active!=null && !active.IsDisposed)active.BeginInvoke((Action)active.Close);
        if(worker!=null && !worker.Join(5000))throw new TimeoutException("WebView2 退出超时");
    }
}
