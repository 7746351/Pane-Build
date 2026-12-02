using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;
using Pane.Contracts;
using Pane.Hosting;
using Pane.Localization;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Foundation;

namespace Pane.Views.Screenshot;

/// <summary>
/// 长截图面板（PANE-29）。宿主（App.ScreenshotCapture.cs）每次 <see cref="ILongShot.Changed"/> 调 <see cref="Apply"/>；按钮只发事件，宿主去做。
/// </summary>
public sealed partial class LongShotView : UserControl, IPanelView
{
    /// <summary>预览区内框（DIP）：宿主按它乘缩放比向服务要预览图。</summary>
    public const double PreviewWidth = 198, PreviewHeight = 278;

    public event EventHandler<Size>? SizeRequested;
    public event EventHandler? CloseRequested;
    public event EventHandler? AutoClicked, CancelClicked, SaveClicked, CopyClicked;
    public UIElement? DragRegion => null;

    ScreenshotImage? shown;
    Storyboard? flash;

    public LongShotView()
    {
        InitializeComponent();
        ToolTipService.SetToolTip(CancelButton, Strings.Screenshot_LongShotCancelHint);
        ToolTipService.SetToolTip(SaveButton, Strings.Common_Save);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(CancelButton, Strings.Common_Cancel);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(SaveButton, Strings.Common_Save);
        // 顶上淡出：预览底色 → 透明（预览比预览区高时才出）
        var fill = FillProto.Background is SolidColorBrush b ? b.Color : Microsoft.UI.Colors.Transparent;
        var fade = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
        fade.GradientStops.Add(new GradientStop { Color = fill, Offset = 0 });
        fade.GradientStops.Add(new GradientStop { Color = Windows.UI.Color.FromArgb(0, fill.R, fill.G, fill.B), Offset = 1 });
        Fade.Fill = fade;
    }

    public Size PreferredSize
    {
        get
        {
            Root.Measure(new Size(220, double.PositiveInfinity));
            return new Size(220, Math.Ceiling(Root.DesiredSize.Height));
        }
    }

    /// <summary>按服务的进度刷新。<paramref name="scale"/> 是面板所在屏的缩放比（预览图是物理像素）。</summary>
    public void Apply(LongShotProgress p, bool autoScroll, double scale)
    {
        if (scale <= 0) scale = 1;
        SizeText.Text = $"{p.Width} × {p.Height}";

        // 预览：同一个对象说明没变，不重建位图
        if (p.Preview is { } image && !ReferenceEquals(image, shown))
        {
            shown = image;
            var bitmap = new WriteableBitmap(image.Width, image.Height);
            using (var stream = bitmap.PixelBuffer.AsStream()) stream.Write(image.Pixels);
            bitmap.Invalidate();
            PreviewImage.Source = bitmap;
            PreviewImage.Width = image.Width / scale;
            PreviewImage.Height = image.Height / scale;
        }
        double shownHeight = shown is { } s ? s.Height / scale : 0;
        Fade.Visibility = (double)p.Height / Math.Max(1, p.Width) * PreviewWidth > PreviewHeight ? Visibility.Visible : Visibility.Collapsed;

        // 拼缝：预览右边缘 8 × 2 的主题色刻度（预览贴底，纵坐标从预览图顶上算）
        Seams.Children.Clear();
        double top = PreviewHeight - shownHeight;
        foreach (int y in p.Seams)
        {
            var tick = new Rectangle { Width = 8, Height = 2, RadiusX = 1, RadiusY = 1, Fill = (Brush)Application.Current.Resources["PaneAccentBrush"] };
            Canvas.SetLeft(tick, PreviewWidth - 8);
            Canvas.SetTop(tick, top + y / scale - 1);
            Seams.Children.Add(tick);
        }

        // 新写入的那一截：主题色 18% 闪一下（0.6 秒淡出）
        if (p.Appended > 0) Blink(Math.Min(PreviewHeight, p.Appended / scale));

        // 状态一行
        var (glyph, text, warn) = Status(p.Status);
        StatusIcon.Glyph = glyph;
        StatusText.Text = text;
        var color = warn ? WarnProto.Foreground : NormalProto.Foreground;
        StatusText.Foreground = color;
        StatusIcon.Foreground = warn ? color : p.Status is LongShotStatus.Stitching or LongShotStatus.AutoScrolling or LongShotStatus.Bottom
            ? (Brush)Application.Current.Resources["PaneAccentBrush"] : color;

        // 自动滚动：自动中 = 停止；暂停了 = 继续；到上限、停止采集、没法替它滚 = 不可用
        bool running = autoScroll && p.Status == LongShotStatus.AutoScrolling;
        AutoIcon.Glyph = running ? "pause" : "auto-scroll";
        AutoIcon.Foreground = running ? (Brush)Application.Current.Resources["PaneAccentBrush"] : NormalProto.Foreground;
        AutoText.Text = running ? Strings.Screenshot_LongShotAutoStop : p.Status == LongShotStatus.AutoPaused ? Strings.Screenshot_LongShotAutoResume : Strings.Screenshot_LongShotAuto;
        bool autoOk = p.Status is not (LongShotStatus.Limit or LongShotStatus.SourceLost or LongShotStatus.AutoBlocked);
        AutoButton.IsEnabled = autoOk;
        AutoButton.Opacity = autoOk ? 1 : 0.35;

        // 复制：超过能放进剪贴板的大小时不可用，只能保存
        bool big = (long)p.Width * p.Height > LongShotLimits.MaxComposePixels;
        CopyButton.IsEnabled = !big;
        CopyButton.Opacity = big ? 0.35 : 1;
        ToolTipService.SetToolTip(CopyButton, big ? Strings.Screenshot_LongShotTooBig : Strings.Common_Copy);
    }

