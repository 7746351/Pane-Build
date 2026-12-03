using Pane.Contracts;

namespace Pane.Hosting;

/// <summary>
/// 完全离线版（构建时 <c>-p:PaneOffline=true</c> 定义 <c>PANE_OFFLINE</c>）：
/// 不创建账号 / 云 / AI / 自动更新服务，不注册截图、长截图、录屏入口，所有网络请求直接失败。
/// 贴图、网页搜索入口、本地剪贴板历史不受影响。
/// </summary>
public static class OfflineMode
{
#if PANE_OFFLINE
    public const bool On = true;
#else
    public const bool On = false;
#endif

    /// <summary>整个能力不出现（设置分区、能力列表、开关）。</summary>
    public static bool Hidden(string id) => On && id is ModuleIds.Ai or ModuleIds.Screenshot or ModuleIds.Cloud;

    /// <summary>能力整体停用（启动器 / 超级面板 / 剪贴板里的相关入口跟着消失）。截图能力仍保留给贴图用，不在此列。</summary>
    public static bool Blocked(string id) => On && id is ModuleIds.Ai or ModuleIds.Cloud;
}
