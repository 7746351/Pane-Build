using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;
using Pane.Contracts;
using Pane.Services.Clipboard;
using Pane.Settings;
using Windows.Graphics.Imaging;

namespace Pane.Services;

internal sealed class ScreenshotService : IScreenshotService, IDisposable
{
    readonly DispatcherQueue queue=DispatcherQueue.GetForCurrentThread();
    readonly string temporary;
    readonly Func<string> pictures;
    readonly bool bind;
    readonly object cleanupGate=new();
    System.Threading.Timer? cleanup;
    readonly Native.Proc proc;
    readonly string className="PaneScreenshot"+Guid.NewGuid().ToString("N");
    nint window;
    bool registered, disposed, recording;
    ScreenshotSettings settings=new();
    internal bool Busy { get; set; }
    public string? HotkeyProblem { get; private set; }
    public event EventHandler? ProblemChanged;
    public event EventHandler<ScreenshotSource>? Requested;

    internal ScreenshotService(string directory,bool bind,Func<string>? pictures=null)
    {
        temporary=Path.Combine(directory,"temp","screenshots");
        this.bind=bind;
        this.pictures=pictures??(()=>Environment.GetFolderPath(Environment.SpecialFolder.MyPictures,Environment.SpecialFolderOption.DoNotVerify));
        proc=WindowProc;
        CleanTemporary();
    }

    internal void SetRecording(bool value)
    {
        if(recording==value) return;
        recording=value;
        if(value && registered) { Native.UnregisterHotKey(window,1); registered=false; }
        if(!value) Apply(settings);
    }
    public void Apply(ScreenshotSettings value)
    {
        ObjectDisposedException.ThrowIf(disposed,this);
        var key=value.EffectiveHotkey;
        bool same=key==settings.EffectiveHotkey;
        settings=value;
        if (!bind || recording || (same && registered)) return;
        if (window==0)
        {
            var wc=new Native.WndClass {size=(uint)Marshal.SizeOf<Native.WndClass>(),name=className,proc=proc,instance=Native.GetModuleHandleW(null)};
            if (Native.RegisterClassExW(ref wc)==0) throw new Win32Exception();
            window=Native.CreateWindowExW(0,className,"",0,0,0,0,0,-3,0,wc.instance,0);
            if (window==0) { Native.UnregisterClassW(className,wc.instance); throw new Win32Exception(); }
        }
        if (registered) Native.UnregisterHotKey(window,1);
        uint mods=((uint)key.Modifiers & 12) | ((uint)key.Modifiers & 1)<<1 | ((uint)key.Modifiers & 2)>>1;
        bool valid=!key.DoubleTap && mods!=0 && key.VirtualKey!=0;
        registered=valid && Native.RegisterHotKey(window,1,mods|0x4000,key.VirtualKey);
        string? problem=registered ? null : valid ? string.Format(Pane.Localization.Strings.Settings_Hotkey_Occupied,Views.Controls.HotkeyBox.Text(key)) : "截图热键需要组合键";
        if (problem!=HotkeyProblem) { HotkeyProblem=problem; ProblemChanged?.Invoke(this,EventArgs.Empty); }
    }
    nint WindowProc(nint hwnd,uint msg,nuint w,nint l)
    {
        if (msg==0x312 && w==1) { Request(ScreenshotSource.Hotkey); return 0; }
        return Native.DefWindowProcW(hwnd,msg,w,l);
    }
    public void Request(ScreenshotSource source)
    {
        if (!queue.HasThreadAccess) { queue.TryEnqueue(()=>Request(source)); return; }
        if (!disposed && !Busy) Requested?.Invoke(this,source);
    }
    public Task<IScreenshotFrame> FreezeAsync(CancellationToken ct)=>Task.Run<IScreenshotFrame>(()=>ScreenshotFrame.Freeze(ct),ct);
    public async Task CopyAsync(ScreenshotImage image,CancellationToken ct)
    {
        string path=await SaveTempAsync(image,ct);
        try { await Sta.Run(()=>{
            ct.ThrowIfCancellationRequested();
            if (NativeClip.PaneClipWrite(null,path,null,0,ClipboardWriteMode.Screenshot)!=1) throw new IOException("截图写入剪贴板失败");
            return true;
        }); } finally { File.Delete(path); CleanTemporary(); }
    }
    public Task<string> SaveAsync(ScreenshotImage image,string? folder,CancellationToken ct)
    {
        folder??=settings.SaveFolder??Path.Combine(pictures(),"Pane 截图");
        return Write(image,Path.GetFullPath(folder),"Pane 截图 "+DateTime.Now.ToString("yyyy-MM-dd HHmmss",System.Globalization.CultureInfo.InvariantCulture),ct);
    }
    public async Task<string> SaveTempAsync(ScreenshotImage image,CancellationToken ct)
    {
        string path=await Write(image,temporary,Guid.NewGuid().ToString("N"),ct);
        CleanTemporary();
        return path;
    }
    void CleanTemporary()
    {
        lock(cleanupGate)
        {
            if(disposed) return;
            DateTime now=DateTime.UtcNow;
            DateTime? next=null;
            try
            {
                if(Directory.Exists(temporary))
                    foreach(var file in Directory.EnumerateFiles(temporary,"*.png"))
                    {
                        if(!Guid.TryParseExact(Path.GetFileNameWithoutExtension(file),"N",out _)) continue;
                        var expiry=File.GetLastWriteTimeUtc(file).AddDays(1);
                        if(expiry<=now) File.Delete(file);
                        else if(next==null || expiry<next) next=expiry;
                    }
            }
            catch(Exception e) when(e is IOException or UnauthorizedAccessException) { next=now.AddMinutes(5); }
            if(next==null) { cleanup?.Dispose(); cleanup=null; return; }
            cleanup??=new System.Threading.Timer(_=>CleanTemporary());
            cleanup.Change(TimeSpan.FromMilliseconds(Math.Clamp((next.Value-now).TotalMilliseconds,1,86400000)),Timeout.InfiniteTimeSpan);
        }
    }
    static async Task<string> Write(ScreenshotImage image,string folder,string stem,CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if(image.Width<=0 || image.Height<=0 || image.Pixels.Length!=checked(image.Width*image.Height*4)) throw new ArgumentException(nameof(image));
        Directory.CreateDirectory(folder);
        string staging=Path.Combine(folder,Path.GetRandomFileName());
        var file=new FileStream(staging,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None);
        try
        {
            using(file)
            using(var stream=file.AsRandomAccessStream())
            {
                var encoder=await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId,stream);
                encoder.SetPixelData(BitmapPixelFormat.Bgra8,BitmapAlphaMode.Ignore,(uint)image.Width,(uint)image.Height,96,96,image.Pixels);
                await encoder.FlushAsync().AsTask(ct);
            }
            for(int n=1;;n++)
            {
                ct.ThrowIfCancellationRequested();
                string path=Path.Combine(folder,n==1 ? stem+".png" : $"{stem} ({n}).png");
                try { File.Move(staging,path); return path; }
                catch(IOException) when(File.Exists(path)) { }
            }
        }
        finally { File.Delete(staging); }
    }
    public void Dispose()
    {
        lock(cleanupGate) { disposed=true; cleanup?.Dispose(); cleanup=null; }
        if (window==0) return;
        if (registered) Native.UnregisterHotKey(window,1);
        Native.DestroyWindow(window);
        Native.UnregisterClassW(className,Native.GetModuleHandleW(null));
        window=0;
    }
}
