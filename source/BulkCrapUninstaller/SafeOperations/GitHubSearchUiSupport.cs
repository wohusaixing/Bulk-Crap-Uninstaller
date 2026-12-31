/*
    Copyright (c) 2026 BCU-agent contributors
    Apache License Version 2.0
*/

using System;
using System.Globalization;
using System.Text.RegularExpressions;
using BCU_agent;

namespace BulkCrapUninstaller.SafeOperations;

/// <summary>
/// Pure validation, canonical-URL and display policy for the read-only GitHub repository search
/// dialog. Repository links are never taken from the untrusted FullName/HtmlUrl fields: they are
/// rebuilt exclusively from strictly validated owner and repository name components.
/// </summary>
public static class GitHubSearchUiSupport
{
    public const int MaximumQueryLength = 256;
    public const string EmptyQueryReason = "请输入要搜索的 GitHub 仓库关键词。";
    public const string InvalidQueryCharacterReason = "GitHub 搜索关键词无效（最长 256 个字符，不能包含控制字符）。";

    private static readonly Regex OwnerPattern = new(
        @"\A[A-Za-z0-9](?:[A-Za-z0-9-]{0,37}[A-Za-z0-9])?\z",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex RepositoryPattern = new(
        @"\A[A-Za-z0-9._-]{1,100}\z",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    /// <summary>
    /// Rejects control characters before trimming (so a control character at either edge can never
    /// be silently stripped into an apparently valid query), then applies the shared 1..256 limit.
    /// </summary>
    public static bool TryNormalizeQuery(string? raw, out string query, out string reason)
    {
        query = string.Empty;
        if (raw == null)
        {
            reason = EmptyQueryReason;
            return false;
        }
        foreach (var character in raw)
        {
            if (char.IsControl(character))
            {
                reason = InvalidQueryCharacterReason;
                return false;
            }
        }
        query = raw.Trim();
        if (query.Length == 0)
        {
            reason = EmptyQueryReason;
            return false;
        }
        if (query.Length > MaximumQueryLength)
        {
            reason = InvalidQueryCharacterReason;
            return false;
        }
        reason = string.Empty;
        return true;
    }

    public static bool TryCreateCanonicalRepositoryUri(
        GitHubRepositorySearchItem? item, out Uri? uri, out string reason)
    {
        uri = null;
        if (item == null)
        {
            reason = "未选择仓库。";
            return false;
        }
        if (!TryValidateRepositoryParts(item.Owner, item.Name, out reason))
            return false;
        var canonicalText = "https://github.com/" + item.Owner + "/" + item.Name;
        if (!Uri.TryCreate(canonicalText, UriKind.Absolute, out var created)
            || !TryValidateCanonicalRepositoryUri(created, out var canonical))
        {
            reason = "仓库地址格式不合法，未启用打开或复制。";
            return false;
        }
        uri = canonical;
        reason = string.Empty;
        return true;
    }

    /// <summary>Defence in depth for the default browser/clipboard delegates.</summary>
    public static bool TryValidateCanonicalRepositoryUri(Uri? candidate, out Uri canonical)
    {
        canonical = null!;
        if (candidate == null
            || !candidate.IsAbsoluteUri
            || !string.Equals(candidate.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(candidate.Host, "github.com", StringComparison.OrdinalIgnoreCase)
            || !candidate.IsDefaultPort
            || !string.IsNullOrEmpty(candidate.UserInfo)
            || !string.IsNullOrEmpty(candidate.Query)
            || !string.IsNullOrEmpty(candidate.Fragment))
            return false;
        var path = candidate.AbsolutePath;
        if (!path.StartsWith("/", StringComparison.Ordinal))
            return false;
        var segments = path.Split('/');
        if (segments.Length != 3
            || segments[0].Length != 0
            || !TryValidateRepositoryParts(segments[1], segments[2], out _))
            return false;
        canonical = candidate;
        return true;
    }

    public static string DescribeRepository(GitHubRepositorySearchItem? item)
    {
        if (!TryCreateCanonicalRepositoryUri(item, out var uri, out _) || item == null || uri == null)
            return "所选仓库信息无效，未显示详情，也未启用打开或复制。";
        var description = string.IsNullOrWhiteSpace(item.Description)
            ? "（该仓库未提供描述）"
            : item.Description;
        return string.Join(Environment.NewLine, new[]
        {
            "仓库：" + item.Owner + "/" + item.Name,
            "描述：" + description,
            "URL：" + uri.AbsoluteUri,
            "语言：" + FormatLanguage(item.Language),
            "Stars：" + FormatStars(item.Stars),
            "最近更新：" + FormatUpdatedAt(item.UpdatedAt)
        });
    }

    public static string FormatLanguage(string? language) =>
        string.IsNullOrWhiteSpace(language) ? "未指定" : language.Trim();

    public static string FormatStars(int stars) =>
        Math.Max(0, stars).ToString(CultureInfo.InvariantCulture);

    public static string FormatUpdatedAt(DateTimeOffset updatedAt) =>
        updatedAt.ToString("yyyy-MM-dd HH:mm zzz", CultureInfo.InvariantCulture);

    private static bool TryValidateRepositoryParts(string? owner, string? name, out string reason)
    {
        if (string.IsNullOrEmpty(owner) || owner.Length > 39 || !OwnerPattern.IsMatch(owner))
        {
            reason = "仓库所有者的名称格式不合法。";
            return false;
        }
        if (string.IsNullOrEmpty(name)
            || name.Length > 100
            || name == "."
            || name == ".."
            || !RepositoryPattern.IsMatch(name))
        {
            reason = "仓库名称格式不合法。";
            return false;
        }
        reason = string.Empty;
        return true;
    }
}
