// 设置窗口：启动器 →「搜索结果板块」（设计负责人，2026-12-01，PANE-23，issue 101，docs/design.md「启动器结果板块」，原型 prototype/settings.html#launcher）。
// 每个板块一行：显示 / 折叠 / 隐藏（算式只有显示 / 隐藏）。顺序就是启动器里的顺序，不能调。
// 「系统设置」的隐藏仍写 SearchSystemSettings（原来那个开关并到这里），其余写 LauncherSettings.Sections，只存和默认不同的。
// 未输入时的「最近使用」「已固定」不在这里：照旧由「呼出」组的「未输入时显示」管。
using Pane.Localization;
using Pane.Settings;
using Microsoft.UI.Xaml;

namespace Pane.Views;

public sealed partial class SettingsView
{
    void RenderLauncherSections(LauncherSettings l)
    {
        (string Key, string Glyph, string Title, string Sub)[] boards =
        [
            (LauncherSectionKeys.Calculation, "equal", Strings.Launcher_Group_Calculation, Strings.Settings_Launcher_SectionCalcDescription),
            (LauncherSectionKeys.Applications, "app", Strings.Launcher_Group_Applications, Strings.Settings_Launcher_SectionAppsDescription),
            (LauncherSectionKeys.Settings, "gear", Strings.Settings_Launcher_SectionSettings, Strings.Settings_Launcher_SectionSettingsDescription),
            (LauncherSectionKeys.Actions, "blocks", Strings.Settings_Launcher_ActionRow, Strings.Settings_Launcher_SectionActionsDescription),
            (LauncherSectionKeys.Files, "folder", Strings.Launcher_Group_Files, Strings.Settings_Launcher_SectionFilesDescription),
            (LauncherSectionKeys.Notes, "note", Strings.Memo_Title, Strings.Settings_Launcher_SectionNotesDescription),
        ];
        var rows = new List<FrameworkElement>();
        foreach (var (key, glyph, title, sub) in boards)
        {
            if (key == LauncherSectionKeys.Notes && !ModuleGate.On(Contracts.ModuleIds.Memo)) continue;   // 备忘录停用时没有这一组
            (string, string)[] options = key == LauncherSectionKeys.Calculation
                ? [("Shown", Strings.Settings_Launcher_SectionShown), ("Hidden", Strings.Settings_Launcher_SectionHidden)]
                : [("Shown", Strings.Settings_Launcher_SectionShown), ("Collapsed", Strings.Settings_Launcher_SectionCollapsed), ("Hidden", Strings.Settings_Launcher_SectionHidden)];
            var mode = l.SectionMode(key);
            var seg = Seg(options, mode.ToString(), v => SaveLauncher(x => SetSection(x, key, Enum.Parse<LauncherSectionMode>(v))));
            seg.MinWidth = options.Length > 2 ? 200 : 140;
            rows.Add(ListRow(glyph, title, sub, false, seg));
        }
        Group(Strings.Settings_Launcher_Sections, rows.ToArray(), Strings.Settings_Launcher_SectionsDescription);
    }

    static LauncherSettings SetSection(LauncherSettings l, string key, LauncherSectionMode mode)
    {
        var map = new Dictionary<string, LauncherSectionMode>(l.Sections);
        if (key == LauncherSectionKeys.Settings)
        {
            // 系统设置：隐藏 = 不搜索系统设置（原来的开关），字典里不写 Hidden
            map.Remove(key);
            if (mode == LauncherSectionMode.Collapsed) map[key] = mode;
            return l with { SearchSystemSettings = mode != LauncherSectionMode.Hidden, Sections = map };
        }
        if (mode == LauncherSectionMode.Shown) map.Remove(key); else map[key] = mode;
        return l with { Sections = map };
    }
}
