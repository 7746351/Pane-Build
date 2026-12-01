// 一次截图（设计负责人，2026-11-27，docs/design.md「截图第一期」）：每块显示器一张截图层（ScreenshotOverlay），共用这一个会话。
// 选区只在一块屏上（第一期不跨屏）：哪块屏先框选就由它接管键盘和工具条，其余屏整屏压暗；
// 没画标注时可以在选区外或另一块屏重新框选，画了标注以后不再因为误点丢掉。
using Pane.Contracts;
using Pane.Localization;
using Windows.System;

namespace Pane.Views.Screenshot;

sealed class ScreenshotSession
{
    internal readonly App App;
    public readonly IScreenshotFrame Frame;
    public readonly List<ScreenshotOverlay> Overlays = [];

    public ScreenshotOverlay? Owner { get; private set; }
    public ScreenRect? Selection { get; private set; }
    public List<ScreenMark> Marks { get; private set; } = [];
    public ScreenMark? Picked;
    public MarkTool Tool;
    public int Color;
    public int Level = 1;
    public bool MosaicBrush;
    int nextNumber = 1;
    readonly List<(List<ScreenMark> Marks, int Next)> undo = [], redo = [];
    bool finishing;

    /// <summary>选区、标注、工具变了：各块屏重画。</summary>
    public event Action? Changed;
    /// <summary>马赛克的位置或格子变了：选区所在那块屏重算马赛克层。</summary>
    public event Action? MosaicChanged;

    public ScreenshotSession(App app, IScreenshotFrame frame)
    {
        App = app;
        Frame = frame;
        // 每次截图都从「没选工具」开始；颜色、粗细、马赛克方式记着这次运行里上次用的
        (Color, Level, MosaicBrush) = app.LastScreenshotStyle;
    }

    public bool HasMarks => Marks.Count > 0;
    public bool CanUndo => undo.Count > 0;
    public bool CanRedo => redo.Count > 0;
    public bool Finishing => finishing;

    public void Notify() => Changed?.Invoke();
    public void NotifyMosaic() => MosaicChanged?.Invoke();

    // ---------------- 选区 ----------------

    public void SetSelection(ScreenshotOverlay owner, ScreenRect rect)
    {
        if (Owner != owner)
        {
            var old = Owner;
            Owner = owner;
            old?.Refresh();
        }
        Selection = rect;
    }

    /// <summary>退回还没框选的状态（右键、换一块屏重新框选前）。只在没有标注时用。</summary>
    public void ClearSelection()
    {
        Selection = null;
        Owner = null;
        Tool = MarkTool.None;
        Picked = null;
        Notify();
    }

    // ---------------- 撤销 / 重做 ----------------

    static List<ScreenMark> Copy(List<ScreenMark> list) => list.Select(m => m.Clone()).ToList();

    /// <summary>改标注之前记一笔。</summary>
    public void Snapshot()
    {
        undo.Add((Copy(Marks), nextNumber));
        if (undo.Count > 200) undo.RemoveAt(0);
        redo.Clear();
    }

    /// <summary>刚记的一笔没用上（画得太小、文字是空的）：丢掉。</summary>
    public void DropSnapshot() { if (undo.Count > 0) undo.RemoveAt(undo.Count - 1); }

    public void Undo()
    {
        if (undo.Count == 0) return;
        redo.Add((Copy(Marks), nextNumber));
        Restore(undo[^1]);
        undo.RemoveAt(undo.Count - 1);
    }

    public void Redo()
    {
        if (redo.Count == 0) return;
        undo.Add((Copy(Marks), nextNumber));
        Restore(redo[^1]);
        redo.RemoveAt(redo.Count - 1);
    }

    void Restore((List<ScreenMark> Marks, int Next) state)
    {
        Marks = Copy(state.Marks);
        nextNumber = state.Next;
        Picked = null;
        Notify();
        NotifyMosaic();
    }

    public int TakeNumber() => nextNumber++;

    public void Delete(ScreenMark mark)
    {
        Snapshot();
        Marks.Remove(mark);
        if (Picked == mark) Picked = null;
        Notify();
        if (mark.IsMosaic) NotifyMosaic();
    }

    /// <summary>改颜色 / 粗细：有选中的标注就改它（记一笔可撤销），同时记成之后新画的默认值。</summary>
    public void SetStyle(int? color, int? level, bool? brush = null)
    {
        if (color is { } c) Color = c;
        if (level is { } l) Level = l;
        if (brush is { } b) MosaicBrush = b;
        if (Picked is { } p && (color is { } && p.Color != color || level is { } && p.Level != level))
        {
            Snapshot();
            if (color is { } pc) p.Color = pc;
            if (level is { } pl) p.Level = pl;
            if (p.IsMosaic) NotifyMosaic();
        }
        Remember();
        Notify();
    }

