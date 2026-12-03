// 长截图与录屏的宿主（设计负责人，2026-12-02，PANE-29，docs/design.md「长截图与录屏」，原型 prototype/screenshot.html）。
// 截图层关掉以后的这一半：长截图面板、录制条、录完的结果卡片（都是玻璃面板，不激活、不抢焦点、不进采集画面），以及录屏的几个入口。
// - 入口：截图工具条「长截图」「录屏」（ScreenshotSession.Capture.cs）；录屏热键（IScreenshotService.RecordRequested）、托盘「录屏」、启动器「录屏」都走 RequestRecord；
// - 面板不放进 panels（托盘、启动器打开时会收起 panels 里的面板），自己管显示和收起；
// - 能力停用、退出时 ForgetCaptureState：长截图取消；录制由服务 Dispose 时保存（任务 177）。
using Pane.Contracts;
using Pane.Hosting;
using Pane.Localization;
using Pane.Settings;
using Pane.Views.Screenshot;
using Windows.Foundation;

namespace Pane;

public sealed partial class App
{
    /// <summary>把玻璃面板排除在截图、录屏和长截图的采集之外（SetWindowDisplayAffinity WDA_EXCLUDEFROMCAPTURE，任务 177 实现；没实现时面板会被录进去）。</summary>
    partial void ExcludeFromCapture(GlassPanel panel);

    /// <summary>设计预览（只在演示模式）：PANE_DESIGN_CAPTURE=1 时假装服务支持长截图、MP4 / GIF 和两路声音，用假数据演示面板。</summary>
    ScreenshotImage? designPoster;
    bool DesignCapture => demo && Environment.GetEnvironmentVariable("PANE_DESIGN_CAPTURE") == "1";

    internal bool CanLongShot => Screenshot is { } s && (s.LongShotSupported || DesignCapture);

    internal RecordSupport RecordSupport => Screenshot is not { } s ? RecordSupport.None
        : DesignCapture ? RecordSupport.Mp4 | RecordSupport.Gif | RecordSupport.SystemAudio | RecordSupport.Microphone : s.RecordSupport;

    internal bool CanRecord => !Hosting.OfflineMode.On && (RecordSupport & (RecordSupport.Mp4 | RecordSupport.Gif)) != 0;

    // ================= 录屏入口 =================

    DateTime recordIntent;

    /// <summary>
    /// 录屏热键 / 托盘 / 启动器：正在录制 = 停止并保存；倒计时中 = 取消；长截图中不做事；截图层开着 = 切到录屏模式；
    /// 否则以录屏模式打开截图层（3 秒内冻结完成的那一次截图层进录屏模式）。
    /// </summary>
    internal void RequestRecord(ScreenshotSource source)
    {
        if (closing || Screenshot is not { } service || !CanRecord) return;
        if (recording is { } r)
        {
            if (r.Progress.Status == RecordingStatus.Countdown) CancelRecording(Strings.Screenshot_RecordCancelled);
            else StopRecording();
            return;
        }
        if (longShot != null) return;
        if (screenshotUi is { } ui) { if (!ui.Finishing) ui.EnterRecordMode(); return; }
        HideRecordResult();
        recordIntent = DateTime.UtcNow;
        service.Request(source);
    }

    /// <summary>截图层刚建好时问一次：是不是录屏入口打开的。</summary>
    internal bool TakeRecordIntent()
    {
        bool on = DateTime.UtcNow - recordIntent < TimeSpan.FromSeconds(3);
        recordIntent = default;
        return on;
    }

    /// <summary>服务的 <see cref="IScreenshotService.RecordRequested"/>（任务 177 在 ScreenshotModule 启停时订阅、退订）。</summary>
    internal void OnRecordRequested(object? sender, EventArgs args) => RequestRecord(ScreenshotSource.Hotkey);

    // ================= 长截图 =================

    ILongShot? longShot;
    GlassPanel? longShotPanel;
    LongShotView? longShotView;
    ScreenRect longShotArea;
    double longShotScale = 1;
    bool longShotBusy;

