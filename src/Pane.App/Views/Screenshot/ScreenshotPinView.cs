// 贴图（设计负责人，2026-11-27，docs/design.md「截图第一期」「贴图」，原型 prototype/screenshot.html 的 .pin）。
// 无边框置顶小窗，原位出现，内容就是截下来的图（不用玻璃）；系统阴影由宿主给（166）。
// 拖动移动；滚轮缩放 20%～400%，右下角短暂显示比例；双击或 Esc 关；右键菜单；Ctrl+C 复制、Ctrl+S 保存。
// 当前激活那张描主题色 1px，其余描白色半透明。
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Pane.Contracts;
using Pane.Hosting;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Foundation;
using Windows.System;

namespace Pane.Views.Screenshot;

public sealed partial class ScreenshotPinView : UserControl
{
    readonly App app;
    readonly ScreenshotWindow host;
    internal readonly ScreenshotImage Image;
    readonly Border frame;
    readonly Border zoomTag;
    readonly TextBlock zoomText;
    readonly DispatcherTimer zoomTimer = new() { Interval = TimeSpan.FromMilliseconds(800) };
    bool active, menuOpen;
    Point? down;
    double zoom = 1;
    internal double Opacity100 { get; private set; } = 1;

    internal ScreenshotPinView(App app, ScreenshotWindow host, ScreenshotImage image)
    {
        this.app = app;
        this.host = host;
        Image = image;
        IsTabStop = true;
        UseSystemFocusVisuals = false;
        var bitmap = new WriteableBitmap(image.Width, image.Height);
        using (var stream = bitmap.PixelBuffer.AsStream()) stream.Write(image.Pixels);
        bitmap.Invalidate();
        zoomText = new TextBlock { Foreground = new SolidColorBrush(Microsoft.UI.Colors.White), FontSize = 11, LineHeight = 16, FontFamily = (FontFamily)Application.Current.Resources["PaneFontUi"] };
        zoomTag = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(6), Padding = new Thickness(6, 1, 6, 1),
            CornerRadius = new CornerRadius(6), Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0x99, 0, 0, 0)), Child = zoomText, Opacity = 0, IsHitTestVisible = false,
            OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(200) },
        };
        frame = new Border { BorderThickness = new Thickness(1), IsHitTestVisible = false };
        var root = new Grid { Background = new SolidColorBrush(Microsoft.UI.Colors.Black) };
        root.Children.Add(new Image { Source = bitmap, Stretch = Stretch.Fill });
        root.Children.Add(frame);
        root.Children.Add(zoomTag);
        Content = root;
        ProtectedCursor = InputSystemCursor.Create(InputSystemCursorShape.SizeAll);
        UpdateFrame();

        zoomTimer.Tick += (_, _) => { zoomTimer.Stop(); zoomTag.Opacity = 0; };
        host.ActiveChanged += OnActive;
        PointerPressed += OnPressed;
        PointerMoved += OnMoved;
        PointerReleased += (_, _) => down = null;
        PointerWheelChanged += OnWheel;
        DoubleTapped += (_, e) => { e.Handled = true; Close(); };
        RightTapped += (_, e) => { e.Handled = true; ShowMenu(); };
        KeyDown += OnKey;
        Unloaded += (_, _) => { host.ActiveChanged -= OnActive; zoomTimer.Stop(); };
    }

    void OnActive(bool on)
    {
        active = on;
        if (on) Focus(FocusState.Programmatic);
        UpdateFrame();
    }

    /// <summary>右键菜单开着时这张仍算选中（菜单抢走了激活）。</summary>
    internal bool MenuOpen { get => menuOpen; set { menuOpen = value; UpdateFrame(); } }

    void UpdateFrame() => frame.BorderBrush = active || menuOpen
        ? (Brush)Application.Current.Resources["PaneAccentBrush"]
        : new SolidColorBrush(Windows.UI.Color.FromArgb(0x80, 0xFF, 0xFF, 0xFF));

    void OnPressed(object sender, PointerRoutedEventArgs e)
    {
        var p = e.GetCurrentPoint(this);
        if (!p.Properties.IsLeftButtonPressed) return;
        Focus(FocusState.Programmatic);
        down = p.Position;
    }

    // 按下后挪动几个像素才开始拖，这样单击、双击照常能用
    void OnMoved(object sender, PointerRoutedEventArgs e)
    {
        if (down is not { } d) return;
        var p = e.GetCurrentPoint(this);
        if (!p.Properties.IsLeftButtonPressed) { down = null; return; }
        if (Math.Abs(p.Position.X - d.X) < 3 && Math.Abs(p.Position.Y - d.Y) < 3) return;
        down = null;
        host.BeginDrag();
    }

    void OnWheel(object sender, PointerRoutedEventArgs e)
    {
        e.Handled = true;
        int delta = e.GetCurrentPoint(this).Properties.MouseWheelDelta;
        if (delta == 0) return;
        Zoom(Math.Round(zoom * (delta > 0 ? 1.1 : 1 / 1.1), 2));
    }

    internal void Zoom(double value)
    {
        zoom = Math.Clamp(value, 0.2, 4);
        host.Resize(Math.Max(1, (int)Math.Round(Image.Width * zoom)), Math.Max(1, (int)Math.Round(Image.Height * zoom)));
        zoomText.Text = $"{Math.Round(zoom * 100)}%";
        zoomTag.Opacity = 1;
        zoomTimer.Stop();
        zoomTimer.Start();
    }

    internal void ResetSize() => Zoom(1);

    internal void SetOpacity(double value)
    {
        Opacity100 = value;
        host.SetOpacity(value);
    }

    void OnKey(object sender, KeyRoutedEventArgs e)
    {
        bool ctrl = (InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control) & Windows.UI.Core.CoreVirtualKeyStates.Down) != 0;
        switch (e.Key)
        {
            case VirtualKey.Escape: Close(); break;
            case VirtualKey.C when ctrl: Copy(); break;
            case VirtualKey.S when ctrl: Save(); break;
            default: return;
        }
        e.Handled = true;
    }

    void ShowMenu()
    {
        Native.GetCursorPos(out var p);
        app.ShowPinMenu(this, p.X, p.Y);
    }

    internal void Copy() => app.CopyPin(Image);
    internal void Save() => app.SavePin(Image);
    internal void Recognize() => _ = app.RecognizeScreenshot(Image);
    // 在这一轮输入事件处理完后再关（双击、Esc 都在贴图自己的内容岛里派发）
    internal void Close() => DispatcherQueue.TryEnqueue(host.Close);
}
