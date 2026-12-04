using System.Runtime.InteropServices;
using Pane.Hosting;
using Pane.Localization;
using Windows.UI;

namespace Pane.Views;

/// <summary>
/// Win10 1809（build &lt; 18362）没有可用的 Windows.UI.Composition 桌面互操作：用 GDI 分层窗口画手势轨迹。
/// 每块显示器一张全屏透明分层窗（鼠标穿透 + 不激活 + 置顶），32bpp DIB 直接光栅化折线，
/// UpdateLayeredWindow 把整层贴上去；松开后按 MotionSpeed 在 260ms 内淡出。
/// 外观与 Composition 版一致：主题色 6px 线 + 外发光，中间 1.6px 白色高光芯，笔头是带发光的白点。
/// </summary>
public sealed unsafe class GestureTrailGdi : IGestureTrail
{
    sealed class Surface
    {
        public nint Window, Dc, Bitmap, Old;
        public byte* Bits;
        public int Width, Height, Left, Top;
    }

    readonly Native.Proc proc = Native.DefWindowProcW;
    readonly string className = "PaneTrailGdi" + Guid.NewGuid().ToString("N");
    readonly List<Surface> surfaces = [];
    (int X, int Y) previous;
    float accentR, accentG, accentB;
    bool drawing, visible;
    long fadeStart, fadeEnd;
    int fadeMilliseconds;

    public GestureTrailGdi()
    {
        var wc = new Native.WndClass
        {
            size = (uint)Marshal.SizeOf<Native.WndClass>(), proc = proc, name = className,
            instance = Native.GetModuleHandleW(null),
        };
        Native.RegisterClassExW(ref wc);
        GlassPanel.Log("[TRAIL] GDI ctor OK");
    }

    public double MotionSpeed { get; set; } = 1;
    public bool Settled => fadeEnd == 0;
    public bool Active => drawing || visible || fadeEnd != 0;

    public void Begin(int x, int y, Color color)
    {
        GlassPanel.Log($"[TRAIL] GDI Begin({x},{y}) surfaces={surfaces.Count}");
        EnsureSurfaces();
        accentR = color.R; accentG = color.G; accentB = color.B;
        previous = (x, y);
        drawing = true; visible = false; fadeEnd = 0;
        foreach (var s in surfaces)
        {
            Native.ShowWindow(s.Window, 0);
            ClearBits(s);
        }
    }

    public void Move(int x, int y)
    {
        if (!drawing) return;
        int dx = x - previous.X, dy = y - previous.Y;
        // 高回报率鼠标一次只挪一两个像素，太近的点不加线段
        if (dx * dx + dy * dy < 4) return;
        if (!visible) Show();
        foreach (var s in surfaces)
        {
            StampSegment(s, previous.X, previous.Y, x, y);
            Present(s, 255);
        }
        previous = (x, y);
    }

    public void End(bool fade = true)
    {
        if (!drawing) return;
        drawing = false;
        if (!visible || !fade) { Clear(); return; }
        // 白色笔头只在松手时点一次，移动过程中不再逐点盖章（否则轨迹上会留下一串白点）
        foreach (var s in surfaces) { StampHead(s, previous.X, previous.Y); Present(s, 255); }
        fadeStart = Environment.TickCount64;
        fadeMilliseconds = Math.Max(1, (int)(260 * MotionSpeed));
        fadeEnd = fadeStart + fadeMilliseconds + 16;
    }

    public void Tick()
    {
        if (fadeEnd == 0) return;
        long now = Environment.TickCount64;
        if (now >= fadeEnd) { Clear(); return; }
        double progress = (now - fadeStart) / (double)fadeMilliseconds;
        int alpha = (int)Math.Round(255 * Math.Max(0, 1 - progress));
        foreach (var s in surfaces) Present(s, alpha);
    }

    void Clear()
    {
        fadeEnd = 0;
        visible = false;
        foreach (var s in surfaces)
        {
            Native.ShowWindow(s.Window, 0);
            ClearBits(s);
        }
    }

    void Show()
    {
        visible = true;
        foreach (var s in surfaces)
        {
            Native.ShowWindow(s.Window, 4);
            Native.SetWindowPos(s.Window, -1, 0, 0, 0, 0, 0x13);
        }
    }