    internal void StartLongShot(ScreenRect area, nint window)
    {
        if (closing || Screenshot is not { } service || longShot != null || recording != null) return;
        var (_, scale) = MonitorAt(area);
        ILongShot? shot;
        try
        {
            int pw = (int)Math.Round(LongShotView.PreviewWidth * scale), ph = (int)Math.Round(LongShotView.PreviewHeight * scale);
            shot = DesignCapture ? new DesignData.LongShotSample(area, pw, ph) : service.StartLongShot(area, window, pw, ph);
        }
        catch (Exception e) { ReportFailure(Strings.Screenshot_LongShot, e); return; }
        if (shot == null) return;
        longShot = shot;
        longShotArea = area;
        longShotScale = scale;
        longShotBusy = false;
        shot.Changed += OnLongShotChanged;
        shot.FinishRequested += OnLongShotFinish;
        shot.CancelRequested += OnLongShotCancel;
        if (longShotPanel == null)
        {
            var view = longShotView = new LongShotView();
            view.AutoClicked += (_, _) => { if (longShot is { } s && !longShotBusy) { s.AutoScroll = !s.AutoScroll; RefreshLongShot(); } };
            view.CancelClicked += (_, _) => CancelLongShot(true);
            view.SaveClicked += (_, _) => FinishLongShot(save: true);
            view.CopyClicked += (_, _) => FinishLongShot(save: false);
            longShotPanel = FloatingPanel(Strings.Screenshot_LongShot, view);
        }
        longShotView!.Reset();
        RefreshLongShot();
        PlaceFloating(longShotPanel, longShotView.PreferredSize, area, beside: true);
    }

    void OnLongShotChanged(object? sender, LongShotProgress progress) { if (ReferenceEquals(sender, longShot)) RefreshLongShot(); }
    void OnLongShotFinish(object? sender, EventArgs args)
    {
        if (!ReferenceEquals(sender, longShot) || longShot is not { } s) return;
        // 截图热键 = 复制；图太长时 = 保存
        var p = s.Progress;
        FinishLongShot(save: (long)p.Width * p.Height > LongShotLimits.MaxComposePixels);
    }
    void OnLongShotCancel(object? sender, EventArgs args) { if (ReferenceEquals(sender, longShot)) CancelLongShot(true); }

    void RefreshLongShot()
    {
        if (longShot is not { } s || longShotView is not { } view || longShotPanel is not { } panel) return;
        view.Apply(s.Progress, s.AutoScroll, longShotScale);
        if (panel.Shown) PlaceFloating(panel, view.PreferredSize, longShotArea, beside: true);
    }

    async void FinishLongShot(bool save)
    {
        if (longShot is not { } s || longShotBusy) return;
        var p = s.Progress;
        if (!save && (long)p.Width * p.Height > LongShotLimits.MaxComposePixels) return;
        longShotBusy = true;
        s.AutoScroll = false;
        Hosting.GlassPanel.Log($"[LONGSHOT] finish save={save} size={p.Width}x{p.Height} px={(long)p.Width*p.Height}");
        try
        {
            if (save)
            {
                var path = await s.SaveAsync(null, CancellationToken.None);
                Hosting.GlassPanel.Log($"[LONGSHOT] saved {path}");
                EndLongShot();
                ScreenshotNotice(string.Format(Strings.Screenshot_Saved, path));
            }
            else
            {
                var image = await s.ComposeAsync(CancellationToken.None);
                Hosting.GlassPanel.Log($"[LONGSHOT] composed {image.Width}x{image.Height}");
                EndLongShot();
                await Screenshot!.CopyAsync(image, CancellationToken.None);
                Hosting.GlassPanel.Log("[LONGSHOT] copied");
                ScreenshotNotice(string.Format(Strings.Screenshot_LongShotCopied, image.Width, image.Height));
            }
        }
        catch (Exception e)
        {
            EndLongShot();
            ReportFailure(save ? Strings.Common_Save : Strings.Common_Copy, e);
        }
    }

