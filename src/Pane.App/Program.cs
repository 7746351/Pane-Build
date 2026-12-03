using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

internal static class Program
{
    [STAThread] static void Main()
    {
        // 诊断：把「未处理异常」和「首次异常」都写进 pane-crash.log（Win10 上闪退通常没有对话框）
        bool diag=Environment.GetEnvironmentVariable("PANE_DIAG")=="1";
        void Diag(string msg){if(!diag)return;try{File.AppendAllText(Path.Combine(Path.GetTempPath(),"pane-crash.log"),$"[DIAG] {DateTime.Now:HH:mm:ss.fff} [T{Environment.CurrentManagedThreadId}] {msg}{Environment.NewLine}");}catch{}}
        AppDomain.CurrentDomain.UnhandledException+=(_,e)=>{var x=e.ExceptionObject as Exception;Diag($"[UE] terminating={e.IsTerminating} {x?.GetType().FullName} hr=0x{x?.HResult:X8} {x?.Message}\n{x?.StackTrace}");};
        if(diag)AppDomain.CurrentDomain.FirstChanceException+=(_,e)=>{var x=e.Exception;if(x is IOException or OperationCanceledException)return;Diag($"[FCE] {x.GetType().FullName} hr=0x{x.HResult:X8} {x.Message}");};
        var args=Environment.GetCommandLineArgs().Skip(1).ToArray();
        var mode = Pane.Hosting.RuntimeMode.Current;
        if (Environment.GetEnvironmentVariable("PANE_DEMO") == "1" ||
            Environment.GetEnvironmentVariable("PANE_VERIFY") == "1" ||
            Environment.GetEnvironmentVariable("PANE_OBSERVE") == "1" ||
            !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("PANE_RESULT")))
            Pane.Diagnostics.ProcessErrorMode.ReportUnhandledToStandardError();
        if (args is ["--crash-selftest"] && Environment.GetEnvironmentVariable("PANE_DEMO") == "1" &&
            !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("PANE_DATA_DIR")) &&
            !string.Equals(mode.DataDirectory, Pane.Settings.SettingsStore.ProductionDirectory, StringComparison.OrdinalIgnoreCase))
        {
            AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            {
                if (e.ExceptionObject is Exception error) new Pane.Hosting.CrashLog(mode.DataDirectory).Write(error);
            };
            throw new InvalidOperationException("Pane crash self-test");
        }
        Pane.Hosting.SetupCrashDiagnostics.Install(args);
        if (mode.IsPortable)
        {
            Environment.ExitCode = mode.CheckWritable(AppContext.BaseDirectory, folder => {
                Pane.Hosting.SetupEntry.InitializeLanguage(mode.DataDirectory);
                MessageBoxW(0, string.Format(Pane.Localization.Strings.Startup_PortableReadOnly, folder), "Pane", 0x10);
            });
            if (Environment.ExitCode != 0) return;
            if (args is ["--portable-probe"]) { RunApplication(); return; }
        }
        Pane.Hosting.StartupDirectory.Initialize(args);
        if(!mode.IsPortable && Pane.Hosting.SetupEntry.TryRun(args,RunApplication))return;
        if(args.FirstOrDefault()=="--launcher-index") { Environment.ExitCode=Pane.Services.Launcher.IndexWorker.Run(args);return; }
        var command=Pane.Hosting.LaunchArguments.Parse(args);if(command==Pane.Hosting.LaunchCommand.Invalid){Environment.ExitCode=2;return;}
        try {Pane.Hosting.AutostartDiagnostics.Begin(command);Pane.Hosting.RestartProcess.WaitForParent();bool entered=Pane.Hosting.SingleInstance.Enter(command);Pane.Hosting.AutostartDiagnostics.AfterSingleInstance(command,entered);if(!entered)return;if(!Pane.Hosting.OfflineMode.On&&Pane.App.TryStartupUpdate())return;Pane.Hosting.NativeCrashRecovery.Start();RunApplication();}
        catch(Exception error){Pane.Hosting.AutostartDiagnostics.Failed(command,error);if(Pane.Hosting.RuntimeMode.Current.IsProduction)new Pane.Hosting.CrashLog(Pane.Hosting.RuntimeMode.Current.DataDirectory).Write(error);Environment.ExitCode=1;}
        finally {Pane.Hosting.NativeCrashRecovery.Current?.Stop();Pane.Hosting.SingleInstance.Release();}
        if(Pane.Hosting.RestartProcess.Requested && Environment.ExitCode==0) {
            try { Pane.Hosting.RestartProcess.Start(); }
            catch(Exception error){if(Pane.Hosting.RuntimeMode.Current.IsProduction)new Pane.Hosting.CrashLog(Pane.Hosting.RuntimeMode.Current.DataDirectory).Write(error);Environment.ExitCode=1;}
        }
    }
    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet=System.Runtime.InteropServices.CharSet.Unicode, ExactSpelling=true)]
    static extern int MessageBoxW(nint owner, string message, string title, uint flags);

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    static void RunApplication()
    {
        static void Log(string msg){if(Environment.GetEnvironmentVariable("PANE_DIAG")!="1")return;try{File.AppendAllText(Path.Combine(Path.GetTempPath(),"pane-crash.log"),$"[PROG] {DateTime.Now:HH:mm:ss.fff} {msg}{Environment.NewLine}");}catch{}}
        Log($"RunApplication enter build={Environment.OSVersion.Version.Build}");
        // 注意：WindowsAppSDKSelfContained=true 时不需要 Bootstrap.Initialize（微软文档明确写着），
        // 17763 上实测它只会抛 COMException（找不到框架包），没有收益，已移除。
        try
        {
            Log("ComWrappersSupport.Initialize...");
            WinRT.ComWrappersSupport.InitializeComWrappers();
            Log("Application.Start...");
            Application.Start(parameters=>{
                Log("Application.Start callback enter");
                SynchronizationContext.SetSynchronizationContext(new Microsoft.UI.Dispatching.DispatcherQueueSynchronizationContext(Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread()));
                Log("DispatcherQueue context set");
                _ = new Pane.App();
                Log("Pane.App created");
            });
            Log("Application.Start returned");
        }
        catch(Exception ex){ Log($"RunApplication EX: {ex}"); throw; }
    }
}
internal sealed partial class TransparentBackdrop : SystemBackdrop
{
    Windows.UI.Composition.Compositor? compositor;
    protected override void OnTargetConnected(Microsoft.UI.Composition.ICompositionSupportsSystemBackdrop target,XamlRoot root)
    {
        base.OnTargetConnected(target,root);
        Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread().EnsureSystemDispatcherQueue();
        compositor=new();target.SystemBackdrop=compositor.CreateColorBrush(Microsoft.UI.Colors.Transparent);
    }
    // 窗口激活、系统主题变化时 WinUI 会调这个；基类实现在我们的 DesktopWindowXamlSource 上抛 E_INVALIDARG，
    // 正式版里设置窗口获得 / 失去焦点就会崩（2026-10-29 崩溃记录）。透明背景不随这些配置变化，什么都不做。
    protected override void OnDefaultSystemBackdropConfigurationChanged(Microsoft.UI.Composition.ICompositionSupportsSystemBackdrop target,XamlRoot root){}
    protected override void OnTargetDisconnected(Microsoft.UI.Composition.ICompositionSupportsSystemBackdrop target)
    {target.SystemBackdrop=null;compositor?.Dispose();base.OnTargetDisconnected(target);}
}
