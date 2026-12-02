using System.Runtime.InteropServices;
using Pane.Services;
using Pane.Services.Clipboard;
using Pane.Settings;

static partial class Program
{
    static void Record177Copy()
    {
        // 当前进程已经进入专用窗口站。为写入服务新建的 STA 线程准备该站的默认桌面。
        var station=GetProcessWindowStation();
        var desktop=CreateDesktopW("Default",0,0,0,0x10000000,0);
        Check(desktop!=0 && Sta.Run(()=>GetProcessWindowStation()==station).GetAwaiter().GetResult(),"写入线程在独立窗口站");
        var root=TestRoot();
        Directory.CreateDirectory(root);
        string file=Path.Combine(root,"计时器.mp4");
        File.WriteAllBytes(file,[0,1,2]);
        var store=new SettingsStore(root,Defaults());
        var source=new FakeSource();
        using var history=new ClipboardHistory(store,source,new IsolatedWriter(),new WindowsClipboardImages());
        history.Ready.GetAwaiter().GetResult();
        source.Emit(new(Text:"窗口站内的原有记录"));
        var before=history.Snapshot().Select(x=>x.Id).ToArray();
        new ScreenshotService().CopyFileAsync(file,default).GetAwaiter().GetResult();
        var platform=new WindowsClipboardCapture(store);
        Check(platform.Open(),"打开放有录制文件的独立剪贴板");
        try {
            var content=platform.Read(platform.Metadata());
            Check(content.Files?.SequenceEqual([file])==true,"CF_HDROP 文件路径完整");
            var h=NativeClip.GetClipboardData(NativeClip.RegisterClipboardFormatW("Preferred DropEffect"));
            var p=NativeClip.GlobalLock(h);
            try {Check(p!=0 && Marshal.ReadInt32(p)==1,"文件粘贴操作为复制");}
            finally {if(p!=0) NativeClip.GlobalUnlock(h);}
            Check(content.Own,"自身写入标记");
            source.Emit(content);
            Check(history.Snapshot().Select(x=>x.Id).SequenceEqual(before),"录屏复制不增加历史记录");
        } finally {platform.Close();}
    }
}
