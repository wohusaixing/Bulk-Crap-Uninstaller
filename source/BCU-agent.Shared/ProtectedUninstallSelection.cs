/*
    Copyright (c) 2026 BCU-agent contributors
    Apache License Version 2.0
*/

using System.ComponentModel;
using System.Diagnostics;
using UninstallTools;

namespace BCU_agent.Shared;

/// <summary>The only high-level uninstall request a normal-privilege UI may submit to the host.</summary>
public sealed record ProtectedUninstallIntent(string AppId, string Arguments, string DisplayName);

public sealed record ProtectedUninstallSelectionResult(bool Eligible, string Reason, ProtectedUninstallIntent? Intent);

/// <summary>
/// Pure eligibility rules for the original BCU list selection. This never reads an uninstall command or
/// starts a process; it only derives the shared local application identity and the fixed host intent.
/// </summary>
public static class ProtectedUninstallSelection
{
    public const string NoSelectionReason = "未选择软件；请先在原版软件列表中恰好选择一个要卸载的软件。";
    public const string MultipleSelectionReason = "受保护卸载一次只接受恰好一个软件，请只选择一个。";
    public const string NullEntryReason = "所选软件条目为空或无效，不能提交受保护卸载。";
    public const string InvalidEntryReason = "所选软件条目无效（IsValid=false），不能提交受保护卸载。";
    public const string ProtectedEntryReason = "所选软件受保护（IsProtected），不能通过受保护卸载入口移除。";
    public const string SystemComponentReason = "所选软件是系统组件（SystemComponent），不能通过受保护卸载入口移除。";
    public const string UpdateEntryReason = "所选软件是更新条目（IsUpdate），不能通过受保护卸载入口移除。";
    public const string TweakEntryReason = "所选条目是原版系统调整脚本（IsScriptTweak），不属于受保护宿主的软件卸载范围，旧版脚本执行已禁用。";
    public const string NoUninstallerReason = "所选软件没有可用卸载程序（UninstallPossible=false），不能提交受保护卸载。";
    public const string EligibleReason = "所选软件符合受保护卸载条件；提交后仍由宿主重新核验并请求确认。";

    public static ProtectedUninstallSelectionResult Evaluate(IEnumerable<ApplicationUninstallerEntry?>? selection)
    {
        var entries = selection?.ToList() ?? new List<ApplicationUninstallerEntry?>();
        if (entries.Count == 0)
            return Denied(NoSelectionReason);
        if (entries.Count != 1)
            return Denied(MultipleSelectionReason);

        var entry = entries[0];
        if (entry is null)
            return Denied(NullEntryReason);
        if (entry.IsProtected)
            return Denied(ProtectedEntryReason);
        if (entry.SystemComponent)
            return Denied(SystemComponentReason);
        if (entry.IsUpdate)
            return Denied(UpdateEntryReason);
        if (entry.IsScriptTweak)
            return Denied(TweakEntryReason);
        if (!entry.IsValid)
            return Denied(InvalidEntryReason);
        if (!entry.UninstallPossible)
            return Denied(NoUninstallerReason);

        string appId;
        string arguments;
        try
        {
            // Use the same identity construction as a fresh host inventory; the host resolves the
            // actual application again and never receives raw uninstall strings or paths.
            appId = AppRecord.FromEntry(entry).Id;
            arguments = HostLaunchPolicy.BuildUninstallArguments(appId);
        }
        catch (ArgumentException)
        {
            return Denied("无法从当前软件条目生成有效的受保护卸载标识，未提交任何请求。");
        }

        var name = string.IsNullOrWhiteSpace(entry.DisplayName) ? "未命名软件" : entry.DisplayName.Trim();
        return new ProtectedUninstallSelectionResult(true, EligibleReason, new ProtectedUninstallIntent(appId, arguments, name));
    }

    private static ProtectedUninstallSelectionResult Denied(string reason) => new(false, reason, null);
}

public enum ProtectedUninstallSubmitStatus
{
    Submitted,
    SelectionRejected,
    HostNotReady,
    LaunchCancelled,
    LaunchFailed
}

public sealed record ProtectedUninstallSubmitResult(ProtectedUninstallSubmitStatus Status, string Message, ProtectedUninstallIntent? Intent)
{
    public bool Submitted => Status == ProtectedUninstallSubmitStatus.Submitted;
    public bool Cancelled => Status == ProtectedUninstallSubmitStatus.LaunchCancelled;
}

/// <summary>
/// Thin submit orchestration shared by any normal-privilege UI. It evaluates the real selected entry,
/// inspects host readiness again, creates the fixed runas start info and starts the protected host at
/// most once. It cannot delete files, call an uninstaller or launch any other executable.
/// </summary>
public static class ProtectedUninstallLauncher
{
    public const string SubmittedMessage = "已向受保护宿主提交请求，请完成 UAC 与宿主自己的确认，结果由宿主核验。";
    public const string UacCancelledMessage = "已取消 UAC 提权，未执行卸载，也未重试。";
    public const string HostInspectionFailedMessage = "无法检查受保护宿主状态，未提交卸载请求，也未启动任何进程。";

