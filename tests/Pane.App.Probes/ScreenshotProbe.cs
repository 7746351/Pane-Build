using Pane.Contracts;
using Pane.Services;
using Pane.Settings;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.UI.Xaml.Controls;
using Windows.UI.Composition;

namespace Pane;

public sealed partial class App
{
    [DllImport("user32",SetLastError=true)] static extern bool GetWindowDisplayAffinity(nint window,out uint affinity);
    readonly Stopwatch freezeClock=new();
    partial void OnFrameFrozen()=>freezeClock.Stop();
    [DllImport("user32")] static extern int GetWindowLongW(nint window,int index);
    [DllImport("user32")] static extern bool GetLayeredWindowAttributes(nint window,out uint key,out byte alpha,out uint flags);
    [DllImport("user32")] static extern nint SetActiveWindow(nint window);
    [DllImport("user32")] static extern nint SendMessageW(nint window,uint message,nint w,nint l);
    [DllImport("user32")] static extern nint GetTopWindow(nint window);
    [DllImport("user32")] static extern nint GetDC(nint window);
    [DllImport("user32")] static extern int ReleaseDC(nint window,nint dc);
    [DllImport("gdi32")] static extern uint GetPixel(nint dc,int x,int y);

    // 只在演示桌面的夹具内部采样；两张贴图均不抢焦点。
    async Task ProbePinPixels(List<string> log,Action<bool,string> check)
    {
        static Grid Box(byte gray)=>new() {Background=new Microsoft.UI.Xaml.Media.SolidColorBrush(
            Windows.UI.Color.FromArgb(255,gray,gray,gray))};
        static uint Pixel(int x,int y)
        {
            nint dc=GetDC(0);
            try {return GetPixel(dc,x,y);}
            finally {ReleaseDC(0,dc);}
        }
        var back=OpenScreenshotPin(new(20,20,180,150),_=>Box(240));
        try
        {
            await Task.Delay(350);
            check(Pixel(90,80)==0xf0f0f0 && Pixel(102,101)==0xf0f0f0,"底图岛显示测试底色");
            var pin=OpenScreenshotPin(new(60,50,80,50),_=>Box(32));
            try
            {
                await Task.Delay(300);
                check(Pixel(60,50)==0x202020 && Pixel(139,99)==0x202020,"贴图直角和岛内容");
                var edge=Pixel(102,101);
                log.Add($"贴图底边外第二像素 {edge:X6}，背景 F0F0F0");
                pin.SetOpacity(0.6);
                await Task.Delay(200);
                var gray=Pixel(90,80);
                log.Add($"六成透明度中心像素 {gray:X6}");
                check(gray is >0x202020 and <0xf0f0f0,"透明度改变岛的实际合成像素");
            }
            finally {pin.Close();}
        }
        finally {back.Close();}
    }
    static void ProbeGlassCompatibility(Action<bool,string> check)
    {
        List<(nint Window,int Attribute)> calls=[];
        bool rejectBackdrop=false;
        int Set(nint window,int attribute,ref int value,int size)
        {
            calls.Add((window,attribute));
            return rejectBackdrop && attribute==17 ? unchecked((int)0x80070057) : 0;
        }
        foreach(int build in new[]{19041,19045,21999,22000})
        {
            calls.Clear();
            bool enabled=Hosting.GlassPanel.ConfigureDwm(build,1,2,Set);
            check(enabled==(build>=22000),$"build {build} 主机背景可用性");
            (nint,int)[] expected=build>=22000 ? [(1,33),(1,34),(1,3),(2,33),(2,34),(2,3),(1,17)] : [(1,3),(2,3)];
            check(calls.SequenceEqual(expected),$"build {build} 双窗口 DWM 属性与顺序");
        }
        rejectBackdrop=true;
        check(!Hosting.GlassPanel.ConfigureDwm(22000,1,2,Set),"DWM 拒绝背景时回退");
        using var compositor=new Compositor();
        int attempts=0;
        CompositionBrush Reject(Compositor c,float saturation,float blur)
        {
            attempts++;
            throw new COMException("模拟效果工厂或主机画刷失败");
        }
        foreach(bool supported in new[]{false,true})
        {
            using var scene=new SceneB(compositor,false,false,supported);
            foreach(bool dark in new[]{false,true})
            {
                check(scene.ApplyMaterial(dark,false,1,0,Reject),"效果不可用时使用实底");
                var color=dark ? Windows.UI.Color.FromArgb(255,22,22,25) : Windows.UI.Color.FromArgb(255,249,249,250);
                check(scene.Root.Children.OfType<SpriteVisual>().Any(v=>v.Brush is CompositionColorBrush brush && brush.Color==color),"降级后安装当前主题的实底画刷");
            }
            check(attempts==(supported?2:0),"无主机背景时跳过效果创建");
        }
        if(OperatingSystem.IsWindowsVersionAtLeast(10,0,22000))
        {
            using var scene=new SceneB(compositor,false,false,true);
            foreach(float blur in new[]{0f,4f})
            {
                check(!scene.ApplyMaterial(false,false,1.6f,blur),"新版系统使用真实效果工厂");
                check(scene.Root.Children.OfType<SpriteVisual>().Any(v=>v.Brush is CompositionEffectBrush),"材质挂载合成效果画刷");
            }
            check(scene.ApplyMaterial(false,true,1.6f,0,Reject) && attempts==2,"关闭透明时不创建效果");
        }
    }
    async Task RunScreenshotProbe()
    {
        int checks=0;
        List<string> log=[];
        void Check(bool condition,string name)
        {
            if(!condition) throw new InvalidOperationException(name);
            checks++;
            log.Add("通过 "+name);
        }
        try
        {
            if(demo && Environment.GetEnvironmentVariable("PANE_VERIFY_PIN_PIXELS")=="1")
            {
                await ProbePinPixels(log,Check);
                return;
            }
            var service=screenshot??throw new InvalidOperationException("截图模块未启动");
            var token=cancellation.Token;
            ProbeGlassCompatibility(Check);
            using(var binding=new ScreenshotService(Store.DirectoryPath,true))
            {
                var key=new Hotkey(KeyModifiers.Ctrl|KeyModifiers.Shift|KeyModifiers.Alt,0x86);
                binding.Apply(new(key));
                Check(binding.HotkeyProblem==null,"测试组合键注册");
                using var collision=new ScreenshotService(Store.DirectoryPath,true);
                collision.Apply(new(key));
                Check(collision.HotkeyProblem!=null,"冲突报告");
                binding.Dispose();
                collision.Apply(new(key));
                Check(collision.HotkeyProblem==null,"注销和重绑");
            }

            var leaf=new ScreenshotFrame.Node(3,new(10,10,10,10),[]);
            var child=new ScreenshotFrame.Node(2,new(5,5,30,30),[leaf]);
            var parent=new ScreenshotFrame.Node(1,new(-10,-10,80,80),[child]);
            using(var tree=new ScreenshotFrame([parent],(_,_,_,rects,_)=>{
                rects[0]=new() {Left=11,Top=11,Right=18,Bottom=18};
                rects[1]=new() {Left=5,Top=5,Right=35,Bottom=35};
                return 2;
            }))
            {
                Check(tree.WindowsAt(12,12).Select(e=>e.Bounds).SequenceEqual([leaf.Bounds,child.Bounds,parent.Bounds]),"子窗口内外顺序");
                var elements=await tree.ElementsAtAsync(12,12,token);
                Check(elements.Count==3 && elements[0].Kind==ScreenshotElementKind.Control && elements[^1].Bounds==parent.Bounds,"控件到顶层顺序");
                Check(ReferenceEquals(elements,await tree.ElementsAtAsync(12,12,token)),"命中缓存");
                Check(tree.WindowsAt(99,99).Count==0,"桌面返回空");
            }
            using(var gate=new ManualResetEventSlim())
            using(var tree=new ScreenshotFrame([parent],(_,_,_,_,_)=>{gate.Wait(1000);return 0;}))
            {
                var elapsed=Stopwatch.StartNew();
                var fallback=await tree.ElementsAtAsync(12,12,token);
                gate.Set();
                Check(elapsed.ElapsedMilliseconds<500 && fallback[^1].Bounds==parent.Bounds,"UIA 超时返回窗口");
                log.Add($"超时返回 {elapsed.Elapsed.TotalMilliseconds:F1} ms");
            }
            var image=new ScreenshotImage(2,1,[1,2,3,255,4,5,6,255]);
            string pictures=Path.Combine(Store.DirectoryPath,"fixture-pictures");
            using(var defaults=new ScreenshotService(Store.DirectoryPath,false,()=>pictures))
            {
                var path=await defaults.SaveAsync(image,null,token);
                Check(Path.GetDirectoryName(path)==Path.Combine(pictures,"Pane 截图") && File.Exists(path),"默认图片子目录自动创建");
            }
            string directory=Path.Combine(Store.DirectoryPath,"save");
            service.Apply(new(SaveFolder:directory));
            string[] paths=await Task.WhenAll(Enumerable.Range(0,4).Select(_=>service.SaveAsync(image,null,token)));
            Check(paths.Distinct().Count()==4 && paths.All(File.Exists),"设置目录创建与并发保存");
            Check(paths.Any(p=>System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileName(p),@"^Pane 截图 \d{4}-\d\d-\d\d \d{6} \(2\)\.png$")),"文件名和重名编号");
            string old=await service.SaveTempAsync(image,token);
            File.SetLastWriteTimeUtc(old,DateTime.UtcNow.AddDays(-2));
            string fresh=await service.SaveTempAsync(image,token);
            Check(!File.Exists(old) && File.Exists(fresh),"临时文件清理");
            var watch=Stopwatch.StartNew();
            using(var frame=(ScreenshotFrame)await service.FreezeAsync(token))
            {
                watch.Stop();
                foreach(var (m,backend) in frame.Monitors.Zip(frame.Backends))
                {
                    log.Add($"屏幕 {m.Bounds} 比例 {m.Scale} 后端 {backend} 冻结 {watch.Elapsed.TotalMilliseconds:F1} ms");
                    if(Environment.OSVersion.Version.Build<22000) Check(backend==2,"旧版系统实际冻结后端为 GDI");
                    Check(m.Image.Width==m.Bounds.Width && m.Image.Height==m.Bounds.Height && m.Image.Pixels.Length==m.Image.Width*m.Image.Height*4,"物理像素尺寸");
                    Check(Enumerable.Range(0,m.Image.Width*m.Image.Height).All(i=>m.Image.Pixels[i*4+3]==255),"像素不透明");
                }
            }
            bool DefaultAffinity(nint window)
            {
                bool ok=GetWindowDisplayAffinity(window,out uint value);
                if(!ok) log.Add($"亲和性查询失败 hwnd={window:X} error={Marshal.GetLastWin32Error()}");
                return ok && value==0;
            }
            var pin=OpenScreenshotPin(new(20,20,100,80),_=>new Grid());
            pin.Resize(110,90);
            Check(pins.Count==1,"贴图宿主");
            pin.SetOpacity(0.6);
            Check((GetWindowLongW(pin.Handle,-20)&0x80000)!=0 &&
                GetLayeredWindowAttributes(pin.Handle,out _,out byte alpha,out uint flags) &&
                alpha==153 && flags==2,"贴图整窗透明度");
            List<bool> active=[];
            var other=OpenScreenshotPin(new(150,20,40,40),_=>new Grid());
            SetActiveWindow(other.Handle);
            // 从岛窗口查询客户区左键的系统激活决定，不移动用户鼠标。
            var mouseActivation=SendMessageW(GetTopWindow(pin.Handle),0x21,pin.Handle,(0x201<<16)|1);
            Check(mouseActivation==1,"客户区左键允许激活并传递给岛");
            pin.ActiveChanged+=active.Add;
            SetActiveWindow(pin.Handle);
            Check(Native.IsChild(pin.Handle,Native.GetFocus()),"激活后焦点在贴图岛内");
            SetActiveWindow(other.Handle);
            log.Add("贴图激活事件 "+string.Join(",",active));
            Check(active.SequenceEqual([true,false]),"贴图激活和失活各一次");
            other.Close();
            Check(DefaultAffinity(pin.Handle),"贴图 WDA_NONE");

            foreach(var (source,command,key,hide) in new[] {
                (ScreenshotSource.SuperPanel,"show-super","super",true),
                (ScreenshotSource.Tray,"tray-menu 400,400","tray",true),
                (ScreenshotSource.Hotkey,"show-launcher","launcher",false),
                (ScreenshotSource.Gesture,"show-launcher","launcher",false)})
            {
                Command(command);
                await Task.Delay(350);
                var origin=panels[key];
                Check(origin.Shown && Native.IsWindowVisible(origin.Input),$"{source} 请求前面板可见");
                service.Request(source);
                Check(origin.Shown!=hide && Native.IsWindowVisible(origin.Input)!=hide &&
                    Native.IsWindowVisible(origin.Visual)!=hide,$"{source} 发起时面板可见性");
                for(int i=0;i<200 && screenshotWindows.Count==0 && service.Busy;i++) await Task.Delay(10);
                Check(screenshotFrame!=null,$"{source} 冻结完成");
                CloseScreenshot();
                origin.HideImmediately();
            }
            using var baseline=await service.FreezeAsync(token);
            Command("show-launcher");
            await Task.Delay(600);
            var launcher=panels["launcher"];
            Check(launcher.Shown && Native.IsWindowVisible(launcher.Input),"启动器已显示");
            foreach(var panel in panels.Values)
            {
                Check(DefaultAffinity(panel.Visual),"视觉窗 WDA_NONE");
                Check(DefaultAffinity(panel.Input),"内容窗 WDA_NONE");
            }
            using var visible=await service.FreezeAsync(token);
            Native.GetWindowRect(launcher.Input,out var rect);
            freezeClock.Restart();
            service.Request(ScreenshotSource.Launcher);
            Check(!launcher.Shown && !Native.IsWindowVisible(launcher.Input) && !Native.IsWindowVisible(launcher.Visual),"启动器双窗口同步隐藏");
            for(int i=0;i<200 && screenshotWindows.Count==0 && service.Busy;i++) await Task.Delay(10);
            Check(screenshotFrame!=null && screenshotWindows.Count==screenshotFrame.Monitors.Count,"每屏一个截图层");
            foreach(var overlay in screenshotWindows) Check(DefaultAffinity(overlay.Handle),"截图层 WDA_NONE");
            log.Add($"Request(Launcher) 到冻结完成 {freezeClock.Elapsed.TotalMilliseconds:F1} ms");
            var saved=screenshotFrame!;
            var m0=baseline.Monitors.First(m=>m.Primary);
            var m1=visible.Monitors.First(m=>m.Primary);
            var m2=saved.Monitors.First(m=>m.Primary);
            int changed=0,restored=0;
            for(int y=Math.Max(rect.Top,m0.Bounds.Y);y<Math.Min(rect.Bottom,m0.Bounds.Bottom);y++)
                for(int x=Math.Max(rect.Left,m0.Bounds.X);x<Math.Min(rect.Right,m0.Bounds.Right);x++)
                {
                    int offset=((y-m0.Bounds.Y)*m0.Image.Width+x-m0.Bounds.X)*4;
                    int before=BitConverter.ToInt32(m0.Image.Pixels,offset);
                    if(before==BitConverter.ToInt32(m1.Image.Pixels,offset)) continue;
                    changed++;
                    if(before==BitConverter.ToInt32(m2.Image.Pixels,offset)) restored++;
                }
            log.Add($"启动器范围内显示前后改变 {changed} 像素，请求后恢复 {restored}");
            if(changed>0) Check(restored==changed,"启动器像素已恢复");
            Check(saved.WindowsAt(60,50).Any(e=>e.Bounds==new ScreenRect(20,20,110,90)),"窗口表收录贴图");
            int requests=0;
            service.Requested+=(_,_)=>requests++;
            service.Request(ScreenshotSource.Launcher);
            Check(requests==0,"截图期间去重");
            await Modules.ApplyAsync(Modules.Preview(ModuleIds.Screenshot,false),token);
            Check(Screenshot==null && pins.Count==0 && screenshotWindows.Count==0 && saved.Monitors.Count==0,"停用清理窗口和位图");
        }
        catch(Exception ex) { log.Add(ex.ToString()); Environment.ExitCode=1; Console.Error.WriteLine(ex); }
        finally
        {
            log.Add($"assertions={checks}");
            File.WriteAllLines(output+".screenshot-result",log);
            Shutdown();
        }
    }
}