    void CancelLongShot(bool notice)
    {
        if (longShot == null) return;
        EndLongShot();
        if (notice) ScreenshotNotice(Strings.Screenshot_LongShotCancelled);
    }

    void EndLongShot()
    {
        if (longShot is not { } s) return;
        longShot = null;
        s.Changed -= OnLongShotChanged;
        s.FinishRequested -= OnLongShotFinish;
        s.CancelRequested -= OnLongShotCancel;
        s.Dispose();
        if (longShotPanel is { Shown: true } panel) panel.Hide();
        longShotBusy = false;
    }

    // ================= 录制 =================

    IScreenRecording? recording;
    RecordSettings recordingOptions = new();
    GlassPanel? recordBarPanel;
    RecordBarView? recordBarView;
    GlassPanel? recordResultPanel;
    RecordResultView? recordResultView;
    ScreenRect recordingArea;
    bool recordingStopping;
    readonly HashSet<RecordingNote> recordingNotes = [];

    /// <summary>托盘「停止录制」后面的时长；没在录制为 null。</summary>
    string? RecordingTimeText => recording is { } r ? RecordBarView.Time(r.Progress.Elapsed) : null;

    internal void StartRecording(ScreenRect area, nint window)
    {
        if (closing || Screenshot is not { } service || recording != null || longShot != null) return;
        var options = Store.Current.Screenshot.Recording;
        if (options.Format == RecordFormat.Mp4 && !RecordSupport.HasFlag(RecordSupport.Mp4)) options = options with { Format = RecordFormat.Gif };
        IScreenRecording? r;
        try { r = DesignCapture ? new DesignData.RecordingSample(area, options) { Poster = designPoster } : service.StartRecording(new RecordRequest(area, window, options)); }
        catch (Exception e) { ReportFailure(Strings.Screenshot_Record, e); return; }
        if (r == null) return;
        HideRecordResult();
        recording = r;
        recordingOptions = options;
        recordingArea = area;
        recordingStopping = false;
        recordingNotes.Clear();
        r.Changed += OnRecordingChanged;
        r.CancelRequested += OnRecordingCancel;
        if (recordBarPanel == null)
        {
            var view = recordBarView = new RecordBarView();
            view.CancelClicked += (_, _) => CancelRecording(Strings.Screenshot_RecordCancelled);
            view.PauseClicked += (_, _) =>
            {
                if (recording is not { } now || recordingStopping) return;
                if (now.Progress.Status == RecordingStatus.Paused) now.Resume(); else now.Pause();
            };
            view.StopClicked += (_, _) => StopRecording();
            view.DiscardClicked += (_, _) => CancelRecording(Strings.Screenshot_RecordDiscarded);
            view.SizeRequested += (_, size) => { if (recordBarPanel is { Shown: true } p) PlaceFloating(p, size, recordingArea, beside: false); };
            recordBarPanel = FloatingPanel(Strings.Screenshot_Record, view);
        }
        recordBarView!.Apply(r.Progress, options, RecordSupport);
        PlaceFloating(recordBarPanel, recordBarView.PreferredSize, area, beside: false);
    }

    void OnRecordingCancel(object? sender, EventArgs args) { if (ReferenceEquals(sender, recording)) CancelRecording(Strings.Screenshot_RecordCancelled); }

    void OnRecordingChanged(object? sender, RecordingProgress p)
    {
        if (!ReferenceEquals(sender, recording)) return;
        if (!recordingStopping) recordBarView?.Apply(p, recordingOptions, RecordSupport);
        // 按窗口录时窗口挪了：录制条跟着走
        if (p.Area != recordingArea && p.Area.Width > 0)
        {
            recordingArea = p.Area;
            if (recordBarPanel is { Shown: true } panel) PlaceFloating(panel, recordBarView!.PreferredSize, p.Area, beside: false);
        }
        // 一路声音用不了：提示一次，画面照常录
        if (p.Note is RecordingNote.SystemAudioUnavailable or RecordingNote.MicrophoneUnavailable && recordingNotes.Add(p.Note))
            ScreenshotNotice(p.Note == RecordingNote.SystemAudioUnavailable ? Strings.Screenshot_RecordSystemAudioUnavailable : Strings.Screenshot_RecordMicrophoneUnavailable);
        if (p.Status == RecordingStatus.Ending) StopRecording();
    }

