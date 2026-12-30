/*
    Copyright (c) 2026 BCU-agent contributors
    Apache License Version 2.0
*/

using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace BCU_agent;

public sealed class PlanStore
{
    private static readonly Regex IdPattern = new("^plan-[0-9]{8}T[0-9]{6}-[0-9a-f]{8}$", RegexOptions.Compiled);
    private readonly AgentPaths _paths;
    private readonly Func<DateTimeOffset> _now;

    public PlanStore(AgentPaths paths, Func<DateTimeOffset>? now = null)
    {
        _paths = paths;
        _now = now ?? (() => DateTimeOffset.UtcNow);
    }

    public DateTimeOffset Now => _now();

    public string NewId()
    {
        var time = _now().UtcDateTime.ToString("yyyyMMdd'T'HHmmss");
        var suffix = Convert.ToHexString(RandomNumberGenerator.GetBytes(4)).ToLowerInvariant();
        return $"plan-{time}-{suffix}";
    }

    public ActionPlan Save(ActionPlan plan)
    {
        EnsureValidId(plan.Id);
        _paths.EnsureCreated();
        AtomicFile.WriteJson(_paths.PlanFile(plan.Id), plan);
        return plan;
    }

    public ActionPlan Load(string planId)
    {
        EnsureValidId(planId);
        var plan = AtomicFile.TryReadJson<ActionPlan>(_paths.PlanFile(planId));
        if (plan == null)
            throw new AgentException("PLAN_NOT_FOUND", $"No plan with id '{planId}'.", ExitCodes.NotFoundOrAmbiguous);
        if (!string.Equals(plan.Id, planId, StringComparison.Ordinal))
            throw new AgentException("PLAN_CORRUPT", "Plan id and stored content do not match.", ExitCodes.PlanRejected);
        return plan;
    }

    public ActionPlan RequireCurrent(string planId)
    {
        var plan = Load(planId);
        if (plan.Status != PlanStatuses.Planned)
            throw new AgentException("PLAN_NOT_CURRENT", $"Plan '{planId}' has status '{plan.Status}' and is not a current preview plan.", ExitCodes.PlanRejected);
        if (_now() >= plan.ExpiresAtUtc)
            throw new AgentException("PLAN_EXPIRED", $"Plan '{planId}' expired at {plan.ExpiresAtUtc:O}. Create and show a fresh plan.", ExitCodes.PlanRejected);
        return plan;
    }

    private static void EnsureValidId(string planId)
    {
        if (string.IsNullOrEmpty(planId) || !IdPattern.IsMatch(planId))
            throw new AgentException("INVALID_PLAN_ID", "Plan id has an invalid format.", ExitCodes.Usage);
    }
}
