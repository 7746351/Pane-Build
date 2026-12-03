using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

internal static class Program
{
    [STAThread] static void Main()
    {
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
        try {Pane.Hosting.AutostartDiagnostics.Begin(command);Pane.Hosting.RestartProcess.WaitForParent();bool entered=Pane.Hosting.SingleInstance.Enter(command);Pane.Hosting.AutostartDiagnostics.AfterSingleInstance(command,entered);if(!entered)return;if(Pane.App.TryStartupUpdate())return;Pane.Hosting.NativeCrashRecovery.Start();RunApplication();}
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
        static void Log(string msg){try{File.AppendAllText(Path.Combine(Path.GetTempPath(),"pane-crash.log"),$"[PROG] {DateTime.Now:HH:mm:ss.fff} {msg}{Environment.NewLine}");}catch{}}
        Log($"RunApplication enter build={Environment.OSVersion.Version.Build}");
        // WinAppSDK SelfContained + BootstrapInitialize=false 在 Win10 17763 上
        // 必须手动调用 Bootstrap.Initialize() 注册 WinRT 动态依赖
        // 否则 WinRT 框架状态异常 → 异步后台崩溃（WinUI 内部）
        try { Microsoft.Windows.ApplicationModel.DynamicDependency.Bootstrap.Initialize(0x00020003); Log("Bootstrap.Initialize OK"); }
        catch(Exception ex){ Log($"Bootstrap.Initialize FAIL: {ex.GetType().Name}: {ex.Message}"); }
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
        finally
        {
            try { Microsoft.Windows.ApplicationModel.DynamicDependency.Bootstrap.Shutdown(); Log("Bootstrap.Shutdown OK"); }
            catch(Exception ex){ Log($"Bootstrap.Shutdown FAIL: {ex.Message}"); }
        }
    }
}
