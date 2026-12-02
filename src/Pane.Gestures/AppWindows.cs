using System.Runtime.InteropServices;

namespace Pane.Gestures;

// 应用快捷键、启动器和手势共用任务栏窗口的查找和轮换规则。
public class AppWindows(string? logRoot = null)
{
    delegate void Found(nint window);
    [DllImport("Pane.Native.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern void PaneFindAppWindows(string identity, int packaged, Found found);
    [DllImport("user32.dll")] static extern bool IsIconic(nint window);
    [DllImport("user32.dll")] static extern nint SendMessageTimeoutW(nint window, uint message, nuint w, nint l, uint flags, uint timeout, out nuint result);

    public virtual List<nint> Find(string identity, bool packaged)
    {
        List<nint> windows = [];
        PaneFindAppWindows(identity, packaged ? 1 : 0, windows.Add);
        return windows;
    }

    protected virtual nint Foreground => Win.GetForegroundWindow();
    protected virtual bool Minimized(nint window) => IsIconic(window);
    protected virtual void Restore(nint window) => SendMessageTimeoutW(window, 0x112, 0xf120, 0, 2, 200, out _);
    protected virtual bool Activate(nint window) => Win.SetForegroundWindow(window);

    public bool TrySwitch(List<nint> windows)
    {
        if (windows.Count == 0) return false;
        nint target = windows[0], foreground = Foreground;
        if (windows.Contains(foreground))
        {
            // 按稳定句柄顺序轮换，避免改变 Z 序后只在前两个窗口之间跳。
            windows.Sort();
            target = windows[(windows.IndexOf(foreground) + 1) % windows.Count];
        }
        if (Minimized(target)) Restore(target);
        if (!Activate(target) && logRoot != null)
        {
            try
            {
                var folder = Directory.CreateDirectory(Path.Combine(logRoot, "logs"));
                File.AppendAllText(Path.Combine(folder.FullName, "app-window.log"),
                    $"{DateTimeOffset.UtcNow:O} SetForegroundWindow rejected{Environment.NewLine}");
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        // 系统拒绝激活时仍然算已处理，调用者不再打开一个新窗口。
        return true;
    }
}
