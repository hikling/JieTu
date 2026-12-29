// JieTu 应用内自动更新纯规则（GitHub Releases API 解析、版本比较、安全白名单校验，AOT 安全零反射）。
using System;
using System.Linq;
using System.Text.Json;

namespace KittyTools.Core;

public sealed record JieTuReleaseInfo(
    string Version,
    string TagName,
    string DownloadUrl,
    string FileName,
    long SizeBytes,
    string ReleasePageUrl,
    string Summary);

public static class JieTuUpdateRules
{
    public const string RepoOwner = "hikling";
    public const string RepoName = "JieTu";
    public const string LatestApiUrl = $"https://api.github.com/repos/{RepoOwner}/{RepoName}/releases/latest";
    public const string ReleasesPageUrl = $"https://github.com/{RepoOwner}/{RepoName}/releases";

    /// <summary>严格校验下载地址：仅允许 HTTPS 且来自本仓库 GitHub Releases。</summary>
    public static bool IsTrustedDownloadUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            return false;
        }

        if (!string.Equals(uri.Scheme, "https", StringComparison.OrdinalIgnoreCase) ||
            !string.IsNullOrEmpty(uri.UserInfo))
        {
            return false;
        }

        if (!string.Equals(uri.Host, "github.com", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var expectedPrefix = $"/{RepoOwner}/{RepoName}/releases/download/";
        return uri.AbsolutePath.StartsWith(expectedPrefix, StringComparison.OrdinalIgnoreCase) &&
               uri.AbsolutePath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>比较版本号（支持 v1.2.0、1.2.0-beta 等前缀/后缀）：A &gt; B 返回正数，相等 0，A &lt; B 返回负数。</summary>
    public static int CompareVersions(string? a, string? b)
    {
        var pa = ParseParts(a);
        var pb = ParseParts(b);
        for (var i = 0; i < 4; i++)
        {
            if (pa[i] != pb[i])
            {
                return pa[i].CompareTo(pb[i]);
            }
        }

        return 0;
    }

    public static string NormalizeVersion(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return "0.0.0";
        }

        var trimmed = raw.Trim();
        if (trimmed.StartsWith('v') || trimmed.StartsWith('V'))
        {
            trimmed = trimmed[1..];
        }

        var cut = trimmed.IndexOfAny(['-', '+', ' ']);
        return cut > 0 ? trimmed[..cut] : trimmed;
    }

    /// <summary>解析 GitHub Releases latest JSON；如果比 currentVersion 新且含合法 .exe 安装包，返回 Release 信息，否则 null。</summary>
    public static JieTuReleaseInfo? ParseIfNewer(string json, string currentVersion)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            if (root.TryGetProperty("draft", out var draft) && draft.ValueKind == JsonValueKind.True)
            {
                return null;
            }

            if (root.TryGetProperty("prerelease", out var pre) && pre.ValueKind == JsonValueKind.True)
            {
                return null;
            }

            var tag = root.TryGetProperty("tag_name", out var tagEl) && tagEl.ValueKind == JsonValueKind.String
                ? tagEl.GetString() ?? string.Empty
                : string.Empty;
            var version = NormalizeVersion(tag);
            if (CompareVersions(version, currentVersion) <= 0)
            {
                return null;
            }

            if (!root.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            string? bestUrl = null;
            string? bestName = null;
            long bestSize = 0;

            foreach (var asset in assets.EnumerateArray())
            {
                if (asset.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                var name = asset.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() : null;
                var url = asset.TryGetProperty("browser_download_url", out var u) && u.ValueKind == JsonValueKind.String ? u.GetString() : null;
                var size = asset.TryGetProperty("size", out var s) && s.ValueKind == JsonValueKind.Number && s.TryGetInt64(out var bytes) ? bytes : 0;

                if (string.IsNullOrWhiteSpace(name) || !IsTrustedDownloadUrl(url))
                {
                    continue;
                }

                var isPreferred = name.Contains("windows-x64-setup.exe", StringComparison.OrdinalIgnoreCase);
                if (bestUrl is null || isPreferred)
                {
                    bestUrl = url;
                    bestName = name;
                    bestSize = size;
                    if (isPreferred)
                    {
                        break;
                    }
                }
            }

            if (bestUrl is null || bestName is null)
            {
                return null;
            }

            var htmlUrl = root.TryGetProperty("html_url", out var h) && h.ValueKind == JsonValueKind.String
                ? h.GetString() ?? ReleasesPageUrl
                : ReleasesPageUrl;
            var body = root.TryGetProperty("body", out var b) && b.ValueKind == JsonValueKind.String
                ? b.GetString() ?? string.Empty
                : string.Empty;

            return new JieTuReleaseInfo(version, tag, bestUrl, bestName, bestSize, htmlUrl, ExtractSummary(body));
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static string ExtractSummary(string markdown)
    {
        if (string.IsNullOrWhiteSpace(markdown))
        {
            return string.Empty;
        }

        foreach (var rawLine in markdown.ReplaceLineEndings("\n").Split('\n'))
        {
            var line = rawLine.Trim().TrimStart('#', '-', '*', '>', ' ');
            if (line.Length < 4 || line.StartsWith("JieTu v", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            line = line.Replace("**", string.Empty).Replace("`", string.Empty).Trim();
            return line.Length > 120 ? line[..120] + "…" : line;
        }

        return string.Empty;
    }

    private static int[] ParseParts(string? raw)
    {
        var result = new int[4];
        var normalized = NormalizeVersion(raw);
        var parts = normalized.Split('.', StringSplitOptions.RemoveEmptyEntries);
        for (var i = 0; i < Math.Min(4, parts.Length); i++)
        {
            if (int.TryParse(parts[i], out var value))
            {
                result[i] = value;
            }
        }

        return result;
    }
}