    // 显示器布局变了（插拔、改分辨率）才重建
    void EnsureSurfaces()
    {
        var monitors = new List<Native.Rect>();
        MonitorProc callback = (nint monitor, nint dc, ref Native.Rect bounds, nint data) => { monitors.Add(bounds); return true; };
        EnumDisplayMonitors(0, 0, callback, 0);
        GC.KeepAlive(callback);
        if (monitors.Count == surfaces.Count && monitors.Zip(surfaces).All(p =>
                p.First.Left == p.Second.Left && p.First.Top == p.Second.Top &&
                p.First.Right - p.First.Left == p.Second.Width && p.First.Bottom - p.First.Top == p.Second.Height)) return;
        DisposeSurfaces();
        foreach (var bounds in monitors) surfaces.Add(CreateSurface(bounds));
    }

    Surface CreateSurface(Native.Rect bounds)
    {
        int w = bounds.Right - bounds.Left, h = bounds.Bottom - bounds.Top;
        // WS_EX_LAYERED | TRANSPARENT | TOOLWINDOW | NOACTIVATE | TOPMOST；WS_POPUP
        nint hwnd = Native.CreateWindowExW(0x080800A8, className, Strings.Gestures_TrailTitle, 0x80000000,
            bounds.Left, bounds.Top, w, h, 0, 0, Native.GetModuleHandleW(null), 0);
        if (hwnd == 0) throw new System.ComponentModel.Win32Exception();
        var info = new BitmapInfo
        {
            Header = new BitmapInfoHeader
            {
                Size = (uint)Marshal.SizeOf<BitmapInfoHeader>(), Width = w, Height = -h,
                Planes = 1, BitCount = 32,
            },
        };
        nint bitmap = CreateDIBSection(0, ref info, 0, out nint bits, 0, 0);
        if (bitmap == 0 || bits == 0) { Native.DestroyWindow(hwnd); throw new System.ComponentModel.Win32Exception(); }
        nint dc = CreateCompatibleDC(0);
        nint old = SelectObject(dc, bitmap);
        var surface = new Surface
        {
            Window = hwnd, Dc = dc, Bitmap = bitmap, Old = old, Bits = (byte*)bits,
            Width = w, Height = h, Left = bounds.Left, Top = bounds.Top,
        };
        ClearBits(surface);
        Present(surface, 0);
        GlassPanel.Log($"[TRAIL] GDI surface hwnd={hwnd} bounds=({bounds.Left},{bounds.Top},{w}x{h})");
        return surface;
    }

    void DisposeSurfaces()
    {
        foreach (var s in surfaces)
        {
            Native.ShowWindow(s.Window, 0);
            if (s.Dc != 0)
            {
                SelectObject(s.Dc, s.Old);
                DeleteDC(s.Dc);
            }
            if (s.Bitmap != 0) DeleteObject(s.Bitmap);
            Native.DestroyWindow(s.Window);
        }
        surfaces.Clear();
        visible = false;
    }

    void ClearBits(Surface s) => new Span<byte>(s.Bits, s.Width * s.Height * 4).Clear();

    // 把整层贴到屏幕；alpha 是整层不透明度（淡出用）
    void Present(Surface s, int alpha)
    {
        var size = new PixelSize { CX = s.Width, CY = s.Height };
        var dst = new PixelPoint { X = s.Left, Y = s.Top };
        var src = new PixelPoint();
        var blend = new BlendFunction { BlendOp = 0, SourceConstantAlpha = (byte)Math.Clamp(alpha, 0, 255), AlphaFormat = 1 };
        UpdateLayeredWindow(s.Window, 0, ref dst, ref size, s.Dc, ref src, 0, ref blend, 2);
    }

    void StampSegment(Surface s, int x0, int y0, int x1, int y1)
    {
        float ax = x0 - s.Left, ay = y0 - s.Top, bx = x1 - s.Left, by = y1 - s.Top;
        Layer(s, ax, ay, bx, by, 9f, accentR, accentG, accentB, 0.35f);   // 外发光
        Layer(s, ax, ay, bx, by, 3f, accentR, accentG, accentB, 1f);      // 主题色 6px 线
        Layer(s, ax, ay, bx, by, 0.8f, 255, 255, 255, 0.75f);            // 1.6px 白色高光芯
    }

