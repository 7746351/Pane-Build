using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Animation;
using Pane.Contracts;
using Pane.Hosting;
using Pane.Localization;
using Pane.Settings;
using Windows.Foundation;

namespace Pane.Views.Screenshot;

/// <summary>
/// 录制条（PANE-29）。宿主每次 <see cref="IScreenRecording.Changed"/> 调 <see cref="Apply"/>；按钮只发事件，宿主去做。
/// 「放弃」点两次才发 <see cref="DiscardClicked"/>：第一次变红，3 秒内再点。
/// </summary>
public sealed partial class RecordBarView : UserControl, IPanelView
{
    public const double BarHeight = 44;

    public event EventHandler<Size>? SizeRequested;
    public event EventHandler? CloseRequested;
    public event EventHandler? CancelClicked, PauseClicked, StopClicked, DiscardClicked;
    public UIElement? DragRegion => null;

    readonly Storyboard blink;
    readonly DispatcherTimer disarm = new() { Interval = TimeSpan.FromSeconds(3) };
    bool armed;
    RecordingStatus status = RecordingStatus.Countdown;

    public RecordBarView()
    {
        InitializeComponent();
        // 红点每秒闪一次（亮 0.5 秒、暗 0.5 秒）
        var frames = new DoubleAnimationUsingKeyFrames { RepeatBehavior = RepeatBehavior.Forever, Duration = TimeSpan.FromSeconds(1) };
        frames.KeyFrames.Add(new DiscreteDoubleKeyFrame { KeyTime = TimeSpan.Zero, Value = 1 });
        frames.KeyFrames.Add(new DiscreteDoubleKeyFrame { KeyTime = TimeSpan.FromMilliseconds(500), Value = 0.25 });
        Storyboard.SetTarget(frames, Dot);
        Storyboard.SetTargetProperty(frames, "Opacity");
        blink = new Storyboard();
        blink.Children.Add(frames);
        disarm.Tick += (_, _) => Arm(false);
        ToolTipService.SetToolTip(StopButton, Strings.Screenshot_RecordStopHint);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(StopButton, Strings.Screenshot_RecordStop);
        Arm(false);
    }

    public Size PreferredSize
    {
        get
        {
            Root.Measure(new Size(double.PositiveInfinity, BarHeight));
            return new Size(Math.Ceiling(Root.DesiredSize.Width), BarHeight);
        }
    }

    /// <summary>
    /// 按录制进度刷新。<paramref name="options"/> 是这次录制用的设置（格式、回显、声音）；<paramref name="audio"/> 是服务能录的声音（任务 181 验收前为 None）。
    /// 宽度变了会发 <see cref="SizeRequested"/>（宿主据此重新居中）。
    /// </summary>
    public void Apply(RecordingProgress p, RecordSettings options, RecordSupport audio)
    {
        var before = PreferredSize.Width;
        status = p.Status;
        bool countdown = p.Status == RecordingStatus.Countdown;
        bool saving = p.Status is RecordingStatus.Ending or RecordingStatus.Saving or RecordingStatus.Saved;
        CountdownPanel.Visibility = countdown ? Visibility.Visible : Visibility.Collapsed;
        SavingPanel.Visibility = saving ? Visibility.Visible : Visibility.Collapsed;
        RunPanel.Visibility = !countdown && !saving ? Visibility.Visible : Visibility.Collapsed;
        if (countdown) CountdownText.Text = p.Countdown.ToString();
        if (!countdown && !saving)
        {
            bool paused = p.Status == RecordingStatus.Paused;
            bool gif = options.Format == RecordFormat.Gif;
            Dot.Visibility = paused ? Visibility.Collapsed : Visibility.Visible;
            PausedIcon.Visibility = paused ? Visibility.Visible : Visibility.Collapsed;
            if (paused) blink.Stop(); else blink.Begin();
            var time = Time(p.Elapsed) + (gif ? " / " + Time(RecordLimits.MaxGif) : "");
            TimeText.Text = paused ? string.Format(Strings.Screenshot_RecordPaused, time) : time;
            SizeText.Text = $"{p.Bytes / 1048576.0:0.0} MB";
            bool sys = !gif && options.SystemAudio && audio.HasFlag(RecordSupport.SystemAudio);
            bool mic = !gif && options.Microphone && audio.HasFlag(RecordSupport.Microphone);
            InputIcon.Visibility = options.ShowInput ? Visibility.Visible : Visibility.Collapsed;
            SystemAudioIcon.Visibility = sys ? Visibility.Visible : Visibility.Collapsed;
            MicrophoneIcon.Visibility = mic ? Visibility.Visible : Visibility.Collapsed;
            Indicators.Visibility = options.ShowInput || sys || mic ? Visibility.Visible : Visibility.Collapsed;
            PauseIcon.Glyph = paused ? "play" : "pause";
            var pauseTip = paused ? Strings.Screenshot_RecordResume : Strings.Screenshot_RecordPause;
            ToolTipService.SetToolTip(PauseButton, pauseTip);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(PauseButton, pauseTip);
        }
        else blink.Stop();
        if (Math.Abs(PreferredSize.Width - before) > 0.5) SizeRequested?.Invoke(this, PreferredSize);
    }

    /// <summary>时长：不到 1 小时写 mm:ss，否则 h:mm:ss。</summary>
    public static string Time(TimeSpan t) => t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{(int)t.TotalMinutes:00}:{t.Seconds:00}";

    void Arm(bool on)
    {
        armed = on;
        disarm.Stop();
        if (on) disarm.Start();
        DiscardArmed.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        // 变红时图标写死白色（不随按钮悬停换色），平时跟按钮的前景色
        if (on) DiscardIcon.Foreground = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.White);
        else DiscardIcon.ClearValue(Control.ForegroundProperty);
        var tip = on ? Strings.Screenshot_RecordDiscardConfirm : Strings.Screenshot_RecordDiscard;
        ToolTipService.SetToolTip(DiscardButton, tip);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(DiscardButton, tip);
    }

    void OnCancel(object sender, RoutedEventArgs e) => CancelClicked?.Invoke(this, EventArgs.Empty);
    void OnPause(object sender, RoutedEventArgs e) => PauseClicked?.Invoke(this, EventArgs.Empty);
    void OnStop(object sender, RoutedEventArgs e) => StopClicked?.Invoke(this, EventArgs.Empty);

    void OnDiscard(object sender, RoutedEventArgs e)
    {
        if (status is not (RecordingStatus.Recording or RecordingStatus.Paused)) return;
        if (!armed) { Arm(true); return; }
        Arm(false);
        DiscardClicked?.Invoke(this, EventArgs.Empty);
    }

    public void OnShowing(PanelShowContext context) => Arm(false);
    public void OnShown() { }
    public void OnHidden() { blink.Stop(); Arm(false); }
    internal void RequestClose() => CloseRequested?.Invoke(this, EventArgs.Empty);
}
