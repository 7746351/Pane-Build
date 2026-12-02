// 设置窗口：截图（设计负责人，2026-11-27，docs/design.md「截图第一期」）。
// 热键（默认 Ctrl+F1，只能是组合键，能改不能清空——不需要就在「能力」页停用截图）、贴图热键（PANE-24，默认不设）、其他入口的说明、「保存」存到哪个文件夹。
// 2026-12-02（PANE-26 / 27 / 28，docs/design.md「截图二期」「贴图进阶」）：延时截图热键和倒计时、自动识别二维码、颜色格式和自定义模板、
// 水印文字和铺满、贴图管理三个热键（默认都不设）。
// 2026-12-02（PANE-29，docs/design.md「长截图与录屏」）：「长截图与录屏」分组（服务支持才出；声音两行等任务 181 验收、服务报告能录才出），「保存」组加录屏文件夹。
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
        var shot = app.Store.Current.Screenshot;
        Group(Strings.Settings_Clipboard_Activation, ScreenshotHotkeyRow(), DelayHotkeyRow(),
            Row(Strings.Settings_Screenshot_Delay, Strings.Settings_Screenshot_DelayDescription,
                Seg(ScreenshotSettings.DelayChoices.Select(n => (n.ToString(System.Globalization.CultureInfo.InvariantCulture), string.Format(Strings.Settings_Screenshot_Seconds, n))).ToArray(),
                    shot.EffectiveDelay.ToString(System.Globalization.CultureInfo.InvariantCulture), v => SaveScreenshot(x => x with { DelaySeconds = int.Parse(v, System.Globalization.CultureInfo.InvariantCulture) }))),
            Row(Strings.Settings_Screenshot_Entries, Strings.Settings_Screenshot_EntriesDescription));

        // 识别与取色：二维码、颜色格式（放大镜、C 复制、色卡贴图共用）
        var formats = new (string, string)[] { ("Hex", "HEX"), ("Rgb", "RGB"), ("Hsl", "HSL"), ("Oklab", "Oklab"), ("Custom", Strings.Screenshot_FormatCustom) };
        var rows = new List<FrameworkElement>
        {
            Row(Strings.Settings_Screenshot_DetectQr, Strings.Settings_Screenshot_DetectQrDescription, Switch(shot.DetectQr, v => SaveScreenshot(x => x with { DetectQr = v }))),
            Row(Strings.Settings_Screenshot_ColorFormat, Strings.Settings_Screenshot_ColorFormatDescription,
                Seg(formats, shot.ColorFormat.ToString(), v => { SaveScreenshot(x => x with { ColorFormat = Enum.Parse<ColorFormat>(v) }); Later(0); })),
        };
        if (shot.ColorFormat == ColorFormat.Custom)
        {
            var template = shot.ColorTemplate ?? "";
            var problem = template.Length > 0 ? app.Screenshot?.CheckColorTemplate(template) : null;
            var field = ScreenshotField("rgb({r} {g} {b})", 240, template, ScreenshotSettings.MaxTemplateLength, v => SaveScreenshot(x => x with { ColorTemplate = v.Length == 0 ? null : v }));
            rows.Add(problem != null
                ? Row(Strings.Settings_Screenshot_Template, Strings.Settings_Screenshot_TemplateDescription, Status(false, problem), field)
                : Row(Strings.Settings_Screenshot_Template, Strings.Settings_Screenshot_TemplateDescription, field));
        }
        Group(Strings.Settings_Screenshot_Recognize, rows.ToArray());

        // 美化：工具条「美化」里开关，这里只填水印文字和铺满方式
        var look = shot.Look;
        Group(Strings.Settings_Screenshot_Beautify,
            Row(Strings.Settings_Screenshot_WatermarkText, Strings.Settings_Screenshot_WatermarkTextDescription,
                ScreenshotField(Strings.Settings_Screenshot_WatermarkPlaceholder, 220, look.WatermarkText ?? "", ScreenshotBeautify.MaxWatermarkLength,
                    v => SaveScreenshot(x => x with { Beautify = x.Look with { WatermarkText = v.Length == 0 ? null : v } }))),
            Row(Strings.Settings_Screenshot_WatermarkTiled, Strings.Settings_Screenshot_WatermarkTiledDescription,
                Switch(look.WatermarkTiled, v => SaveScreenshot(x => x with { Beautify = x.Look with { WatermarkTiled = v } }))));

        // 贴图：贴图热键 + 集中管理的三个热键（默认都不设）
        Group(Strings.Screenshot_Pin, PinHotkeyRow(), PinsToggleHotkeyRow(), PinRestoreHotkeyRow(), PinPassThroughHotkeyRow());

        RenderCapture(shot);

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
        var saveRows = new List<FrameworkElement> { Row(Strings.Settings_Screenshot_Folder, custom ?? Strings.Settings_Screenshot_DefaultFolder, controls) };
        if (app.CanRecord) saveRows.Add(RecordFolderRow());
        Group(Strings.Settings_Screenshot_Save, saveRows.ToArray(), Strings.Settings_Screenshot_FolderDescription);
    }

    // ---------------- 长截图与录屏（PANE-29） ----------------

    void RenderCapture(ScreenshotSettings shot)
    {
        var rows = new List<FrameworkElement>();
        if (app.CanRecord)
        {
            var r = shot.Recording;
            var support = app.RecordSupport;
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            rows.Add(RecordHotkeyRow());
            rows.Add(Row(Strings.Settings_Screenshot_RecordFormat, support.HasFlag(RecordSupport.Mp4) ? Strings.Settings_Screenshot_RecordFormatDescription : Strings.Screenshot_RecordNoMp4,
                Seg(support.HasFlag(RecordSupport.Mp4) ? [("Mp4", "MP4"), ("Gif", "GIF")] : [("Gif", "GIF")], support.HasFlag(RecordSupport.Mp4) ? r.Format.ToString() : "Gif",
                    v => { SaveRecord(x => x with { Format = Enum.Parse<RecordFormat>(v) }); Later(0); })));
            if (support.HasFlag(RecordSupport.Mp4))
                rows.Add(Row(Strings.Settings_Screenshot_Fps, Strings.Settings_Screenshot_FpsDescription,
                    Seg(RecordSettings.FpsChoices.Select(n => (n.ToString(inv), string.Format(Strings.Settings_Screenshot_FpsValue, n))).ToArray(), r.EffectiveFps.ToString(inv),
                        v => SaveRecord(x => x with { Fps = int.Parse(v, inv) }))));
            rows.Add(Row(Strings.Settings_Screenshot_GifQuality, Strings.Settings_Screenshot_GifQualityDescription,
                Seg([("Clear", Strings.Settings_Screenshot_GifClear), ("Standard", Strings.Settings_Screenshot_GifStandard), ("Small", Strings.Settings_Screenshot_GifSmall)], r.Gif.ToString(),
                    v => SaveRecord(x => x with { Gif = Enum.Parse<GifQuality>(v) }))));
            rows.Add(Row(Strings.Settings_Screenshot_RecordCountdown, Strings.Settings_Screenshot_RecordCountdownDescription,
                Seg(RecordSettings.CountdownChoices.Select(n => (n.ToString(inv), n == 0 ? Strings.Settings_Screenshot_NoCountdown : string.Format(Strings.Settings_Screenshot_Seconds, n))).ToArray(),
                    r.EffectiveCountdown.ToString(inv), v => SaveRecord(x => x with { Countdown = int.Parse(v, inv) }))));
            rows.Add(Row(Strings.Settings_Screenshot_RecordCursor, Strings.Settings_Screenshot_RecordCursorDescription, Switch(r.Cursor, v => SaveRecord(x => x with { Cursor = v }))));
            rows.Add(Row(Strings.Settings_Screenshot_ShowInput, Strings.Settings_Screenshot_ShowInputDescription, Switch(r.ShowInput, v => SaveRecord(x => x with { ShowInput = v }))));
            // 声音（任务 181）：服务报告能录才出，只对 MP4 生效
            if (support.HasFlag(RecordSupport.SystemAudio))
                rows.Add(Row(Strings.Settings_Screenshot_SystemAudio, Strings.Settings_Screenshot_AudioDescription, Switch(r.SystemAudio, v => SaveRecord(x => x with { SystemAudio = v }))));
            if (support.HasFlag(RecordSupport.Microphone))
                rows.Add(Row(Strings.Settings_Screenshot_Microphone, Strings.Settings_Screenshot_AudioDescription, Switch(r.Microphone, v => SaveRecord(x => x with { Microphone = v }))));
        }
        if (app.CanLongShot)
            rows.Add(Row(Strings.Settings_Screenshot_LongShotTrim, Strings.Settings_Screenshot_LongShotTrimDescription, Switch(shot.LongShotTrim, v => SaveScreenshot(x => x with { LongShotTrim = v }))));
        if (rows.Count > 0) Group(Strings.Settings_Screenshot_Capture, rows.ToArray());
    }

    // 录屏热键（PANE-29）：默认不设，点「设置」先填 Ctrl+Alt+F1；录制中再按一次停止并保存
    FrameworkElement RecordHotkeyRow(string? title = null) => OptionalHotkeyRow(title ?? Strings.Settings_Screenshot_RecordHotkey,
        Strings.Settings_Screenshot_RecordHotkeyUnset, Strings.Settings_Screenshot_RecordHotkeyDescription, ScreenshotHotkey.Record,
        new(KeyModifiers.Ctrl | KeyModifiers.Alt, 0x70), s => s.RecordHotkey, (s, h) => s with { RecordHotkey = h });

    // 录屏保存到：默认「视频\Pane 录屏」，同截图文件夹那一行
    FrameworkElement RecordFolderRow()
    {
        var custom = app.Store.Current.Screenshot.Recording.Folder;
        var folder = custom ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "Pane 录屏");   // 不翻译：文件夹名和服务的默认文件夹一致（任务 177）
        var change = Button(Strings.Common_Change, "folder", async () =>
        {
            if (await FolderPicker.PickFolderAsync(SettingsWindow, Directory.Exists(folder) ? folder : null, null) is not { } picked) return;
            SaveRecord(r => r with { Folder = picked });
            Render();
        });
        var open = IconButton("folder-open", Strings.Settings_Memo_OpenFolder, () => { try { Directory.CreateDirectory(folder); } catch { } OpenUrl(folder); });
        var controls = new List<FrameworkElement> { change, open };
        if (custom != null) controls.Insert(1, IconButton("undo", Strings.Common_ResetDefaults, () => { SaveRecord(r => r with { Folder = null }); Render(); }));
        return Row(Strings.Settings_Screenshot_RecordFolder, custom ?? Strings.Settings_Screenshot_DefaultRecordFolder, controls);
    }

    void SaveRecord(Func<RecordSettings, RecordSettings> change) => SaveScreenshot(s => s with { Record = change(s.Recording) });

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

    // 贴图热键（PANE-24，issue 103）：把剪贴板里的图片贴到屏幕；截图时按它 = 工具条「贴图」。默认不设，点「设置」先填 Ctrl+F2（和截图 Ctrl+F1 挨着），能改能清除
    FrameworkElement PinHotkeyRow(string? title = null)
    {
        var s = app.Store.Current;
        var label = title ?? Strings.Settings_Screenshot_PinHotkey;
        if (s.Screenshot.PinHotkey is not { } pin)
            return Row(label, Strings.Settings_Screenshot_PinHotkeyUnset, Button(Strings.Common_Settings, "plus", () => { SaveScreenshot(x => x with { PinHotkey = DefaultPinHotkey }); Render(); }));
        var box = Hotkey(pin, s.Screenshot.EffectiveHotkey, h => SaveScreenshot(x => x with { PinHotkey = h }));
        var clear = IconButton("close", Strings.Common_ClearValue, () => { SaveScreenshot(x => x with { PinHotkey = null }); Render(); });
        var problem = app.Screenshot?.PinHotkeyProblem;
        return problem != null
            ? Row(label, Strings.Settings_Hotkey_ConflictDescription, Status(false, problem), box, clear)
            : Row(label, Strings.Settings_Screenshot_PinHotkeyDescription, box, clear);
    }
    static readonly Settings.Hotkey DefaultPinHotkey = new(KeyModifiers.Ctrl, 0x71);   // VK_F2

    // 延时截图热键（PANE-26）：默认不设，点「设置」先填 Ctrl+Shift+F1；倒计时中再按一次取消
    FrameworkElement DelayHotkeyRow(string? title = null) => OptionalHotkeyRow(title ?? Strings.Settings_Screenshot_DelayHotkey,
        Strings.Settings_Screenshot_DelayHotkeyUnset, Strings.Settings_Screenshot_DelayHotkeyDescription, ScreenshotHotkey.Delay,
        new(KeyModifiers.Ctrl | KeyModifiers.Shift, 0x70), s => s.DelayHotkey, (s, h) => s with { DelayHotkey = h });

    // 贴图管理（PANE-28）：隐藏 / 显示全部 Ctrl+Shift+F2、恢复关闭的贴图 Ctrl+F3、取消贴图穿透 Ctrl+Shift+F3，默认都不设
    FrameworkElement PinsToggleHotkeyRow(string? title = null) => OptionalHotkeyRow(title ?? Strings.Settings_Screenshot_PinsToggleHotkey,
        Strings.Settings_Screenshot_PinsUnset, Strings.Settings_Screenshot_PinsToggleDescription, ScreenshotHotkey.PinsToggle,
        new(KeyModifiers.Ctrl | KeyModifiers.Shift, 0x71), s => s.PinsToggleHotkey, (s, h) => s with { PinsToggleHotkey = h });

    FrameworkElement PinRestoreHotkeyRow(string? title = null) => OptionalHotkeyRow(title ?? Strings.Screenshot_RestorePins,
        Strings.Settings_Screenshot_PinsUnset, Strings.Settings_Screenshot_PinRestoreDescription, ScreenshotHotkey.PinRestore,
        new(KeyModifiers.Ctrl, 0x72), s => s.PinRestoreHotkey, (s, h) => s with { PinRestoreHotkey = h });

    FrameworkElement PinPassThroughHotkeyRow(string? title = null) => OptionalHotkeyRow(title ?? Strings.Settings_Screenshot_PinPassThroughHotkey,
        Strings.Settings_Screenshot_PinsUnset, Strings.Settings_Screenshot_PinPassThroughDescription, ScreenshotHotkey.PinPassThroughOff,
        new(KeyModifiers.Ctrl | KeyModifiers.Shift, 0x72), s => s.PinPassThroughHotkey, (s, h) => s with { PinPassThroughHotkey = h });

    /// <summary>默认不设的截图类热键：没设时一个「设置」按钮（先填 <paramref name="fallback"/>），设了以后能改能清除，注册失败时显示原因。</summary>
    FrameworkElement OptionalHotkeyRow(string label, string unset, string description, ScreenshotHotkey which, Settings.Hotkey fallback,
        Func<ScreenshotSettings, Settings.Hotkey?> get, Func<ScreenshotSettings, Settings.Hotkey?, ScreenshotSettings> set)
    {
        var s = app.Store.Current.Screenshot;
        if (get(s) is not { } value)
            return Row(label, unset, Button(Strings.Common_Settings, "plus", () => { SaveScreenshot(x => set(x, fallback)); Render(); }));
        var box = Hotkey(value, s.EffectiveHotkey, h => SaveScreenshot(x => set(x, h)));
        var clear = IconButton("close", Strings.Common_ClearValue, () => { SaveScreenshot(x => set(x, null)); Render(); });
        var problem = app.Screenshot?.ProblemOf(which);
        return problem != null
            ? Row(label, Strings.Settings_Hotkey_ConflictDescription, Status(false, problem), box, clear)
            : Row(label, description, box, clear);
    }

    /// <summary>截图设置的输入框：离开或回车时保存（去掉首尾空格），限长。</summary>
    Microsoft.UI.Xaml.Controls.Border ScreenshotField(string placeholder, double width, string value, int max, Action<string> save)
    {
        var box = Field(placeholder, width);
        box.Text = value;
        box.MaxLength = max;
        void Commit() { var v = box.Text.Trim(); if (v == value) return; value = v; save(v); Later(0); }
        box.LostFocus += (_, _) => Commit();
        box.KeyDown += (_, e) => { if (e.Key == Windows.System.VirtualKey.Enter) { Commit(); e.Handled = true; } };
        return Wrap(box);
    }

    void SaveScreenshot(Func<ScreenshotSettings, ScreenshotSettings> change) =>
        app.Store.Save(app.Store.Current with { Screenshot = change(app.Store.Current.Screenshot) });
}
