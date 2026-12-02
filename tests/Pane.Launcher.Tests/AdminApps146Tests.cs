using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Nodes;
using Pane.Contracts;
using Pane.Services.Launcher;
using Pane.Settings;

static partial class Program
{
    static async Task AdminApps146Tests()
    {
        string root = TestResults.NewDirectory("146-");
        Directory.CreateDirectory(root);
        var defaults = Defaults();
        var store = new SettingsStore(root, defaults);
        var file = Path.Combine(root, "settings.json");
        var old = JsonSerializer.SerializeToNode(defaults, SettingsJson.Default.PaneSettings)!.AsObject();
        old["Launcher"]!.AsObject().Remove("AdminApps");
        File.WriteAllText(file, old.ToJsonString());
        store.Load();
        Check(store.Current.Launcher.AdminApps.Length == 0, "旧设置默认空数组");

        var table = new PinyinTable();
        var app = new IndexedApp("app:desk", table.Create("Desk"), "desk.lnk", false, null);
        var packaged = new IndexedApp("app:term", table.Create("终端"), WindowsLauncherActionPlatform.TerminalId, true, null);
        var plain = new IndexedApp("app:plain", table.Create("Plain"), "plain.exe", false, null);
        var entries = new[] { app.Id, packaged.Id, "app:removed" };
        store.Save(defaults with { Launcher = defaults.Launcher with { AdminApps = entries, PinnedApps = [app.Id] } });
        store.Load();
        Check(store.Current.Launcher.AdminApps.SequenceEqual(entries), "设置读写保留应用 id");
        var transfer = JsonNode.Parse(File.ReadAllText(file))!.AsObject();
        LocalSettingsFields.Apply(transfer, null);
        LocalSettingsFields.Apply(transfer, old);
        Check(transfer.Deserialize(SettingsJson.Default.PaneSettings)!.Launcher.AdminApps.SequenceEqual(entries),
            "导出导入的本机字段处理保留 AdminApps");

        var platform = new ActionPlatform();
        var executor = new FakeExecutor();
        var process = new Process037();
        var windows = new WindowFixture180();
        using var search = new LauncherSearch(store, new Index076([app, packaged, plain]), new FakeFiles(),
            executor, process: process, actionPlatform: platform, appWindows: windows);
        await search.Indexing;
        async Task<LauncherItem> Row(string query, string group) =>
            (await search.SearchAsync(query, default)).Items.Single(i => i.Id == app.Id && i.Group == group);
        async Task Elevated(LauncherItem row)
        {
            int before = process.Requests.Count;
            await search.ExecuteAsync(row, default);
            Check(process.Requests.Count == before + 1 && process.Requests[^1].Elevated &&
                executor.Calls.Count == 0, "提权打开 " + row.Group);
        }

        var first = await Row("desk", LauncherGroups.Applications);
        process.Error = new Win32Exception(1223);
        await search.ExecuteAsync(first, default);
        Check(!(await search.SearchAsync("", default)).Items.Any(i => i.Group == LauncherGroups.Recent)
            && search.SearchMemory.Ranked("desk").Length == 0, "拒绝 UAC 不记最近和搜索学习");
        process.Error = null;
        await Elevated(first);
        Check((await search.SearchAsync("desk", default)).Preferred == app.Id, "提权成功后留在应用组成为首选项");
        await Elevated(await Row("desk", LauncherGroups.Applications));
        await Elevated(await Row("", LauncherGroups.Pinned));
        await Elevated(await Row("", LauncherGroups.Recent));

        int launches = process.Requests.Count;
        await search.PressHotkeyAsync(app);
        windows.Handles = [17];
        await search.PressHotkeyAsync(app);
        windows.Handles = [];
        Check(process.Requests.Count == launches + 1 && process.Requests[^1].Elevated && windows.Activated.SequenceEqual([17]),
            "快捷键只在没有窗口时提权启动");

        var term = (await search.SearchAsync("wt", default)).Items.Single(i=>i.Group==LauncherGroups.Applications);
        Check(term.Id==packaged.Id && term.Title=="终端","命令别名匹配现有本地化应用");
        Check((await search.SearchAsync("WT.EXE",default)).Items.Any(i=>i.Id==term.Id),"带扩展名的命令别名");
        Check(!(await search.GetActionsAsync(term, default)).Contains(LauncherItemAction.RunAsAdmin), "无别名隐藏提权");
        const string alias = @"C:\Fixture\WindowsApps\Terminal_family\wt.exe";
        platform.ExecutionAliases[packaged.Launch] = alias;
        Check((await search.GetActionsAsync(term, default)).Contains(LauncherItemAction.RunAsAdmin), "有别名提供提权");
        await search.ExecuteAsync(term, default);
        Check(process.Requests[^1] is { Elevated: true, FileName: alias }, "商店应用提权使用所属别名");
        await search.ExecuteAsync(ApplicationSource.Item(plain, LauncherGroups.Applications), default);
        Check(executor.Calls.SequenceEqual(["open:plain.exe:False"]), "普通打开");
        store.Save(store.Current with { Launcher = store.Current.Launcher with { AdminApps = [] } });
        await search.ExecuteAsync(term,default);
        Check(executor.Calls.Last()=="open:"+packaged.Launch+":True","wt 普通启动使用包标识");
        var actions=new LauncherActions(platform,executor,process);
        const string stable="{E12CFF52-A866-4C77-9A90-F570A7AA2C6B}";
        const string preview="{86633F1F-6454-40EC-89CE-DA4EBA977EE2}";
        Check(WindowsLauncherActionPlatform.TerminalAppId(stable)==packaged.Launch &&
            WindowsLauncherActionPlatform.TerminalAppId(preview)==WindowsLauncherActionPlatform.TerminalPreviewId,
            "识别正式和预览终端委派");
        foreach(string? value in new[]{null,"无效",Guid.Empty.ToString(),"{B23D10C0-E52E-411E-9D5B-C09FDF709C7D}"})
            Check(WindowsLauncherActionPlatform.TerminalAppId(value)==null,"其他终端选择交给系统");
        platform.DefaultTerminal=packaged.Launch;
        foreach(string name in new[]{"pwsh.exe","powershell.exe","cmd.exe"})
        {
            var shell=new ActionTarget(Path.Combine(@"D:\Shell Programs",name),[]);
            await actions.Run(first,shell,LauncherItemAction.RunAsAdmin,default);
            Check(process.Requests[^1] is {Elevated:true,FileName:alias} wt &&
                wt.Arguments.SequenceEqual(["-w","new","new-tab","-d",@"D:\Shell Programs","--",shell.Path]),
                "提权打开独立终端并保留所选程序与目录");
            var shortcut=shell with{Arguments=["/k","echo","a;b"],RawArguments="/k echo a;b"};
            await actions.Run(first,shortcut,LauncherItemAction.RunAsAdmin,default);
            Check(process.Requests[^1].FileName==shell.Path && process.Requests[^1].RawArguments==shortcut.RawArguments,
                "含参数的快捷方式保留原始命令行");
        }
        var pwsh=new ActionTarget(@"D:\Shell Programs\pwsh.exe",["-WorkingDirectory","~"]){RawArguments="-WorkingDirectory ~"};
        await actions.Run(first,pwsh,LauncherItemAction.RunAsAdmin,default);
        Check(process.Requests[^1].FileName==alias && process.Requests[^1].Arguments.TakeLast(3)
            .SequenceEqual([pwsh.Path,"-WorkingDirectory","~"]),"保留 PowerShell 起始目录参数");
        platform.ExecutionAliases.Clear();
        var fallback=new ActionTarget(@"D:\Shell\pwsh.exe",[]);
        await actions.Run(first,fallback,LauncherItemAction.RunAsAdmin,default);
        Check(process.Requests[^1] is {Elevated:true} direct && direct.FileName==fallback.Path,"终端别名不可用时直接提权");
        int beforeNormal = process.Requests.Count;
        foreach (var row in new[] { first, await Row("desk", LauncherGroups.Applications),
            await Row("", LauncherGroups.Pinned), await Row("", LauncherGroups.Recent) })
        {
            int before = executor.Calls.Count;
            await search.ExecuteAsync(row, default);
            Check(executor.Calls.Count == before + 1 && executor.Calls[^1] == "open:desk.lnk:False" &&
                process.Requests.Count == beforeNormal, "取消设置后普通打开 " + row.Group);
        }
        Console.WriteLine($"PASS 146 assertions={checks};realExecutions=0");
    }
}
