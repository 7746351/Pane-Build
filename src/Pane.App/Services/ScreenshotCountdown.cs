using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;
using Pane.Contracts;
using Pane.Hosting;
using Pane.Settings;

namespace Pane.Services;

internal sealed partial class ScreenshotService
{
    Hotkey? delayKey;
    string? delayHotkeyProblem;
    DispatcherQueueTimer? countdownTimer;
    ScreenRect countdownMonitor;
    ScreenshotSource countdownSource;
    long deadline;
    int remaining;
    bool escapeBound, sessionNotification;
    nint powerNotification;
    internal Func<nint,int,uint,uint,bool> BindShortcut { get; init; } = Native.RegisterHotKey;
    internal Func<nint,int,bool> UnbindShortcut { get; init; } = Native.UnregisterHotKey;
    public event EventHandler<ScreenshotCountdown>? Countdown;

    public string? ProblemOf(ScreenshotHotkey which) => which switch {
        ScreenshotHotkey.Capture => HotkeyProblem, ScreenshotHotkey.Pin => PinHotkeyProblem,
        ScreenshotHotkey.Delay => delayHotkeyProblem,
        >= ScreenshotHotkey.PinsToggle and <= ScreenshotHotkey.Record => managementProblems[(int)which-(int)ScreenshotHotkey.PinsToggle],
        _ => null
    };

    public void RequestDelayed(ScreenshotSource source)
    {
        if (Hosting.OfflineMode.On) return;   // 离线版：没有延时截图
        if (!queue.HasThreadAccess) { queue.TryEnqueue(()=>RequestDelayed(source)); return; }
        if (disposed || Busy || activeLongShot!=null || activeRecording!=null) return;
        if (countdownTimer!=null) { CancelDelayed(); return; }
        Native.GetCursorPos(out var cursor);
        var monitor=GlassPanel.MonitorFromPoint(new GlassPanel.Point { X=cursor.X,Y=cursor.Y },2);
        var info=new GlassPanel.MonitorInfo { Size=Marshal.SizeOf<GlassPanel.MonitorInfo>() };
        if (!GlassPanel.GetMonitorInfoW(monitor,ref info)) return;
        var rect=info.Monitor;
        countdownMonitor=new(rect.Left,rect.Top,rect.Right-rect.Left,rect.Bottom-rect.Top);
        countdownSource=source;
        remaining=settings.EffectiveDelay;
        deadline=Stopwatch.GetTimestamp()+remaining*Stopwatch.Frequency;
        countdownTimer=queue.CreateTimer();
        try
        {
            if (window!=0)
            {
                escapeBound=BindShortcut(window,4,0x4000,0x1b);
                sessionNotification=WTSRegisterSessionNotification(window,0);
                powerNotification=RegisterSuspendResumeNotification(window,0);
            }
            countdownTimer.IsRepeating=false;
            countdownTimer.Tick+=TickCountdown;
            ScheduleTick();
            Countdown?.Invoke(this,new(remaining,countdownMonitor));
        }
        catch { EndCountdown(-1); throw; }
    }
    void ScheduleTick()
    {
        double seconds=(deadline-Stopwatch.GetTimestamp())/(double)Stopwatch.Frequency;
        countdownTimer!.Interval=TimeSpan.FromSeconds(Math.Max(.001,seconds-(remaining-1)));
        countdownTimer.Start();
    }
    void TickCountdown(DispatcherQueueTimer timer,object args)
    {
        if (timer!=countdownTimer) return;
        int next=(int)Math.Ceiling((deadline-Stopwatch.GetTimestamp())/(double)Stopwatch.Frequency);
        if (next<=0) { Request(countdownSource); return; }
        bool changed=next!=remaining;
        remaining=next;
        ScheduleTick();
        if(changed) Countdown?.Invoke(this,new(remaining,countdownMonitor));
    }
    public void CancelDelayed()
    {
        if (!queue.HasThreadAccess) { queue.TryEnqueue(CancelDelayed); return; }
        EndCountdown(-1);
    }
    void EndCountdown(int value)
    {
        if (countdownTimer==null) return;
        countdownTimer.Stop();
        countdownTimer.Tick-=TickCountdown;
        countdownTimer=null;
        if (escapeBound) UnbindShortcut(window,4);
        if (sessionNotification) WTSUnRegisterSessionNotification(window);
        if (powerNotification!=0) UnregisterSuspendResumeNotification(powerNotification);
        escapeBound=sessionNotification=false;
        powerNotification=0;
        if (!disposed) Countdown?.Invoke(this,new(value,countdownMonitor));
        if (value==0) DwmFlush();
    }
    [DllImport("wtsapi32")] static extern bool WTSRegisterSessionNotification(nint hwnd,uint flags);
    [DllImport("wtsapi32")] static extern bool WTSUnRegisterSessionNotification(nint hwnd);
    [DllImport("user32")] static extern nint RegisterSuspendResumeNotification(nint recipient,uint flags);
    [DllImport("user32")] static extern bool UnregisterSuspendResumeNotification(nint handle);
    [DllImport("dwmapi")] static extern int DwmFlush();
}