    /// <summary>停止并保存（录制条「停止」、录屏热键、托盘「停止录制」、服务要停）。倒计时中 = 取消。</summary>
    internal async void StopRecording()
    {
        if (recording is not { } r || recordingStopping) return;
        if (r.Progress.Status == RecordingStatus.Countdown) { CancelRecording(Strings.Screenshot_RecordCancelled); return; }
        recordingStopping = true;
        var note = r.Progress.Note;
        recordBarView?.Apply(r.Progress with { Status = RecordingStatus.Saving }, recordingOptions, RecordSupport);
        try
        {
            var result = await r.StopAsync(CancellationToken.None);
            if (!ReferenceEquals(recording, r)) { r.Dispose(); return; }
            EndRecording(r);
            var stopped = note switch
            {
                RecordingNote.LimitReached => result.Format == RecordFormat.Gif ? Strings.Screenshot_RecordGifLimit : Strings.Screenshot_RecordMp4Limit,
                RecordingNote.DiskLow => Strings.Screenshot_RecordDiskLow,
                RecordingNote.SourceClosed => Strings.Screenshot_RecordSourceClosed,
                _ => result.Partial ? Strings.Screenshot_RecordInterrupted : null,
            };
            if (stopped != null) ScreenshotNotice(stopped);
            ShowRecordResult(result);
        }
        catch (OperationCanceledException) { if (!ReferenceEquals(recording, r)) { r.Dispose(); return; } EndRecording(r); ScreenshotNotice(Strings.Screenshot_RecordCancelled); }
        catch (Exception e) { if (!ReferenceEquals(recording, r)) { r.Dispose(); return; } EndRecording(r); ReportFailure(Strings.Screenshot_Record, e); }
    }

    /// <summary>取消（倒计时中）/ 放弃（录制中点两次垃圾桶）：不保存。</summary>
    void CancelRecording(string notice)
    {
        if (recording is not { } r || recordingStopping) return;
        EndRecording(r);
        ScreenshotNotice(notice);
    }

    void EndRecording(IScreenRecording r)
    {
        r.Changed -= OnRecordingChanged;
        r.CancelRequested -= OnRecordingCancel;
        // 已保存的：Dispose 只释放资源，不删文件（契约）；没保存的：Dispose = 放弃
        r.Dispose();
        if (ReferenceEquals(recording, r)) recording = null;
        recordingStopping = false;
        if (recordBarPanel is { Shown: true } panel) panel.Hide();
    }

    // ---------------- 结果卡片 ----------------

    void ShowRecordResult(RecordingResult result)
    {
        if (closing) return;
        if (recordResultPanel == null)
        {
            var view = recordResultView = new RecordResultView();
            view.CopyClicked += async (_, _) =>
            {
                if (view.Result is not { } done || Screenshot is not { } service) return;
                HideRecordResult();
                try
                {
                    if (!DesignCapture) await service.CopyFileAsync(done.Path, CancellationToken.None);
                    ScreenshotNotice(Strings.Screenshot_RecordFileCopied);
                }
                catch (Exception e) { ReportFailure(Strings.Common_Copy, e); }
            };
            view.OpenClicked += (_, _) => OpenRecordFile(false);
            view.RevealClicked += (_, _) => OpenRecordFile(true);
            view.CloseRequested += (_, _) => HideRecordResult();
            recordResultPanel = FloatingPanel(Strings.Screenshot_Record, view);
        }
        recordResultView!.Apply(result);
        PlaceFloating(recordResultPanel, recordResultView.PreferredSize, recordingArea, beside: false);
    }

    async void OpenRecordFile(bool reveal)
    {
        if (recordResultView?.Result is not { } done) return;
        HideRecordResult();
        try { await OpenTargets.OpenAsync(new OpenTarget(OpenTargetKind.File, done.Path), reveal, CancellationToken.None); }
        catch (Exception e) { ReportFailure(reveal ? Strings.Clipboard_RevealInExplorer : Strings.Common_Open, e); }
    }

