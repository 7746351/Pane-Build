using Pane.Localization;
// 托盘菜单（设计负责人，2026-10-30）：右键托盘图标弹出玻璃小菜单，替代 Windows 原生菜单。原型 prototype/tray.html。
// 托盘线程在右键那一刻取鼠标位置，连同命令「tray-menu x,y」交过来；菜单第一次用到时才建，之后复用。
using Pane.Contracts;
using Pane.Hosting;
using Pane.Views;
using Pane.Views.Controls;
namespace Pane;
public sealed partial class App
{
    TrayMenuView? trayView;
    GlassPanel? trayPanel;
    void ShowTrayMenu(string point)
    {
        GlassPanel.Log($"[TRAY] enter point={point}");
        var parts=point.Split(',');
        if(parts.Length!=2||!int.TryParse(parts[0],out var x)||!int.TryParse(parts[1],out var y))return;
        if(trayPanel==null)
        {
            GlassPanel.Log("[TRAY] before new TrayMenuView");
            trayView=new TrayMenuView();trayView.Invoked+=(_,id)=>TrayInvoked(id);
            GlassPanel.Log("[TRAY] after new TrayMenuView, before new GlassPanel");
            trayView.PinGroupToggled+=(_,g)=>{TogglePinGroup(g);trayView.Apply(TrayState());};   /* 贴图分组显隐（PANE-28）：菜单不收起 */
            trayPanel=new GlassPanel(Strings.Tray_Title,trayView,trayView,Glass){Placement=PanelPlacement.Tray};
            GlassPanel.Log("[TRAY] after new GlassPanel");
            WatchFrames(trayPanel);trayPanel.Prepare();panels.Add("tray",trayPanel);
        }
        trayView!.Apply(TrayState());
        foreach(var other in panels.Values)if(other!=trayPanel&&!KeepPinned(other))other.Hide();
        current=trayPanel;
        trayPanel.Show(true,x,y,!demo);
    }
    TrayMenuState TrayState()
    {
        var u=Updates;
        var pause=gestureService!=null?GestureConfig.Settings.PauseHotkey:null;
        return new TrayMenuState(
            u is {State:UpdateState.Ready,Latest:{} r}?r.Version:null,
            HotkeyBox.Names(Store.Current.Launcher.Hotkey).ToList(),
            HotkeyBox.Names(shell?.OriginalClipboardHotkeySuppressed==true?new Settings.Hotkey(Settings.KeyModifiers.Win,86):Store.Current.Clipboard.Hotkey).ToList(),
            Modules.IsActive(ModuleIds.Gestures),gestureService?.IsPaused??false,
            pause is {} k?HotkeyBox.Names(new Settings.Hotkey((Settings.KeyModifiers)(int)k.Modifiers,k.VirtualKey)).ToList():[],
            Modules.IsActive(ModuleIds.Clipboard),Modules.IsActive(ModuleIds.Launcher),
            Modules.IsActive(ModuleIds.Rename)&&!Modules.IsActive(ModuleIds.Launcher)&&!Modules.IsActive(ModuleIds.SuperPanel),   /* 055：按能力列菜单项 */
            Modules.IsActive(ModuleIds.PowerTimer)&&PowerTimer!=null,
            PowerTimer?.Current is {} timer?string.Format(Strings.Tray_TimerStatus,(object?)PowerTimerText.State(timer),(object?)PowerTimerText.Span(timer.At-DateTimeOffset.Now)):null,   /* 058 */
            OfflineMode.On?null:(Screenshot!=null?HotkeyBox.Names(Store.Current.Screenshot.EffectiveHotkey).ToList():null),   /* 截图（165）；离线版没有截图 */
            OfflineMode.On?null:(Screenshot!=null?(Store.Current.Screenshot.DelayHotkey is {} delay?HotkeyBox.Names(delay).ToList():[]):null),   /* 延时截图（PANE-26） */
            Screenshot!=null?new TrayPins(PinCount,PinsHidden,PinGroups,AnyPinPassThrough,CanRestorePins,CanManagePins):null,   /* 贴图段（PANE-28）：离线版保留 */
            OfflineMode.On?null:(Screenshot!=null&&CanRecord?(Store.Current.Screenshot.RecordHotkey is {} record?HotkeyBox.Names(record).ToList():[]):null),   /* 录屏（PANE-29）；离线版没有 */
            RecordingTimeText);
    }
    void TrayInvoked(string id)
    {
        switch(id)
        {
            case "update":Updates?.InstallAndRestart();break;
            case "launcher":Command("show-launcher");break;
            case "screenshot":Screenshot?.Request(ScreenshotSource.Tray);break;
            case "delay-screenshot":Screenshot?.RequestDelayed(ScreenshotSource.Tray);break;   /* PANE-26 */
            case "record":RequestRecord(ScreenshotSource.Tray);break;   /* PANE-29 */
            case "stop-recording":StopRecording();break;
            case "pins-toggle":TogglePins();break;   /* PANE-28 */
            case "pins-through":ReleasePassThrough();break;
            case "pins-restore":RestorePins();break;
            case "pins-close":CloseAllPins();break;
            case "clipboard":Command("show-clipboard");break;
            case "rename":ShowRename([],0);break;
            case "timer":ShowTimer();break;   /* 058 */
            case "timer-cancel":PowerTimer?.Cancel();break;   /* 055：启动器和超级面板都停用时的入口，空窗口里拖文件进来 */
            case "settings":Command("show-settings");break;
            case "pause":Command("pause-gestures");break;
            case "exit":Command("exit");break;
        }
    }
}
