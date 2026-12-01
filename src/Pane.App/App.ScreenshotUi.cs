// 截图界面的接线（设计负责人，2026-11-27，docs/design.md「截图第一期」）：每块屏建截图层、贴图和贴图右键菜单、
// 截完的提示、识别图片、复制颜色。宿主（冻结、建窗、关窗）在 App.Screenshot.cs，归工程。
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Pane.Contracts;
using Pane.Hosting;
using Pane.Localization;
using Pane.Views;
using Pane.Views.Screenshot;

namespace Pane;

public sealed partial class App
{
    ScreenshotSession? screenshotUi;
    PinMenuView? pinMenuView;
    GlassPanel? pinMenuPanel;

    /// <summary>这次运行里上次用的标注颜色、粗细、马赛克方式（不写进设置）。</summary>
    internal (int Color, int Level, bool MosaicBrush) LastScreenshotStyle = (0, 1, false);

    /// <summary>当前主题色（标注颜色里的「主题蓝」）。</summary>
    internal uint ScreenshotAccent
    {
        get
        {
            var c = Resources["PaneAccentBrush"] is SolidColorBrush b ? b.Color : Windows.UI.Color.FromArgb(255, 0x58, 0x74, 0xC9);
            return 0xFF000000u | (uint)c.R << 16 | (uint)c.G << 8 | c.B;
        }
    }

    UIElement CreateScreenshotOverlay(IScreenshotFrame frame, ScreenshotMonitor monitor)
    {
        if (screenshotUi?.Frame != frame) screenshotUi = new ScreenshotSession(this, frame);
        var session = screenshotUi;
        var view = new ScreenshotOverlay(session, monitor, Glass.Dark);
        session.Overlays.Add(view);
        view.Unloaded += (_, _) =>
        {
            session.Overlays.Remove(view);
            if (session.Overlays.Count == 0 && screenshotUi == session) screenshotUi = null;
        };
        if (designScreenshot != null) view.Loaded += (_, _) => DesignScreenshotLoaded(session);
        return view;
    }

    /// <summary>在当前这一轮输入事件处理完以后再做（关截图层会销毁正在派发事件的内容岛）。</summary>
    internal void ScreenshotLater(Action action) => queue.TryEnqueue(() => { if (!closing) action(); });

    internal void ScreenshotNotice(string text) => queue.TryEnqueue(() => { if (!closing) gestures?.Hint(new(GestureHintKind.Notice, [], CommandName: text)); });

    internal async void CopyScreenshotColor(string hex)
    {
        try
        {
            await secondaryActions!.CopyAsync(hex, CancellationToken.None);
            ScreenshotNotice(string.Format(Strings.Screenshot_ColorCopied, hex));
        }
        catch (Exception e) { ReportFailure(Strings.Common_Copy, e); }
    }

    internal void PinScreenshot(ScreenshotImage image, ScreenRect bounds)
    {
        try { OpenScreenshotPin(bounds with { Width = image.Width, Height = image.Height }, host => lastPin = new ScreenshotPinView(this, host, image)); }
        catch (Exception e) { ReportFailure(Strings.Screenshot_Pin, e); }
    }

    /// <summary>识别图片：存成临时 PNG 后打开 162 的识别图片窗口，来源「来自截图」。</summary>
    internal async Task RecognizeScreenshot(ScreenshotImage image)
    {
        if (Screenshot is not { } service || !AllowModule(ModuleIds.Ai)) return;
        try
        {
            var path = await service.SaveTempAsync(image, CancellationToken.None);
            Present(SecondaryId.Image, Strings.Image_Title, () => new ChatView(Ai, secondaryActions!, Store) { ImageMode = true },
                v => ((ChatView)v).OpenImage(path, image.Width, image.Height, Strings.Screenshot_FromScreenshot, null));
        }
        catch (Exception e) { ReportFailure(Strings.Image_Title, e); }
    }

    internal async void CopyPin(ScreenshotImage image)
    {
        if (Screenshot is not { } service) return;
        try { await service.CopyAsync(image, CancellationToken.None); }
        catch (Exception e) { ReportFailure(Strings.Common_Copy, e); }
    }

    internal async void SavePin(ScreenshotImage image)
    {
        if (Screenshot is not { } service) return;
        try { ScreenshotNotice(string.Format(Strings.Screenshot_Saved, await service.SaveAsync(image, null, CancellationToken.None))); }
        catch (Exception e) { ReportFailure(Strings.Common_Save, e); }
    }

    internal void ShowPinMenu(ScreenshotPinView pin, int x, int y)
    {
        if (closing) return;
        if (pinMenuPanel == null)
        {
            pinMenuView = new PinMenuView();
            pinMenuPanel = new GlassPanel(Strings.Screenshot_Pin, pinMenuView, pinMenuView, Glass) { Placement = PanelPlacement.Tray };
            WatchFrames(pinMenuPanel);
            pinMenuPanel.Prepare();
            panels.Add("pin-menu", pinMenuPanel);
        }
        if (pinMenuView!.Target is { } old && old != pin) old.MenuOpen = false;
        pin.MenuOpen = true;
        pinMenuView.Apply(pin, Modules is not { } m || m.IsActive(ModuleIds.Ai));
        foreach (var other in panels.Values) if (other != pinMenuPanel && !KeepPinned(other)) other.Hide();
        current = pinMenuPanel;
        pinMenuPanel.Show(true, x, y, !demo);
    }
}
