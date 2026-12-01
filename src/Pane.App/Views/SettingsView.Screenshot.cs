// 设置窗口：截图（设计负责人，2026-11-27，docs/design.md「截图第一期」）。
// 热键（默认 Ctrl+F1，只能是组合键，能改不能清空——不需要就在「能力」页停用截图）、其他入口的说明、「保存」存到哪个文件夹。
using Pane.Contracts;
using Pane.Localization;
using Pane.Hosting;
using Pane.Settings;
using Microsoft.UI.Xaml;

namespace Pane.Views;

public sealed partial class SettingsView
{
    void RenderScreenshot()
    {
        Group(Strings.Settings_Clipboard_Activation, ScreenshotHotkeyRow(),
            Row(Strings.Settings_Screenshot_Entries, Strings.Settings_Screenshot_EntriesDescription));

        var custom = app.Store.Current.Screenshot.SaveFolder;
        var folder = custom ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Pane 截图");   // 不翻译：文件夹名和服务的默认文件夹一致（ScreenshotService）
        var change = Button(Strings.Common_Change, "folder", async () =>
        {
            if (await FolderPicker.PickFolderAsync(SettingsWindow, Directory.Exists(folder) ? folder : null, null) is not { } picked) return;
            SaveScreenshot(s => s with { SaveFolder = picked });
            Render();
        });
        var open = IconButton("folder-open", Strings.Settings_Memo_OpenFolder, () => { try { Directory.CreateDirectory(folder); } catch { } OpenUrl(folder); });
        var controls = new List<FrameworkElement> { change, open };
        if (custom != null) controls.Insert(1, IconButton("undo", Strings.Common_ResetDefaults, () => { SaveScreenshot(s => s with { SaveFolder = null }); Render(); }));
        Group(Strings.Settings_Screenshot_Save, [Row(Strings.Settings_Screenshot_Folder, custom ?? Strings.Settings_Screenshot_DefaultFolder, controls)], Strings.Settings_Screenshot_FolderDescription);
    }

    // 截图热键：设置分区和快捷键总览共用。只支持组合键；默认 Ctrl+F1，改回默认时存 null
    FrameworkElement ScreenshotHotkeyRow(string? title = null)
    {
        var s = app.Store.Current;
        var box = Hotkey(s.Screenshot.EffectiveHotkey, s.Launcher.Hotkey, h => SaveScreenshot(x => x with { Hotkey = h == ScreenshotSettings.DefaultHotkey ? null : h }));
        var problem = app.Screenshot?.HotkeyProblem;
        return problem != null
            ? Row(title ?? Strings.Settings_Hotkey, Strings.Settings_Hotkey_ConflictDescription, Status(false, problem), box)
            : Row(title ?? Strings.Settings_Hotkey, Strings.Settings_Screenshot_HotkeyDescription, box);
    }

    void SaveScreenshot(Func<ScreenshotSettings, ScreenshotSettings> change) =>
        app.Store.Save(app.Store.Current with { Screenshot = change(app.Store.Current.Screenshot) });
}