    static (string Glyph, string Text, bool Warn) Status(LongShotStatus status) => status switch
    {
        LongShotStatus.Stitching => ("check", Strings.Screenshot_LongShotStitching, false),
        LongShotStatus.AutoScrolling => ("auto-scroll", Strings.Screenshot_LongShotAutoScrolling, false),
        LongShotStatus.AutoPaused => ("pause", Strings.Screenshot_LongShotAutoPaused, false),
        LongShotStatus.Mismatch => ("warn", Strings.Screenshot_LongShotMismatch, true),
        LongShotStatus.TooFast => ("warn", Strings.Screenshot_LongShotTooFast, true),
        LongShotStatus.Bottom => ("check", Strings.Screenshot_LongShotBottom, false),
        LongShotStatus.Limit => ("warn", Strings.Screenshot_LongShotLimit, true),
        LongShotStatus.SourceLost => ("warn", Strings.Screenshot_LongShotSourceLost, true),
        LongShotStatus.AutoBlocked => ("warn", Strings.Screenshot_LongShotAutoBlocked, true),
        _ => ("longshot", Strings.Screenshot_LongShotReady, false),
    };

    void Blink(double height)
    {
        flash?.Stop();
        Flash.Height = height;
        var fade = new DoubleAnimation { From = 0.18, To = 0, Duration = TimeSpan.FromMilliseconds(600), EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
        Storyboard.SetTarget(fade, Flash);
        Storyboard.SetTargetProperty(fade, "Opacity");
        flash = new Storyboard();
        flash.Children.Add(fade);
        flash.Begin();
    }

    /// <summary>换了一次长截图：清掉上一次的预览。</summary>
    public void Reset()
    {
        shown = null;
        PreviewImage.Source = null;
        Seams.Children.Clear();
        flash?.Stop();
        Flash.Opacity = 0;
    }

    void OnAuto(object sender, RoutedEventArgs e) => AutoClicked?.Invoke(this, EventArgs.Empty);
    void OnCancel(object sender, RoutedEventArgs e) => CancelClicked?.Invoke(this, EventArgs.Empty);
    void OnSave(object sender, RoutedEventArgs e) => SaveClicked?.Invoke(this, EventArgs.Empty);
    void OnCopy(object sender, RoutedEventArgs e) => CopyClicked?.Invoke(this, EventArgs.Empty);

    public void OnShowing(PanelShowContext context) { }
    public void OnShown() { }
    public void OnHidden() { }
    internal void RequestSize() => SizeRequested?.Invoke(this, PreferredSize);
    internal void RequestClose() => CloseRequested?.Invoke(this, EventArgs.Empty);
}