    void HideRecordResult() { if (recordResultPanel is { Shown: true } panel) panel.Hide(); }

    // ================= 收尾 =================

    /// <summary>能力停用、退出：长截图取消（不提示），面板收起；正在录制的由服务 Dispose 保存（任务 177），这里只断开。</summary>
    internal void ForgetCaptureState()
    {
        CancelLongShot(false);
        if (recording is { } r)
        {
            r.Changed -= OnRecordingChanged;
            r.CancelRequested -= OnRecordingCancel;
            recording = null;
        }
        recordingStopping = false;
        if (recordBarPanel is { Shown: true } bar) bar.Hide();
        HideRecordResult();
    }

    // ================= 面板 =================

    /// <summary>长截图面板、录制条、结果卡片：玻璃、贴物理像素点、不激活、点外面不收、Esc 不收，不进采集画面。</summary>
    GlassPanel FloatingPanel(string name, IPanelView view)
    {
        var panel = new GlassPanel(name, (Microsoft.UI.Xaml.UIElement)view, view, Glass)
        {
            Placement = PanelPlacement.Exact,
            HideOnBlur = () => false,
            EscapeHides = false,
            Pinned = () => true,
        };
        WatchFrames(panel);
        panel.Prepare();
        ExcludeFromCapture(panel);
        return panel;
    }

    /// <summary>
    /// 放面板（玻璃外沿，DIP 尺寸）：<paramref name="beside"/> = 区域右侧（放不下放左侧，都放不下放进区域里右上角）；
    /// 否则区域下方居中（放不下放上方，都放不下放进区域底部）。间距 12，离屏幕边至少 8。
    /// </summary>
    void PlaceFloating(GlassPanel panel, Size size, ScreenRect area, bool beside)
    {
        var (work, scale) = MonitorAt(area);
        int w = (int)Math.Round(size.Width * scale), h = (int)Math.Round(size.Height * scale);
        int gap = (int)Math.Round(12 * scale), edge = (int)Math.Round(8 * scale);
        int x, y;
        if (beside)
        {
            x = area.Right + gap;
            y = area.Y;
            if (x + w > work.Right - edge) x = area.X - gap - w;
            if (x < work.Left + edge) { x = area.Right - w - gap; y = area.Y + gap; }
        }
        else
        {
            x = area.X + (area.Width - w) / 2;
            y = area.Bottom + gap;
            if (y + h > work.Bottom - edge) y = area.Y - gap - h;
            if (y < work.Top + edge) y = area.Bottom - h - gap;
        }
        x = Math.Clamp(x, work.Left + edge, Math.Max(work.Left + edge, work.Right - edge - w));
        y = Math.Clamp(y, work.Top + edge, Math.Max(work.Top + edge, work.Bottom - edge - h));
        if (!panel.Shown) panel.Show(true, x, y, activate: false);
        panel.SetBounds(x, y, size.Width, size.Height);
    }

    /// <summary>区域中心所在显示器的工作区（物理像素）和缩放比。</summary>
    static (Native.Rect Work, double Scale) MonitorAt(ScreenRect area)
    {
        var monitor = GlassPanel.MonitorFromPoint(new GlassPanel.Point { X = area.X + area.Width / 2, Y = area.Y + area.Height / 2 }, 2);
        var info = new GlassPanel.MonitorInfo { Size = System.Runtime.InteropServices.Marshal.SizeOf<GlassPanel.MonitorInfo>() };
        var work = GlassPanel.GetMonitorInfoW(monitor, ref info) ? info.Work : new Native.Rect { Left = 0, Top = 0, Right = 1920, Bottom = 1080 };
        double scale = GlassPanel.GetDpiForMonitor(monitor, 0, out uint dpi, out _) == 0 && dpi > 0 ? dpi / 96.0 : 1;
        return (work, scale);
    }
}
