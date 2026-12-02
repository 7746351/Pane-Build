using System.Runtime.InteropServices;
using Pane.Contracts;
using Pane.Services;
using Pane.Services.Clipboard;

static partial class Program
{
    [DllImport("user32.dll")] static extern nint SetClipboardData(uint format,nint memory);
    [DllImport("kernel32.dll")] static extern nint GlobalAlloc(uint flags,nuint bytes);
    [DllImport("kernel32.dll")] static extern nint GlobalFree(nint memory);

    static void Screenshot174Cases()
    {
        // 两个自造 RGBA 像素：(48,32,16,0) 和 (200,100,50,128)。
        var root=TestRoot();
        Directory.CreateDirectory(root);
        string path=Path.Combine(root,"alpha.png");
        File.WriteAllBytes(path,Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAIAAAABCAYAAAD0In+KAAAAEUlEQVR4nGMwUBBgOJFi1AAAB/kCP4shU38AAAAASUVORK5CYII="));
        Check(NativeClip.PaneClipWrite(null,path,null,0,ClipboardWriteMode.Screenshot)==1,"写入隔离剪贴板");
        Check(NativeClip.OpenClipboard(0),"打开截图夹具剪贴板");
        byte[] png;
        byte[] Bytes(uint id)
        {
            var handle=NativeClip.GetClipboardData(id);
            var p=NativeClip.GlobalLock(handle);
            if(p==0) throw new InvalidDataException();
            try
            {
                var data=new byte[checked((int)NativeClip.GlobalSize(handle))];
                Marshal.Copy(p,data,0,data.Length);
                return data;
            }
            finally { NativeClip.GlobalUnlock(handle); }
        }
        try
        {
            Check(NativeClip.GetClipboardData(NativeClip.RegisterClipboardFormatW("Pane.ScreenshotClipboard"))!=0,"截图来源标记");
            png=Bytes(NativeClip.RegisterClipboardFormatW("PNG"));
            var dib=Bytes(8);
            Check(dib.AsSpan(40,8).SequenceEqual(new byte[]{255,255,255,255,152,177,227,255}),"传统 DIB 垫白底");
            var v5=Bytes(17);
            Check(v5.AsSpan(124,8).SequenceEqual(new byte[]{16,32,48,0,50,100,200,128}),"DIBV5 保留直通色值");
        }
        finally { NativeClip.CloseClipboard(); }
        using var stream=new MemoryStream(png).AsRandomAccessStream();
        var decoder=Windows.Graphics.Imaging.BitmapDecoder.CreateAsync(stream).AsTask().GetAwaiter().GetResult();
        var read=decoder.GetPixelDataAsync(Windows.Graphics.Imaging.BitmapPixelFormat.Bgra8,
            Windows.Graphics.Imaging.BitmapAlphaMode.Straight,new(),Windows.Graphics.Imaging.ExifOrientationMode.IgnoreExifOrientation,
            Windows.Graphics.Imaging.ColorManagementMode.DoNotColorManage).AsTask().GetAwaiter().GetResult();
        Check(read.DetachPixelData().SequenceEqual(new byte[]{16,32,48,0,50,100,200,128}),"PNG 保留直通色值");
    }
    static void Pin173Cases()=>PinCases(false);
    static void Pin175Cases()=>PinCases(true);
    static void PinCases(bool advanced)
    {
        string root=TestRoot();
        Directory.CreateDirectory(root);
        PinContent? Read() => ScreenshotPinReader.ReadAsync(default).GetAwaiter().GetResult();
        void Write(params (uint Format,byte[] Bytes)[] formats)
        {
            nint owner=CreateWindowExW(0,"STATIC","fixture",0,0,0,0,0,-3,0,0,0);
            if(owner==0) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
            if(!NativeClip.OpenClipboard(owner)) { DestroyWindow(owner); throw new IOException(); }
            try
            {
                if(!EmptyClipboard()) throw new IOException();
                foreach(var (format,bytes) in formats)
                {
                    nint memory=GlobalAlloc(2,(nuint)bytes.Length);
                    try
                    {
                        nint target=NativeClip.GlobalLock(memory);
                        if(target==0) throw new IOException();
                        try { Marshal.Copy(bytes,0,target,bytes.Length); }
                        finally { NativeClip.GlobalUnlock(memory); }
                        if(SetClipboardData(format,memory)==0) throw new IOException();
                        memory=0;
                    }
                    finally { if(memory!=0) GlobalFree(memory); }
                }
            }
            finally { NativeClip.CloseClipboard(); DestroyWindow(owner); }
        }
        if(advanced)
        {
            var data=Convert.FromBase64String("R0lGODlhAgABAIEAAP8AAAAAAAAAAAAAACH/C05FVFNDQVBFMi4wAwEAAAAh+QQACgAAACwAAAAAAgABAAAIBQABAAgIACH5BAEKAAEALAAAAAACAAEAgQD/AAAAAAAAAAAAAAgFAAEACAgAOw==");
            uint fmt=NativeClip.RegisterClipboardFormatW("GIF"),pngId=NativeClip.RegisterClipboardFormatW("PNG");
            var alt=Png(7,11,175);
            Write((pngId,alt),(fmt,data));
            bool Original(PinContent? pin)=>pin is { Image.Width:2,Gif:{} raw } && raw.SequenceEqual(data) &&
                pin.Image.Pixels.Take(4).SequenceEqual(new byte[]{0,0,255,255});
            Check(Original(Read()),"注册 GIF 优先于 PNG，保留原始动图");
            byte[] Drop(string file)
            {
                byte[] name=System.Text.Encoding.Unicode.GetBytes(file+"\0\0");
                byte[] drop=new byte[20+name.Length];
                drop[0]=20; drop[16]=1; name.CopyTo(drop,20);
                return drop;
            }
            string animated=Path.Combine(root,"clip.gif"),still=Path.Combine(root,"clip.png");
            File.WriteAllBytes(animated,data); File.WriteAllBytes(still,alt);
            Write((15,Drop(animated)),(pngId,alt));
            Check(Original(Read()),"单个 GIF 文件优先于 PNG");
            var files=new ClipEntry("fixture",ClipKind.Files,null,[animated],null,null,null,"test",null,DateTimeOffset.UtcNow,false);
            Check(Original(ScreenshotPinReader.ReadAsync(files,default).GetAwaiter().GetResult()),"历史 GIF 原始字节");
            Write((15,Drop(still)));
            Check(Read() is {Image.Width:7,Image.Height:11,Gif:null},"剪贴板单个 PNG 文件");
            var large=new byte[32*1024*1024+1]; data.CopyTo(large,0);
            Write((fmt,large));
            Check(Read() is {Image.Width:2,Gif:null},"超限注册 GIF 退回首帧");
            File.WriteAllBytes(animated,large);
            Check(ScreenshotPinReader.ReadAsync(files,default).GetAwaiter().GetResult() is {Image.Width:2,Gif:null},"超限历史 GIF 退回首帧");
            Write((fmt,"broken"u8.ToArray()),(pngId,alt));
            Check(Read() is {Image.Width:7,Gif:null},"损坏 GIF 继续读取 PNG");
            Write((fmt,data[..^12]));
            Check(Read() is {Image.Width:2,Gif:null},"截断第二帧时保留第一帧");
            return;
        }
        Write();
        Check(Read()==null,"空剪贴板");
        void WriteText(string s) => Write((13,System.Text.Encoding.Unicode.GetBytes(s+"\0")));
        WriteText("fixture");
        Check(Read() is {Kind:PinContentKind.Text,Text:"fixture"},"Unicode 文字");
        foreach(string value in new[]{"#1aF","#11aaff","rgb(17, 170, 255)"})
        {
            WriteText(value);
            Check(Read() is {Kind:PinContentKind.Color,Text:"#11AAFF"},"规范化全文颜色 "+value);
        }
        WriteText("前缀 #abc");
        Check(Read()?.Kind==PinContentKind.Text,"带上下文的颜色保留原文");
        WriteText(new string('x',20001));
        Check(Read()?.Text?.Length==20000,"长文本截断");

        // 2x1 的 24 位自下而上 DIB，最后两个字节为行填充。
        var dib=new byte[48];
        BitConverter.GetBytes(40).CopyTo(dib,0);
        BitConverter.GetBytes(2).CopyTo(dib,4);
        BitConverter.GetBytes(1).CopyTo(dib,8);
        dib[12]=1; dib[14]=24; dib[40]=17; dib[41]=34; dib[42]=51;
        Write((8,dib));
        Check(Read()?.Image is {Width:2,Height:1} image && image.Pixels.Take(4).SequenceEqual(new byte[]{17,34,51,255}),"DIB 转 BGRA");
        byte[] v5=new byte[128];
        BitConverter.GetBytes(124).CopyTo(v5,0);
        BitConverter.GetBytes(1).CopyTo(v5,4); BitConverter.GetBytes(1).CopyTo(v5,8);
        v5[12]=1; v5[14]=24; v5[124]=68; v5[125]=85; v5[126]=102;
        Write((8,dib),(17,v5));
        Check(Read()?.Image is {Width:1,Height:1} newer && newer.Pixels.SequenceEqual(new byte[]{68,85,102,255}),"DIBV5 优先于 DIB");
        byte[] png=Png(31,17,173);
        Write((8,dib),(17,v5),(NativeClip.RegisterClipboardFormatW("PNG"),png));
        uint sequence=SelectionNative.GetClipboardSequenceNumber();
        Check(Read()?.Image is {Width:31,Height:17} && sequence==SelectionNative.GetClipboardSequenceNumber(),"PNG 优先且读取不改剪贴板");

        WriteText("重试");
        nint owner=CreateWindowExW(0,"STATIC","lock",0,0,0,0,0,-3,0,0,0);
        if(owner==0) throw new IOException();
        try
        {
            if(!NativeClip.OpenClipboard(owner)) throw new IOException();
            Task<PinContent?> pending;
            try
            {
                pending=ScreenshotPinReader.ReadAsync(default);
                Thread.Sleep(90);
                Check(!pending.IsCompleted,"占用时等候重试");
            }
            finally { NativeClip.CloseClipboard(); }
            Check(pending.GetAwaiter().GetResult()?.Text=="重试","释放后重试成功");
            if(!NativeClip.OpenClipboard(owner)) throw new IOException();
            try
            {
                try { Read(); throw new Exception("应报告占用"); }
                catch(IOException) { Check(true,"重试耗尽后抛错"); }
            }
            finally { NativeClip.CloseClipboard(); }
        }
        finally { DestroyWindow(owner); }

        string path=Path.Combine(root,"original.png"),thumb=Path.Combine(root,"thumb.png");
        File.WriteAllBytes(path,png); File.WriteAllBytes(thumb,Png(3,2,173));
        var entry=new ClipEntry("fixture",ClipKind.Image,null,null,new(thumb),31,17,"test",null,DateTimeOffset.UtcNow,false,path);
        PinContent? History(ClipEntry e)=>ScreenshotPinReader.ReadAsync(e,default).GetAwaiter().GetResult();
        Check(History(entry)?.Image is {Width:31,Height:17},"历史读取原图");
        Check(History(entry with{Kind=ClipKind.Files,Files=[thumb]})?.Image is {Width:3,Height:2},"单个图片文件");
        Check(History(entry with{Kind=ClipKind.Files,Files=[path,thumb]})==null,"多个文件不贴图");
        Check(History(entry with{Kind=ClipKind.Color,Text="#8011aaff"})?.Text=="#11AAFF","历史颜色按 RGB 规范化");
        Check(History(entry with{Kind=ClipKind.Link,Text="https://example.test"})?.Kind==PinContentKind.Text,"链接按文字返回");
        // 两帧为纯红和纯绿，通过返回的 BGRA 验证只取第一帧。
        string gif=Path.Combine(root,"frames.gif");
        File.WriteAllBytes(gif,Convert.FromBase64String("R0lGODlhAgABAIEAAP8AAAAAAAAAAAAAACH/C05FVFNDQVBFMi4wAwEAAAAh+QQACgAAACwAAAAAAgABAAAIBQABAAgIACH5BAEKAAEALAAAAAACAAEAgQD/AAAAAAAAAAAAAAgFAAEACAgAOw=="));
        Check(History(entry with{Kind=ClipKind.Files,Files=[gif]})?.Image is {} first &&
            first.Pixels.Take(4).SequenceEqual(new byte[]{0,0,255,255}),"GIF 第一帧");
        File.WriteAllBytes(path,Png(20000,2,0));
        Check(History(entry)?.Image is {Width:16384,Height:1},"长边等比缩放");
    }
}
