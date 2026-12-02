using System.ComponentModel;
using System.Runtime.InteropServices;
using Pane.Hosting;

namespace Pane;

public sealed partial class App
{
    [DllImport("user32", SetLastError=true)]
    static extern bool SetWindowDisplayAffinity(nint hwnd, uint affinity);

    partial void ExcludeFromCapture(GlassPanel panel)
    {
        // 玻璃材质和交互岛各有独立的顶层窗口。
        if (!SetWindowDisplayAffinity(panel.Visual,0x11) || !SetWindowDisplayAffinity(panel.Input,0x11))
            throw new Win32Exception(Marshal.GetLastWin32Error());
    }
}
