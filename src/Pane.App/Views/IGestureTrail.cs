using Windows.UI;

namespace Pane.Views;

/// <summary>手势轨迹的两种实现：新系统用 Composition（GestureTrail），Win10 1809 用 GDI 分层窗（GestureTrailGdi）。</summary>
public interface IGestureTrail : IDisposable
{
    /// <summary>淡出时长乘的动效速度（设置里的值）。</summary>
    double MotionSpeed { get; set; }
    bool Settled { get; }
    bool Active { get; }
    void Begin(int x, int y, Color color);
    void Move(int x, int y);
    void End(bool fade = true);
    void Tick();
}
