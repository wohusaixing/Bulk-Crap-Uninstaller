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
            reason = "Another operation is in progress.";
            return false;
        }
        if (service == null)
        {
            reason = "Scoop update service is unavailable.";
            return false;
        }
        if (app == null)
        {
            reason = "Select an application, then run the read-only Scoop update check.";
            return false;
        }
        if (!service.TryMapApp(app, out var appName, out var mappingReason))
        {
            reason = mappingReason;
            return false;
        }
        reason = "Selected app maps to Scoop app '" + appName + "' under " + service.Root + "; the check reads local metadata only.";
        return true;
    }
}
