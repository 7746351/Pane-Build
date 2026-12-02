using Pane.Contracts;
using Pane.Services;
using Pane.Services.Launcher;
using Pane.Settings;

static partial class Program
{
    static async Task Launcher173Tests()
    {
        var table = new PinyinTable();
        var root = TestResults.NewDirectory("173-");
        var store = new SettingsStore(root, Defaults());
        var files = new FakeFiles { ReturnRow = true };
        string[] names = ["PyLab","拼音","HappyPy","WXTool","微信","MyWX","Code","Cloud One Dev Editor","Xcode","Alias"];
        var apps = names.Select(name => new IndexedApp("app:"+name,table.Create(name),name,false,null)).ToArray();
        store.Update(s => s with { Launcher = s.Launcher with {
            PinnedApps = ["app:Alias"], AppAliases = [new("app:Alias","Alias",["py","wx","code"])] } });
        using var search = new LauncherSearch(store, new Index076(apps), files, new FakeExecutor(),
            new Environment037(), new Process037(), actionPlatform:new ActionPlatform());
        await search.Indexing;
        Task<LauncherResult> Find(string text) => search.SearchAsync(text, default);
        foreach (var (query,prefix,initials,middle) in new[] {
            ("py","PyLab","拼音","HappyPy"), ("wx","WXTool","微信","MyWX"), ("code","Code","Cloud One Dev Editor","Xcode") })
        {
            var row = (await Find(query)).Items.Single(i => i.Title == middle);
            // 从其他入口使用，不产生本次输入的搜索记忆。
            await search.LaunchAsync(row.Id, default);
            string[] result = (await Find(query)).Items.Where(i => i.Group == LauncherGroups.Applications).Select(i => i.Title).ToArray();
            Check(result.Take(4).SequenceEqual(["Alias",prefix,middle,initials]),"使用次数分档 "+query);
            Check(table.Create(initials).Match(query)!.Score > table.Create(middle).Match(query)!.Score,"原细分顺序 "+query);
            Console.WriteLine($"{query}: Alias > {prefix} > {initials} > {middle} => {string.Join(" > ",result)}");
        }
        search.SearchMemory.Record("py","app:拼音");
        search.SearchMemory.Record("py","app:HappyPy");
        search.SearchMemory.Record("py","app:HappyPy");
        var learned = await Find("py");
        Check(learned.Preferred=="app:HappyPy" && learned.Items.Where(i=>i.Kind==LauncherItemKind.App).Take(2)
            .Select(i=>i.Title).SequenceEqual(["HappyPy","拼音"]) && learned.Items.All(i=>i.Group!="best"),"二比一且首选留在原组");
        search.SearchMemory.Record("1+2","app:Alias");
        Check((await Find("1+2")) is { Preferred:null } calculation &&
            calculation.Items.Any(i=>i.Group==LauncherGroups.Calculation),"算式优先");
        void Mode(LauncherSectionMode mode) => store.Update(s=>s with { Launcher=s.Launcher with {
            Sections=LauncherSectionKeys.All.ToDictionary(id=>id,_=>mode) } });
        Mode(LauncherSectionMode.Hidden);
        files.Calls=0;
        int noteCalls=0;
        search.NoteProvider=()=>{Interlocked.Increment(ref noteCalls);return null;};
        var hidden=await Find("py");
        Check(files.Calls==0 && hidden.FileTotal==0 && hidden.Items.All(i=>i.Group!=LauncherGroups.Files),"隐藏文件零查询");
        Check(hidden.Preferred==null && hidden.Items.All(i=>i.Group!=LauncherGroups.Applications) &&
            !(await Find("rename")).Items.Any(i=>i.Group==LauncherGroups.Commands),"应用和命令都隐藏");
        Check(noteCalls==0 && hidden.Items.All(i=>i.Group!=LauncherGroups.Notes),"隐藏备忘录零查询");
        Check(!(await Find("1+2")).Items.Any(i=>i.Group==LauncherGroups.Calculation),"隐藏算式");
        Check((await Find("https://example.test")).Items.Any(i=>i.Group==LauncherGroups.Direct),"直达照常");
        using var timer = new PowerTimerService(new TimerClock(),_=>Task.CompletedTask);
        search.PowerTimerProvider=()=>timer;
        Check((await Find("30分钟后关机")).Items.Any(i=>i.Group==LauncherGroups.Timer),"定时照常");
        Check((await Find(">dir")).Items.Any(i=>i.Group==LauncherGroups.Terminal),"终端照常");
        Check((await Find("")).Items.Any(i=>i.Group==LauncherGroups.Pinned),"首页照常");
        Mode(LauncherSectionMode.Collapsed);
        var collapsed=await Find("py");
        Check(collapsed.Preferred=="app:HappyPy" && collapsed.FileTotal==234 && files.Calls==1 &&
            collapsed.Items.Any(i=>i.Group==LauncherGroups.Applications),"折叠仍查且保留首选项");
        Console.WriteLine($"PASS 173 launcher assertions={checks}");
    }
}
