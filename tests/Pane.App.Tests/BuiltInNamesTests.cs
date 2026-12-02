using System.Globalization;
using System.Text.Json;
using Pane.Localization;
using Pane.Settings;

// 内置 AI 动作和搜索站点的名字存的是简体：没改过名时按界面语言显示，改过的照原样（2026-11-28）
static class BuiltInNamesTests
{
    internal static int Run()
    {
        int checks = 0;
        void Check(bool ok, string name)
        {
            if (!ok) throw new Exception(name);
            checks++;
        }

        var before = Strings.Culture;
        try
        {
            var ai = new AiSettings();
            var engines = new LauncherSettings(new(KeyModifiers.Alt, 32)).SearchEngines;
            Strings.Culture = CultureInfo.GetCultureInfo("zh-Hant");
            Check(ai.Actions.Select(a => a.Label).SequenceEqual(["翻譯", "總結", "潤色", "解釋"]), "traditional action labels");
            Check(engines.Select(e => e.Label).SequenceEqual(["Bing", "Google", "百度", "GitHub", "嗶哩嗶哩"]), "traditional engine labels");

            var summary = ai.Actions.Single(a => a.Id == "summary");
            var bing = engines.Single(e => e.Keyword == "bing");
            Check((summary with { Name = "摘要" }).Label == "摘要", "renamed action kept");
            Check((summary with { Id = "custom-summary" }).Label == "总结", "custom action with built-in name kept");
            Check((bing with { Name = "我的必应" }).Label == "我的必应", "renamed engine kept");
            Check(new SearchEngine("必应", "x", "https://example.com/?q={query}").Label == "必应", "custom keyword kept");

            var actionJson = JsonSerializer.SerializeToElement(summary, SettingsJson.Default.AiActionSettings);
            Check(!actionJson.TryGetProperty("Label", out _) && actionJson.Deserialize(SettingsJson.Default.AiActionSettings)?.Name == "总结", "stored action name unchanged");
            var engineJson = JsonSerializer.SerializeToElement(bing, SettingsJson.Default.SearchEngine);
            Check(!engineJson.TryGetProperty("Label", out _) && engineJson.Deserialize(SettingsJson.Default.SearchEngine)?.Name == "必应", "stored engine name unchanged");

            Strings.Culture = CultureInfo.GetCultureInfo("zh-Hans");
            Check(ai.Actions.All(a => a.Label == a.Name), "simplified action labels equal stored names");
            Check(engines.All(e => e.Label == e.Name), "simplified engine labels equal stored names");
        }
        finally { Strings.Culture = before; }
        return checks;
    }
}
