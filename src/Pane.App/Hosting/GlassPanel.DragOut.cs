using Microsoft.UI.Xaml.Hosting;

namespace Pane.Hosting;

public sealed partial class GlassPanel
{
    const nuint DragOutTimer = 178;
    const nint TransparentStyle = 0x20, LayeredStyle = 0x80000;
    bool dragOut, dragYielded;
    nint inputDragStyles, visualDragStyles;

    void BeginDragOut(object? sender, EventArgs args)
    {
        if (disposing || !Shown || dragOut || skipComp) return;
        dragOut = true;
        // 窗口的 WM_TIMER 在 OLE 模态消息循环中也能分发。
        Native.SetTimer(Input, DragOutTimer, 40, 0);
    }

    void CheckDragOut()
    {
        if (Native.GetCursorPos(out var point)) CheckDragOutAt(point.X, point.Y);
    }

    void CheckDragOutAt(int x, int y)
    {
        if (!dragOut || dragYielded || !Shown) return;
        double left = positionX + 48 * dpi, top = positionY + 48 * dpi;
        if (x >= left && x < left + Width * dpi && y >= top && y < top + Height * dpi) return;
        Native.KillTimer(Input, DragOutTimer);
        dragYielded = true;
        if (animating) { animating = false; StopAnimations(); scale = 1; Layout(positionX, positionY); }
        Fade(opacity, 0);
        opacity = 0;
        // 分层窗配合 WS_EX_TRANSPARENT 才能把跨进程命中测试交给下面的窗口。
        inputDragStyles = AddDragStyles(Input);
        visualDragStyles = AddDragStyles(Visual);
    }

    static nint AddDragStyles(nint window)
    {
        nint style = GetWindowLongPtrW(window, -20);
        nint added = (LayeredStyle | TransparentStyle) & ~style;
        if (added != 0) SetWindowLongPtrW(window, -20, style | added);
        if ((added & LayeredStyle) != 0) Native.SetLayeredWindowAttributes(window, 0, 255, 2);
        return added;
    }

    void EndDragOut(object? sender, bool dropped)
    {
        if (!dragOut) return;
        Native.KillTimer(Input, DragOutTimer);
        if (dragYielded)
        {
            if (inputDragStyles != 0) SetWindowLongPtrW(Input, -20, GetWindowLongPtrW(Input, -20) & ~inputDragStyles);
            if (visualDragStyles != 0) SetWindowLongPtrW(Visual, -20, GetWindowLongPtrW(Visual, -20) & ~visualDragStyles);
            // 已放下时同一消息内紧接 CloseRequested，从透明状态收起，防止闪回。
            opacity = dropped || !Shown ? 0 : 1;
            scene.Root.StopAnimation("Opacity");
            scene.Root.Opacity = opacity;
            var content = ElementCompositionPreview.GetElementVisual(root);
            content.StopAnimation("Opacity");
            content.Opacity = opacity;
            dragYielded = false;
        }
        if (!dropped) Refocus();
        dragOut = false;
    }

    void DetachDragSource()
    {
        if (view is not IPanelDragSource source) return;
        source.DragOutStarted -= BeginDragOut;
        source.DragOutEnded -= EndDragOut;
        EndDragOut(null, true);
    }
}
