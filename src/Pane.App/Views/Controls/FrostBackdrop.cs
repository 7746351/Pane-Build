// 小块磨砂底（设计负责人，2026-12-01，issue 100 启动器序号徽章；照原型 .lx-num 的 backdrop-filter: blur(4px)）。
// 原型里徽章底下的内容被「换成」模糊后的样子：压着的图标边角在徽章里是糊的，不会再有一条锐利的边。
// 面板玻璃本身已经实时模糊壁纸，再模糊一遍看不出差别，真正要处理的只有压着的那块图标（Source）：
//   徽章出现时先把图标渲染成快照（RenderTargetBitmap），再把原图标藏起来；
//   快照里徽章那块按徽章圆角挖空（带抗锯齿）后原样画，挖掉的地方画快照的高斯模糊，按同样的圆角裁（Pane.Effect 的 D2D 高斯模糊，宿主玻璃同款）。
// 图标以外的地方都是透明的，面板玻璃照常透上来，徽章颜色跟着壁纸走。上面的薄白、高光边、数字由用的地方摆。
// 为什么用快照：合成层的实时取样（CompositionVisualSurface）会带上被取元素自己和外层的透明度、平移、裁剪，
// 原图标一藏取样就空了；图标是静态的，快照足够。
// 不用应用内 AcrylicBrush（模糊半径固定 30，小徽章上只剩一片均匀颜色），也不用 BackdropBrush（内容层取不到壁纸，只得到一块固定的灰）。
// 任何一步失败（效果建不出来、快照失败）都不藏原图标，只剩上面的着色层。
using System.Numerics;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace Pane.Views.Controls;

public sealed partial class FrostBackdrop : Grid
{
    public static readonly DependencyProperty SourceProperty =
        DependencyProperty.Register(nameof(Source), typeof(UIElement), typeof(FrostBackdrop), new PropertyMetadata(null, (d, _) => ((FrostBackdrop)d).Sync()));

    /// <summary>被徽章压着的图标（不能包含徽章自己）：徽章出现时换成快照 + 徽章那块的模糊。</summary>
    public UIElement? Source { get => (UIElement?)GetValue(SourceProperty); set => SetValue(SourceProperty, value); }

    /// <summary>模糊的标准差（像素），同原型 blur(4px)。</summary>
    public double BlurAmount { get; set; } = 4;

    const float Pad = 8;   // 模糊四周多留一圈：图标边缘往外晕开的部分也画得出来
    ContainerVisual? root;
    readonly List<IDisposable> layers = [];
    Visual? hidden;          // 藏起来的原图标
    FrameworkElement? host;  // 徽章本身（跟着它的显隐换图 / 还原）
    long hostToken;
    int generation;          // 快照是异步的：徽章中途收起或又显示，旧的结果作废

    public FrostBackdrop()
    {
        IsHitTestVisible = false;
        Loaded += (_, _) => { Watch(); Sync(); };
        Unloaded += (_, _) => { Unwatch(); generation++; Clear(); };
    }

    [DllImport("Pane.Effect.dll")]
    static extern int CreateSaturation(nint source, float amount, int blur, out nint result);

    void Watch()
    {
        if (host != null || Parent is not FrameworkElement parent) return;
        host = parent;
        hostToken = host.RegisterPropertyChangedCallback(VisibilityProperty, (_, _) => Sync());
    }

    void Unwatch()
    {
        if (host is null) return;
        host.UnregisterPropertyChangedCallback(VisibilityProperty, hostToken);
        host = null;
    }

    bool Showing => host is null || host.Visibility == Visibility.Visible;

    async void Sync()
    {
        int mine = ++generation;
        Clear();   // 先还原原图标：快照要拍到它
        if (!IsLoaded || Source is not FrameworkElement icon || !Showing) return;
        try
        {
            // 等这一帧排好版（徽章刚从收起变显示时尺寸还是 0）
            await Task.Delay(1);
            if (mine != generation || icon.ActualWidth <= 0 || ActualWidth <= 0) return;
            var shot = new RenderTargetBitmap();
            await shot.RenderAsync(icon);
            var pixels = await shot.GetPixelsAsync();
            if (mine != generation || shot.PixelWidth == 0) return;
            var at = TransformToVisual(icon).TransformPoint(new Windows.Foundation.Point(0, 0));   // 徽章在图标里的位置
            var whole = pixels.ToArray();
            var holed = (byte[])whole.Clone();
            Hollow(holed, shot.PixelWidth, shot.PixelHeight, shot.PixelWidth / icon.ActualWidth, at.X, at.Y, ActualWidth, ActualHeight, CornerRadius.TopLeft);
            var image = await Load(whole, shot.PixelWidth, shot.PixelHeight);
            var cut = await Load(holed, shot.PixelWidth, shot.PixelHeight);
            if (image is null || cut is null || mine != generation) { image?.Dispose(); cut?.Dispose(); return; }
            Build(icon, at, image, cut);
        }
        catch (Exception)
        {
            if (mine == generation) Clear();   // 拍不下来：原图标照常显示
        }
    }