    public void SetTool(MarkTool tool)
    {
        Tool = Tool == tool ? MarkTool.None : tool;
        Picked = null;
        Remember();
        Notify();
    }

    void Remember() => App.LastScreenshotStyle = (Color, Level, MosaicBrush);

    /// <summary>界面里显示的颜色：第 4 个「主题蓝」换成当前主题色。</summary>
    public Windows.UI.Color ColorOf(int index)
    {
        uint v = index == MarkStyle.Accent ? App.ScreenshotAccent : MarkStyle.Colors[Math.Clamp(index, 0, MarkStyle.Colors.Length - 1)];
        return Windows.UI.Color.FromArgb((byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v);
    }

    // ---------------- 键盘（有焦点的那块屏转过来） ----------------

    public bool Key(ScreenshotOverlay from, VirtualKey key, bool ctrl, bool shift)
    {
        if (finishing) return true;
        var owner = Owner ?? from;
        switch (key)
        {
            case VirtualKey.Escape:
                if (owner.EditingText) { owner.CommitText(); return true; }
                if (Picked != null) { Picked = null; Notify(); return true; }
                if (Tool != MarkTool.None) { Tool = MarkTool.None; Notify(); return true; }
                Close();
                return true;
            case VirtualKey.Enter:
                if (Selection == null && !from.SelectSnap()) return true;
                Copy();
                return true;
            case VirtualKey.C when ctrl && Selection != null: Copy(); return true;
            case VirtualKey.S when ctrl && Selection != null: Save(); return true;
            case VirtualKey.F3 when Selection != null: Pin(); return true;
            case VirtualKey.Z when ctrl: Undo(); return true;
            case VirtualKey.Y when ctrl: Redo(); return true;
            case VirtualKey.Delete or VirtualKey.Back when Picked != null: Delete(Picked); return true;
            case VirtualKey.C when !ctrl && Selection == null: from.CopyColor(); return true;
            case VirtualKey.Left or VirtualKey.Right or VirtualKey.Up or VirtualKey.Down:
                from.Nudge(key, shift);
                return true;
            case VirtualKey.Control when Selection == null: from.RefreshSnap(); return true;
        }
        if (Selection != null && !ctrl)
        {
            var tool = key switch
            {
                VirtualKey.R => MarkTool.Rect, VirtualKey.E => MarkTool.Ellipse, VirtualKey.A => MarkTool.Arrow, VirtualKey.P => MarkTool.Pen,
                VirtualKey.H => MarkTool.Highlighter, VirtualKey.T => MarkTool.Text, VirtualKey.N => MarkTool.Number, VirtualKey.M => MarkTool.Mosaic,
                _ => MarkTool.None,
            };
            if (tool != MarkTool.None) { SetTool(tool); return true; }
        }
        return false;
    }

    // ---------------- 截完 ----------------

    public void Close()
    {
        if (finishing) return;
        finishing = true;
        App.ScreenshotLater(App.CloseScreenshot);
    }

    public void Copy() => Finish(async image =>
    {
        try { await App.Screenshot!.CopyAsync(image, CancellationToken.None); }
        catch (Exception e) { App.ReportFailure(Strings.Common_Copy, e); }
    });

    public void Save() => Finish(async image =>
    {
        try
        {
            var path = await App.Screenshot!.SaveAsync(image, null, CancellationToken.None);
            App.ScreenshotNotice(string.Format(Strings.Screenshot_Saved, path));
        }
        catch (Exception e) { App.ReportFailure(Strings.Common_Save, e); }
    });

    public void Pin()
    {
        var bounds = Selection;
        Finish(image =>
        {
            if (bounds is { } b) App.PinScreenshot(image, b);
            return Task.CompletedTask;
        });
    }

    public void Recognize() => Finish(image => App.RecognizeScreenshot(image));

    /// <summary>合成（截图层还开着时做，标注要从界面画出来），然后关掉截图层，再复制 / 保存 / 贴图。</summary>
    async void Finish(Func<ScreenshotImage, Task> then)
    {
        if (finishing || Owner is not { } owner || Selection is not { } rect || App.Screenshot == null) return;
        finishing = true;
        ScreenshotImage image;
        try
        {
            if (owner.EditingText) owner.CommitText();
            Picked = null;
            Notify();
            image = await owner.ComposeAsync(rect, Marks);
        }
        catch (Exception e)
        {
            finishing = false;
            App.ReportFailure(Strings.Screenshot_Title, e);
            return;
        }
        App.ScreenshotLater(() =>
        {
            App.CloseScreenshot();
            _ = then(image);
        });
    }
}
