// 截图第一期（2026-11-27，用户定范围）：界面（截图层上的选区、标注、工具条，贴图）和截图服务之间的接口。
// 归设计负责人定义，工程照着实现（任务 165）。交互见 docs/design.md「截图第一期」，原型 prototype/screenshot.html。
namespace Pane.Contracts;

/// <summary>虚拟桌面上的矩形，物理像素（多显示器时可以是负坐标）。</summary>
public readonly record struct ScreenRect(int X, int Y, int Width, int Height)
{
    public int Right => X + Width;
    public int Bottom => Y + Height;
    public bool Contains(int x, int y) => x >= X && y >= Y && x < Right && y < Bottom;
}

/// <summary>
/// 一张位图：BGRA8，每行 <c>Width * 4</c> 字节、没有填充，不透明（Alpha 都是 255）。物理像素。
/// 冻结的画面、界面合成好（裁剪 + 标注）交回来复制 / 保存的结果都用它。
/// </summary>
public sealed record ScreenshotImage(int Width, int Height, byte[] Pixels);

/// <summary>一块显示器冻结时的画面。Bounds：显示器矩形（虚拟桌面物理坐标）；Scale：这块显示器的缩放比例（1.0 = 100%）。</summary>
public sealed record ScreenshotMonitor(ScreenshotImage Image, ScreenRect Bounds, double Scale, bool Primary);

public enum ScreenshotElementKind { Window, Control }

/// <summary>吸附用的一个矩形：顶层窗口（去掉 DWM 阴影后的可见边框）或窗口里的控件。Name 只用于调试和无障碍朗读，可能为 null。</summary>
public sealed record ScreenshotElement(ScreenRect Bounds, ScreenshotElementKind Kind, string? Name);

/// <summary>
/// 一次冻结：截图层显示期间一直持有，关掉截图层时 Dispose（放掉位图、窗口表和控件缓存）。
/// 画面里照常有屏幕上开着的 Pane 窗口和贴图（166 起不排除捕获），只有发起截图的那个面板会先藏起来。
/// </summary>
public interface IScreenshotFrame : IDisposable
{
    /// <summary>每块显示器一张，顺序同系统枚举显示器的顺序。</summary>
    IReadOnlyList<ScreenshotMonitor> Monitors { get; }

    /// <summary>
    /// 冻结那一刻、物理坐标 (x, y) 下 Z 序最上面的可见顶层窗口；有可见子窗口（HWND）时从内到外排在它前面，顶层窗口在最后。
    /// 只查冻结时记下的窗口表，界面线程调用，鼠标移动时每次都调，要快（1 ms 以内）。点在桌面上时返回空列表。
    /// </summary>
    IReadOnlyList<ScreenshotElement> WindowsAt(int x, int y);

    /// <summary>
    /// 同一点下从内到外的完整一串：最内层控件 … 顶层窗口（最后一个就是 <see cref="WindowsAt"/> 给的窗口）。
    /// 控件用 UI Automation 在后台线程查、带缓存；单次超过 50 ms 或查不到就只给窗口。鼠标移到新位置时取消上一次。
    /// 界面先用 <see cref="WindowsAt"/> 画吸附框，这个返回后再细化到控件；按住 Ctrl 等「只吸窗口」的情况不调它。
    /// </summary>
    Task<IReadOnlyList<ScreenshotElement>> ElementsAtAsync(int x, int y, CancellationToken cancellationToken);
}

/// <summary>谁发起的截图（只用于统计和排查，界面行为一样）。</summary>
public enum ScreenshotSource { Hotkey, Tray, Launcher, SuperPanel, Gesture }

public interface IScreenshotService
{
    /// <summary>
    /// 要截图了：热键、托盘、手势命令由服务触发；启动器、超级面板由界面调 <see cref="Request"/> 触发。
    /// 宿主收到后 <see cref="FreezeAsync"/> → 打开截图层。界面线程触发。截图层已经开着时不再触发。
    /// </summary>
    event EventHandler<ScreenshotSource>? Requested;

    /// <summary>界面发起截图（启动器「截图」、超级面板小工具）。调用方不用自己关面板：宿主先把发起的面板立即藏起来、等合成一帧再冻结（166）。</summary>
    void Request(ScreenshotSource source);

    /// <summary>冻结所有显示器当前画面。单屏 2560×1440 目标 100 ms 以内。失败抛异常（界面提示「截图失败」）。</summary>
    Task<IScreenshotFrame> FreezeAsync(CancellationToken cancellationToken);

    /// <summary>写系统剪贴板（PNG + DIB）。剪贴板历史照常收这一条，来源程序显示「截图」。</summary>
    Task CopyAsync(ScreenshotImage image, CancellationToken cancellationToken);

    /// <summary>
    /// 存 PNG，返回完整路径。文件名「Pane 截图 yyyy-MM-dd HHmmss.png」，重名加「 (2)」「 (3)」…；
    /// <paramref name="folder"/> 为 null 用 <see cref="Pane.Settings.ScreenshotSettings.SaveFolder"/>，那也为 null 就是「图片\Pane 截图」，不存在就建。
    /// </summary>
    Task<string> SaveAsync(ScreenshotImage image, string? folder, CancellationToken cancellationToken);

    /// <summary>存到 Pane 的临时目录（截完直接「识别图片」用），返回路径。临时文件 1 天后清掉。</summary>
    Task<string> SaveTempAsync(ScreenshotImage image, CancellationToken cancellationToken);

    /// <summary>
    /// 设置：热键。宿主启动时和设置变化时调用，立即生效。能力停用时宿主不调、也不注册热键。
    /// </summary>
    void Apply(Pane.Settings.ScreenshotSettings settings);

    /// <summary>最近一次注册热键失败的说明，如「Ctrl+F1 被其他程序占用」；之后注册成功或改了组合就清掉，没问题为 null。设置页显示。</summary>
    string? HotkeyProblem { get; }
    event EventHandler? ProblemChanged;
}
