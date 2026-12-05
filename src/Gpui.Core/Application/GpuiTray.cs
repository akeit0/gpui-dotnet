namespace Gpui;

/// <summary>
/// Windows 系统托盘(通知区图标)定义:提示文本、图标文件路径与菜单项。
/// 通过 <see cref="GpuiApplication.SetTray"/> 安装。
/// </summary>
/// <remarks>
/// 托盘菜单点击与图标左键单击/双击会触发第一项;右键弹出菜单。回调运行在应用线程。
/// 注意:重新调用 <see cref="GpuiApplication.SetMenuBar"/> 后需要重新调用本方法,
/// 因为菜单动作注册表按代际清理。
/// </remarks>
public sealed class GpuiTray
{
    /// <summary>图标悬停提示(1–127 个字符)。</summary>
    public string Tooltip { get; init; } = string.Empty;

    /// <summary>.ico 图标文件路径;加载失败时使用系统默认图标。</summary>
    public string? IconPath { get; init; }

    /// <summary>菜单项(最多 64 项):标签与点击回调。第一项同时是左键单击/双击的目标。</summary>
    public IReadOnlyList<(string Label, Action Callback)> Items { get; init; } = [];
}
