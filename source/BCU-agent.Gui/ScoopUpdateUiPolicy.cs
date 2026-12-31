/*
    Copyright (c) 2026 BCU-agent contributors
    Apache License Version 2.0
*/

using BCU_agent.Shared;

namespace BCU_agent.Gui;

/// <summary>
/// Pure GUI eligibility gate for the read-only Scoop update check. It never constructs a Scoop
/// upgrade intent or grants execution permission; only an explicitly mapped app may be checked.
/// </summary>
public static class ScoopUpdateUiPolicy
{
    public static bool CanCheck(ScoopUpdateService? service, AppRecord? app, bool busy, out string reason)
    {
        if (busy)
        {
            reason = "另一个操作正在进行，请稍候。";
            return false;
        }
        if (service == null)
        {
            reason = "Scoop 更新检查服务不可用。";
            return false;
        }
        if (app == null)
        {
            reason = "请先选择一个应用，再执行只读 Scoop 更新检查。";
            return false;
        }
        if (!service.TryMapApp(app, out var appName, out var mappingReason))
        {
            reason = service.Root == null
                ? "未找到可用的 Scoop 根目录（未配置或路径无效）。"
                : "所选应用的安装位置不在 Scoop 根目录的 apps\\<应用名> 布局下，不能从名称猜测映射。";
            return false;
        }
        reason = $"所选应用映射到 Scoop 应用“{appName}”（根目录：{service.Root}）；仅读取本地元数据。";
        return true;
    }
}
