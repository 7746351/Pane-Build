#if PANE_HIDDEN_DESKTOP
using System.Diagnostics;
using System.Runtime.InteropServices;
using Pane.Gestures;
using Pane.Contracts;
using Pane.Services.Launcher;
using Pane.Settings;

static partial class Program
{
    [DllImport("user32.dll")] static extern bool ShowWindowAsync(nint window, int command);
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(nint window, int attribute, ref int value, int size);
    [DllImport("user32.dll")] static extern bool ShowWindow(nint window, int command);

    static async Task HiddenSwitchWindow180(string exe)
    {
        HiddenDesktop027.Require();
        var root = Path.GetDirectoryName(exe)!;
        var settings = new SettingsStore(root, Defaults());
        var app = new IndexedApp("app:probe", new("Probe", []), exe, false, null) { Target = exe };
        var executor = new FakeExecutor();
        using var search = new LauncherSearch(settings, new Index076([app]), new FakeFiles(), executor);
        await search.Indexing;
        using var probe = Process.Start(new ProcessStartInfo(exe) { UseShellExecute = false })!;
        var handles = new List<nint>();
        try
        {
            Check(SpinWait.SpinUntil(() => File.Exists(exe + ".ready"), 5000), "探针已创建");
            nint window = (nint)long.Parse(File.ReadAllText(exe + ".ready"));
            nint Fixture(int style = 0, nint owner = 0, bool visible = true)
            {
                var h = CreateWindowExW(style, "STATIC", "180", visible ? 0x10cf0000u : 0xcf0000u,
                    0, 0, 50, 50, owner, 0, 0, 0);
                Check(h != 0, "创建隔离的测试窗口");
                if (visible) ShowWindow(h, 4);
                handles.Add(h);
                return h;
            }
            var system = new AppWindows();
            nint witness = Fixture();
            nint hidden = Fixture(visible: false), tool = Fixture(0x80), owned = Fixture(owner: witness);
            nint forced = Fixture(0x40000, witness), cloaked = Fixture(), overlay = Fixture(0x8000000);
            int cloak = 1;
            bool cloakSet = DwmSetWindowAttribute(cloaked, 13, ref cloak, 4) >= 0;
            var own = system.Find(Environment.ProcessPath!, false);
            Write($"filter regular={own.Contains(witness)} forced={own.Contains(forced)} hidden={own.Contains(hidden)} tool={own.Contains(tool)} owned={own.Contains(owned)} cloakSet={cloakSet} cloakedFound={own.Contains(cloaked)}");
            Check(own.Contains(witness) && own.Contains(forced) && !own.Contains(hidden) && !own.Contains(tool) && !own.Contains(overlay) &&
                !own.Contains(owned) && (!cloakSet || !own.Contains(cloaked)), "任务栏样式、所有者、隐藏和遮蔽过滤");
            var row = ApplicationSource.Item(app, LauncherGroups.Applications);
            double maxLookup = 0, maxMenu = 0;
            for (int i = 0; i < 10; i++)
            {
                var watch = Stopwatch.StartNew();
                Check(system.Find(exe, false).SequenceEqual([window]), "最小化窗口仍能找到");
                maxLookup = Math.Max(maxLookup, watch.Elapsed.TotalMilliseconds);
                watch.Restart();
                var actions = search.GetActionsAsync(row, default).GetAwaiter().GetResult();
                maxMenu = Math.Max(maxMenu, watch.Elapsed.TotalMilliseconds);
                Check(actions[0] == LauncherItemAction.NewWindow, "最小化应用提供新窗口");
            }
            Write($"samples=10 findMaxMs={maxLookup:F2} menuMaxMs={maxMenu:F2} cloakSupported={cloakSet}");
            Check(maxMenu < 300, "菜单在时限内取得");
            using var gestures = new CommandExecutor(new WindowsSystem(() => {}, logRoot: root));
            var context = new GestureTarget(witness, (uint)Environment.ProcessId, Environment.ProcessPath!, "STATIC", new(0,0), new(0,0));
            foreach (string entry in new[] { "launcher", "gesture" })
            {
                ShowWindowAsync(window, 6);
                Check(SpinWait.SpinUntil(() => IsIconic(window), 1500), "探针已最小化");
                SetWindowPos(witness, 0, 0, 0, 0, 0, 0x13);
                int rejectedBefore = Rejections();
                if (entry == "launcher") search.ExecuteAsync(row, default).GetAwaiter().GetResult();
                else gestures.Execute(new OpenCommand(exe), context);
                var wait = Stopwatch.StartNew();
                while ((IsIconic(window) || !Above(window, witness)) && wait.ElapsedMilliseconds < 1500)
                {
                    while (PeekMessageW(out var message, 0, 0, 0, 1)) DispatchMessageW(ref message);
                    Thread.Sleep(5);
                }
                var sameName = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(exe));
                try
                {
                    Write($"{entry} restored={!IsIconic(window)} raised={Above(window,witness)} " +
                        $"foreground={GetForegroundWindow()==window} rejected={Rejections()-rejectedBefore} processes={sameName.Length}");
                    // 非输入桌面可能始终没有系统前台窗口，层序与系统返回值分别记入证据。
                    Check(!IsIconic(window) && executor.Calls.Count == 0 &&
                        sameName.Length == 1 && sameName[0].Id == probe.Id, "原窗口还原且仅有一个探针进程");
                }
                finally { foreach (var process in sameName) process.Dispose(); }
            }
        }
        catch (Exception error) { Write(error.GetType().Name + " " + error.Message); throw; }
        finally
        {
            for (int i = handles.Count - 1; i >= 0; --i) DestroyWindow(handles[i]);
            File.WriteAllText(exe + ".exit", "");
            if (!probe.WaitForExit(2500)) { probe.Kill(); probe.WaitForExit(); }
        }

        void Write(string line) => File.AppendAllText(exe + ".log", line + Environment.NewLine);
        int Rejections()
        {
            var log = Path.Combine(root, "logs", "app-window.log");
            return File.Exists(log) ? File.ReadAllLines(log).Length : 0;
        }
    }
}
#endif
