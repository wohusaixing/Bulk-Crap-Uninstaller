/*
    Copyright (c) 2026 BCU-agent contributors
    Apache License Version 2.0
*/

using System.Text.Json;

namespace BCU_agent;

public static class ExitCodes
{
    public const int Success = 0;
    public const int Usage = 2;
    public const int NotFoundOrAmbiguous = 3;
    public const int Permission = 4;
    public const int PlanRejected = 5;
    public const int OperationIncomplete = 6;
    public const int VerificationFailed = 7;
    public const int Cancelled = 1223;
    public const int Internal = 13;
}

public sealed class AgentException : Exception
{
    public AgentException(string code, string message, int exitCode = ExitCodes.OperationIncomplete, object? details = null, Exception? inner = null)
        : base(message, inner)
    {
        Code = code;
        ExitCode = exitCode;
        Details = details;
    }

    public string Code { get; }
    public int ExitCode { get; }
    public object? Details { get; }
}

public sealed class AgentError
{
    public required string Code { get; init; }
    public required string Message { get; init; }
    public JsonElement? Details { get; init; }

    public static AgentError From(AgentException ex)
    {
        return new AgentError
        {
            Code = ex.Code,
            Message = ex.Message,
            Details = ex.Details == null
                ? null
                : JsonSerializer.SerializeToElement(ex.Details, JsonDefaults.Options)
        };
    }
}

public sealed class AgentEnvelope
{
    public bool Ok { get; init; }
    public string Command { get; init; } = string.Empty;
    public object? Data { get; init; }
    public AgentError? Error { get; init; }
}