    static async Task<LoadedImageSurface?> Load(byte[] bgra, int width, int height)
    {
        using var stream = new InMemoryRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, (uint)width, (uint)height, 96, 96, bgra);
        await encoder.FlushAsync();
        stream.Seek(0);
        var image = LoadedImageSurface.StartLoadFromStream(stream);
        var loaded = new TaskCompletionSource<bool>();
        image.LoadCompleted += (_, e) => loaded.TrySetResult(e.Status == LoadedImageSourceLoadStatus.Success);
        if (await loaded.Task) return image;
        image.Dispose();
        return null;
    }

    // 把快照里徽章那块（图标坐标 x,y,w,h、圆角 r，单位 DIP）挖成透明；边缘按覆盖率渐变，和合成层圆角裁切的抗锯齿对得上
    static void Hollow(byte[] bgra, int width, int height, double scale, double x, double y, double w, double h, double r)
    {
        int x0 = Math.Max(0, (int)Math.Floor(x * scale)), x1 = Math.Min(width, (int)Math.Ceiling((x + w) * scale));
        int y0 = Math.Max(0, (int)Math.Floor(y * scale)), y1 = Math.Min(height, (int)Math.Ceiling((y + h) * scale));
        double cx = x + w / 2, cy = y + h / 2, hx = w / 2 - r, hy = h / 2 - r;
        for (int py = y0; py < y1; py++)
            for (int px = x0; px < x1; px++)
            {
                // 圆角矩形的有符号距离（DIP），换成像素后按半个像素过渡
                double dx = Math.Abs((px + 0.5) / scale - cx) - hx, dy = Math.Abs((py + 0.5) / scale - cy) - hy;
                double d = Math.Sqrt(Math.Max(dx, 0) * Math.Max(dx, 0) + Math.Max(dy, 0) * Math.Max(dy, 0)) + Math.Min(Math.Max(dx, dy), 0) - r;
                double keep = Math.Clamp(d * scale + 0.5, 0, 1);
                if (keep >= 1) continue;
                int i = (py * width + px) * 4;
                for (int k = 0; k < 4; k++) bgra[i + k] = (byte)Math.Round(bgra[i + k] * keep);
            }
    }

    void Build(FrameworkElement icon, Windows.Foundation.Point at, LoadedImageSurface image, LoadedImageSurface cut)
    {
        var c = ElementCompositionPreview.GetElementVisual(this).Compositor;
        layers.Add(image); layers.Add(cut);
        var iconSize = new Vector2((float)icon.ActualWidth, (float)icon.ActualHeight);
        var size = new Vector2((float)ActualWidth, (float)ActualHeight);
        var origin = new Vector3(-(float)at.X, -(float)at.Y, 0);   // 图标左上角在徽章里的位置

        T Keep<T>(T value) where T : IDisposable { layers.Add(value); return value; }
        CompositionSurfaceBrush Snapshot(LoadedImageSurface from)
        {
            var b = Keep(c.CreateSurfaceBrush(from));
            b.Stretch = CompositionStretch.Fill;
            return b;
        }

        // 高斯模糊：精灵比图标四周各大 Pad，快照缩回图标那么大放在中间，边缘往外晕开的部分也在
        nint ptr = 0;
        CompositionEffectBrush blurBrush;
        try
        {
            var parameter = new CompositionEffectSourceParameter("Source");
            using (var source = WinRT.MarshalInterface<Windows.Graphics.Effects.IGraphicsEffectSource>.CreateMarshaler(parameter))
                Marshal.ThrowExceptionForHR(CreateSaturation(source.ThisPtr, (float)BlurAmount, 1, out ptr));
            var effect = WinRT.MarshalInterface<Windows.Graphics.Effects.IGraphicsEffect>.FromAbi(ptr);
            using var factory = c.CreateEffectFactory(effect);
            blurBrush = Keep(factory.CreateBrush());
        }
        finally
        {
            if (ptr != 0) Marshal.Release(ptr);
        }
        var padded = iconSize + new Vector2(Pad * 2);
        var inner = Snapshot(image);
        inner.TransformMatrix = Matrix3x2.CreateScale(iconSize / padded) * Matrix3x2.CreateTranslation(Pad, Pad);
        blurBrush.SetSourceParameter("Source", inner);
        var blurred = Keep(c.CreateSpriteVisual());
        blurred.Brush = blurBrush;
        blurred.Size = padded;
        blurred.Offset = origin - new Vector3(Pad, Pad, 0);
        var shape = Keep(c.CreateRoundedRectangleGeometry());   // 按徽章圆角裁，和快照里挖掉的那块严丝合缝
        shape.Offset = new Vector2(Pad + (float)at.X, Pad + (float)at.Y);
        shape.Size = size;
        shape.CornerRadius = new Vector2((float)CornerRadius.TopLeft);
        blurred.Clip = Keep(c.CreateGeometricClip(shape));

        var rest = Keep(c.CreateSpriteVisual());   // 挖掉徽章那块的图标快照
        rest.Brush = Snapshot(cut); rest.Size = iconSize; rest.Offset = origin;
        root = Keep(c.CreateContainerVisual());
        root.Children.InsertAtTop(rest);
        root.Children.InsertAtTop(blurred);
        ElementCompositionPreview.SetElementChildVisual(this, root);
        hidden = ElementCompositionPreview.GetElementVisual(icon);
        hidden.Opacity = 0;
    }

    // 还原原图标、拆掉换上去的东西（徽章收起、卸载、重拍前）
    void Clear()
    {
        if (hidden != null) { hidden.Opacity = 1; hidden = null; }
        if (root != null) { ElementCompositionPreview.SetElementChildVisual(this, null); root = null; }
        for (int i = layers.Count - 1; i >= 0; i--) layers[i].Dispose();
        layers.Clear();
    }
}
