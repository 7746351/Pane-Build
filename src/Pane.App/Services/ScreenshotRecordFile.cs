using Pane.Services.Clipboard;

namespace Pane.Services;

internal sealed partial class ScreenshotService
{
    public Task CopyFileAsync(string path,CancellationToken ct) => Sta.Run(()=>{
        ct.ThrowIfCancellationRequested();
        string file=Path.GetFullPath(path);
        if(!File.Exists(file)) throw new FileNotFoundException("找不到录制文件");
        string list=file+"\0\0";
        if(NativeClip.PaneClipWrite(null,null,list,list.Length,ClipboardWriteMode.HistoryPaste)!=1)
            throw new IOException("录制文件写入剪贴板失败");
        return true;
    });
}
