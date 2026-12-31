/*
    Copyright (c) 2026 BCU-agent contributors
    Apache License Version 2.0
*/

using System.Globalization;
using System.Text;

namespace BCU_agent;

public sealed class ParsedArguments
{
    private static readonly HashSet<string> BooleanOptions = new(StringComparer.OrdinalIgnoreCase)
    {
        "refresh", "noRefresh", "quiet", "allowUnsigned", "help"
    };

    private readonly Dictionary<string, List<string>> _values;

    private ParsedArguments(Dictionary<string, List<string>> values)
    {
        _values = values;
    }

    public static ParsedArguments Parse(IEnumerable<string> tokens)
    {
        var values = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        var queue = tokens.ToList();
        for (var index = 0; index < queue.Count; index++)
        {
            var token = queue[index];
            if (!token.StartsWith("--", StringComparison.Ordinal) || token.Length <= 2)
                throw new AgentException("INVALID_ARGUMENT", $"Unexpected positional argument '{token}'. This interface uses named options only; run 'bcu-agent help' for usage.", ExitCodes.Usage);
            var raw = token[2..];
            string? inlineValue = null;
            var equal = raw.IndexOf('=');
            if (equal >= 0)
            {
                inlineValue = raw[(equal + 1)..];
                raw = raw[..equal];
            }
            var key = ToKey(raw);
            if (string.IsNullOrEmpty(key))
                throw new AgentException("INVALID_ARGUMENT", $"Invalid option '{token}'.", ExitCodes.Usage);

            string value;
            if (BooleanOptions.Contains(key))
            {
                value = inlineValue ?? "true";
                if (!bool.TryParse(value, out _))
                    throw new AgentException("INVALID_ARGUMENT", $"Option --{ToKebab(key)} expects true or false.", ExitCodes.Usage);
            }
            else if (inlineValue != null)
            {
                value = inlineValue;
            }
            else
            {
                if (index + 1 >= queue.Count || queue[index + 1].StartsWith("--", StringComparison.Ordinal))
                    throw new AgentException("INVALID_ARGUMENT", $"Option --{ToKebab(key)} requires a value.", ExitCodes.Usage);
                value = queue[++index];
            }

            if (!values.TryGetValue(key, out var list))
                values[key] = list = new List<string>();
            list.Add(value);
        }
        return new ParsedArguments(values);
    }

    public void EnsureOnly(params string[] allowed)
    {
        var allowedSet = new HashSet<string>(allowed, StringComparer.OrdinalIgnoreCase) { "dataDir", "help" };
        foreach (var key in _values.Keys)
        {
            if (!allowedSet.Contains(key))
                throw new AgentException("UNKNOWN_OPTION", $"Unsupported option --{ToKebab(key)}.", ExitCodes.Usage);
        }
    }

    public bool Has(string key) => _values.ContainsKey(key) && Get(key) == "true";

    public bool IsSpecified(string key) => _values.ContainsKey(key);

    public string Get(string key)
    {
        if (!_values.TryGetValue(key, out var list) || list.Count == 0)
            throw new AgentException("MISSING_OPTION", $"Missing required option --{ToKebab(key)}.", ExitCodes.Usage);
        if (list.Count > 1)
            throw new AgentException("DUPLICATE_OPTION", $"Option --{ToKebab(key)} was provided more than once.", ExitCodes.Usage);
        return list[0];
    }

    public string? GetOptional(string key, string? fallback = null) => _values.ContainsKey(key) ? Get(key) : fallback;

    public IReadOnlyList<string> GetMany(string key) => _values.TryGetValue(key, out var list) ? list.ToList() : Array.Empty<string>();

    public int GetInt(string key, int? fallback = null)
    {
        var text = _values.ContainsKey(key) ? Get(key) : fallback?.ToString(CultureInfo.InvariantCulture);
        if (text == null || !int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value))
            throw new AgentException("INVALID_ARGUMENT", $"Option --{ToKebab(key)} must be an integer.", ExitCodes.Usage);
        return value;
    }

    private static string ToKey(string raw)
    {
        var builder = new StringBuilder();
        var upperNext = false;
        foreach (var c in raw)
        {
            if (c == '-')
            {
                upperNext = true;
                continue;
            }
            builder.Append(upperNext ? char.ToUpperInvariant(c) : c);
            upperNext = false;
        }
        return builder.ToString();
    }

    private static string ToKebab(string key)
    {
        var builder = new StringBuilder();
        foreach (var c in key)
        {
            if (char.IsUpper(c))
            {
                if (builder.Length > 0)
                    builder.Append('-');
                builder.Append(char.ToLowerInvariant(c));
            }
            else
            {
                builder.Append(c);
            }
        }
        return builder.ToString();
    }
}

public sealed class CliResult
{
    public required AgentEnvelope Envelope { get; init; }
    public int ExitCode { get; init; }
}