    void StampHead(Surface s, int x, int y)
    {
        float px = x - s.Left, py = y - s.Top;
        Layer(s, px, py, px, py, 9f, accentR, accentG, accentB, 0.5f);   // 笔头发光
        Layer(s, px, py, px, py, 4.5f, 255, 255, 255, 1f);               // 白点
    }

    // 把一条带圆头的线（或一个点）以覆盖度抗锯齿合成到预乘 BGRA 缓冲上
    void Layer(Surface s, float x0, float y0, float x1, float y1, float radius, float r, float g, float b, float alpha)
    {
        int xa = Math.Max(0, (int)MathF.Floor(MathF.Min(x0, x1) - radius - 1));
        int xb = Math.Min(s.Width - 1, (int)MathF.Ceiling(MathF.Max(x0, x1) + radius + 1));
        int ya = Math.Max(0, (int)MathF.Floor(MathF.Min(y0, y1) - radius - 1));
        int yb = Math.Min(s.Height - 1, (int)MathF.Ceiling(MathF.Max(y0, y1) + radius + 1));
        if (xa > xb || ya > yb) return;
        float dx = x1 - x0, dy = y1 - y0, len2 = dx * dx + dy * dy;
        float limit = radius + 0.5f;
        for (int y = ya; y <= yb; y++)
        {
            float py = y + 0.5f;
            byte* row = s.Bits + (y * s.Width) * 4;
            for (int x = xa; x <= xb; x++)
            {
                float px = x + 0.5f;
                float t = len2 > 0 ? Math.Clamp(((px - x0) * dx + (py - y0) * dy) / len2, 0f, 1f) : 0f;
                float qx = x0 + t * dx - px, qy = y0 + t * dy - py;
                float coverage = limit - MathF.Sqrt(qx * qx + qy * qy);
                if (coverage <= 0) continue;
                if (coverage > 1) coverage = 1;
                float sa = alpha * coverage;
                byte* p = row + x * 4;
                p[0] = Max(b, sa, p[0]);
                p[1] = Max(g, sa, p[1]);
                p[2] = Max(r, sa, p[2]);
                p[3] = Max(255, sa, p[3]);
            }
        }
    }

    // 取最大值而不是 source-over 叠加：相邻线段在接头处会重复覆盖，叠加透明度会让每个采样点变成亮点；
    // 同一条轨迹颜色固定，取最大值可以保证接头处和不重叠处一样。
    static byte Max(float source, float sa, byte destination) =>
        (byte)MathF.Min(255f, MathF.Max(destination, source * sa));

    public void Dispose()
    {
        DisposeSurfaces();
        Native.UnregisterClassW(className, Native.GetModuleHandleW(null));
    }

    delegate bool MonitorProc(nint monitor, nint dc, ref Native.Rect rect, nint data);
    [DllImport("user32.dll")] static extern bool EnumDisplayMonitors(nint dc, nint clip, MonitorProc callback, nint data);

    [StructLayout(LayoutKind.Sequential)]
    struct BitmapInfoHeader
    {
        public uint Size;
        public int Width, Height;
        public ushort Planes, BitCount;
        public uint Compression, SizeImage;
        public int XPelsPerMeter, YPelsPerMeter;
        public uint ClrUsed, ClrImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct BitmapInfo { public BitmapInfoHeader Header; public uint Colors; }

    [StructLayout(LayoutKind.Sequential)]
    struct PixelPoint { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    struct PixelSize { public int CX, CY; }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    struct BlendFunction { public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat; }

    [DllImport("gdi32.dll")] static extern nint CreateDIBSection(nint dc, ref BitmapInfo info, uint usage, out nint bits, nint section, uint offset);
    [DllImport("gdi32.dll")] static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32.dll")] static extern nint SelectObject(nint dc, nint obj);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(nint dc);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(nint obj);
    [DllImport("user32.dll", SetLastError = true)] static extern bool UpdateLayeredWindow(nint hwnd, nint dstDc, ref PixelPoint dst, ref PixelSize size, nint srcDc, ref PixelPoint src, uint colorKey, ref BlendFunction blend, uint flags);
}
