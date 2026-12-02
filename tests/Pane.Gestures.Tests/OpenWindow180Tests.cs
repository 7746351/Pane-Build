using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using Pane.Gestures;

static partial class Program
{
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "此项验证普通桌面运行时的反射反序列化。")]
    [UnconditionalSuppressMessage("AOT", "IL3050", Justification = "反射分支只在未裁剪的测试中执行。")]
    static void OpenWindowTests(string output)
    {
        var fake = new Fake();
        using var executor = new CommandExecutor(fake);
        const string exe = @"C:\Fixture\Program.exe", app = "Fixture!App", link = @"C:\Fixture\Entry.LNK";
        var directory = Directory.CreateDirectory(Path.Combine(output, "folder.exe")).FullName;
        foreach (var (target, resolved, identity, packaged) in new (string, string?, string?, bool)[]
        {
            (exe, null, exe, false), (link, exe, exe, false), ("entry.appref-ms", exe, exe, false),
            (link, null, null, false), (link, @"C:\Fixture\notes.txt", null, false),
            (@"shell:AppsFolder\" + app, null, app, true), ("https://example.test/app.exe", null, null, false),
            ("file:///C:/Fixture/Program.exe", null, null, false), ("notes.txt", null, null, false), (directory, null, null, false)
        })
        foreach (bool enabled in new[] { false, true })
        foreach (bool present in new[] { false, true })
        {
            fake.Clear();
            fake.LinkTarget = resolved;
            fake.HasWindow = present;
            executor.Execute(new OpenCommand(target, enabled), Target);
            var expected = new List<string>();
            if (enabled && (target == link || target == "entry.appref-ms")) expected.Add("resolve:" + target);
            if (enabled && identity != null) expected.Add($"switch:{identity}:{packaged}");
            if (!enabled || identity == null || !present) expected.Add("open:" + target);
            Check(fake.Log.SequenceEqual(expected), "手势程序、快捷方式、网址和文件的打开路径");
        }

        var config = GestureConfigStore.Empty with { Global = [Binding("打开", [GestureDirection.Up], command: new OpenCommand(exe, false))] };
        string path = Path.Combine(output, "legacy-open.json");
        GestureConfigStore.Save(path, config);
        var json = JsonNode.Parse(File.ReadAllText(path))!;
        Check(json["Global"]![0]!["Command"]!.AsObject().Remove("SwitchToWindow"), "移除旧版不存在的开关");
        File.WriteAllText(path, json.ToJsonString());
        Check(GestureConfigStore.Load(path).Global[0].Command is OpenCommand { SwitchToWindow: true }, "源生成读取旧手势默认开启");
        var reflection = new JsonSerializerOptions { TypeInfoResolver = new DefaultJsonTypeInfoResolver() };
        Check(JsonSerializer.Deserialize<GestureConfig>(json, reflection)!.Global[0].Command is OpenCommand { SwitchToWindow: true },
            "反射读取旧手势默认开启");
    }
}