    public static ProtectedUninstallSubmitResult Submit(
        IEnumerable<ApplicationUninstallerEntry?>? selection,
        Func<HostReadiness>? inspect = null,
        Func<ProcessStartInfo, bool>? starter = null)
    {
        var evaluated = ProtectedUninstallSelection.Evaluate(selection);
        if (!evaluated.Eligible || evaluated.Intent is null)
            return new(ProtectedUninstallSubmitStatus.SelectionRejected, evaluated.Reason + " 未启动受保护宿主。", null);

        inspect ??= HostLaunchPolicy.InspectProduction;
        HostReadiness host;
        try
        {
            host = inspect();
        }
        catch (Exception)
        {
            // Fail closed. The inspection can fail while reading the protected host or its signature.
            return new(ProtectedUninstallSubmitStatus.HostNotReady, HostInspectionFailedMessage, evaluated.Intent);
        }

        if (host is null)
            return new(ProtectedUninstallSubmitStatus.HostNotReady, HostInspectionFailedMessage, evaluated.Intent);
        if (!host.Ready)
            return new(ProtectedUninstallSubmitStatus.HostNotReady, "受保护宿主未就绪：" + host.Reason + " 未提交卸载请求。", evaluated.Intent);

        ProcessStartInfo startInfo;
        try
        {
            startInfo = HostLaunchPolicy.CreateStartInfo(evaluated.Intent.Arguments);
        }
        catch (ArgumentException)
        {
            return new(ProtectedUninstallSubmitStatus.LaunchFailed, "受保护启动策略拒绝了该卸载意图，未启动任何进程。", evaluated.Intent);
        }

        starter ??= StartProtectedHostOnce;
        try
        {
            var started = starter(startInfo);
            return started
                ? new(ProtectedUninstallSubmitStatus.Submitted, SubmittedMessage, evaluated.Intent)
                : new(ProtectedUninstallSubmitStatus.LaunchFailed, "未能启动受保护宿主，未确认请求已发出；不会自动重试。", evaluated.Intent);
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            // ERROR_CANCELLED: the user dismissed the UAC prompt. Never retry or fall back.
            return new(ProtectedUninstallSubmitStatus.LaunchCancelled, UacCancelledMessage, evaluated.Intent);
        }
        catch (Win32Exception ex)
        {
            return new(ProtectedUninstallSubmitStatus.LaunchFailed,
                "启动受保护宿主失败（系统错误 " + ex.NativeErrorCode + "），未执行卸载，也不会自动重试。", evaluated.Intent);
        }
        catch (InvalidOperationException)
        {
            return new(ProtectedUninstallSubmitStatus.LaunchFailed, "无法启动受保护宿主，未执行卸载，也不会自动重试。", evaluated.Intent);
        }
    }

    private static bool StartProtectedHostOnce(ProcessStartInfo startInfo)
    {
        // The only process this entry may start is the protected host, through ShellExecute runas.
        using var process = Process.Start(startInfo);
        return process is not null;
    }
}

/// <summary>Chinese user-facing copy and read-only menu state for the original BCU integration.</summary>
public static class ProtectedUninstallCopy
{
    public const string TopLevelMenuText = "安全工具";
    public const string TopLevelCommandText = "受保护卸载所选软件…";
    public const string ContextCommandText = "受保护卸载（安全模式）…";
    public const string SafetyNote = "仅提交受保护宿主请求；本窗口不会直接卸载或删除软件。";
    public const string SelectionPrefix = "当前选择：";
    public const string HostReadyStatus = "受保护宿主：已就绪（签名有效）";
    public const string HostNotReadyStatus = "受保护宿主：未就绪";
    public const string CommandReadyTooltip = "只提交受保护宿主的高阶卸载请求；宿主将重新核验并请求你确认。";
    public const int MaxMenuDisplayNameLength = 44;

    public static string DescribeHostStatus(HostReadiness? host) =>
        host is not null && host.Ready ? HostReadyStatus : HostNotReadyStatus;

    public static string DescribeSelection(ProtectedUninstallSelectionResult evaluated, HostReadiness? host)
    {
        if (!evaluated.Eligible || evaluated.Intent is null)
            return evaluated.Reason;
        var name = evaluated.Intent.DisplayName;
        if (name.Length > MaxMenuDisplayNameLength)
            name = name.Substring(0, MaxMenuDisplayNameLength - 1) + "…";
        return name + (host is not null && host.Ready
            ? "（符合条件，可提交）"
            : "（符合条件；宿主未就绪，暂不可提交）");
    }

    public static string DescribeCommandTooltip(ProtectedUninstallSelectionResult evaluated, HostReadiness? host)
    {
        if (!evaluated.Eligible) return evaluated.Reason;
        if (host is null || !host.Ready)
            return "受保护宿主未就绪，暂不可提交。原因：" + (host?.Reason ?? "无法检查宿主状态。");
        return CommandReadyTooltip;
    }
}

public sealed record ProtectedUninstallMenuState(
    bool CommandEnabled,
    string CommandTooltip,
    string HostStatusText,
    string SelectionStatusText);

public static class ProtectedUninstallMenuPolicy
{
    public static ProtectedUninstallMenuState Build(IEnumerable<ApplicationUninstallerEntry?>? selection, HostReadiness? host)
    {
        var evaluated = ProtectedUninstallSelection.Evaluate(selection);
        return new ProtectedUninstallMenuState(
            evaluated.Eligible && host is not null && host.Ready,
            ProtectedUninstallCopy.DescribeCommandTooltip(evaluated, host),
            ProtectedUninstallCopy.DescribeHostStatus(host),
            ProtectedUninstallCopy.SelectionPrefix + ProtectedUninstallCopy.DescribeSelection(evaluated, host));
    }
}
