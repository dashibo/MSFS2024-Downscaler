using System.Text.Json;

namespace DownScaler24K.Core.Updates;

/// <summary>What GitHub says about the latest release, as far as the update needs it.</summary>
public sealed record ReleaseInfo(Version Version, string Tag, string PageUrl, string Notes, string? ExeUrl, long ExeSize, string? ShaUrl);

/// <summary>
/// Reads GitHub's answer about a release and compares versions. Pure logic without network or files,
/// so every case can be tested. The asset names are a contract with the release workflow.
/// </summary>
public static class Releases
{
    public const string ExeName = "DownScaler24K.exe";
    public const string ShaName = "DownScaler24K.exe.sha256";

    /// <summary>"v1.2.3", "1.2", "v0.4.0-beta" → version (a suffix is ignored); null if there is no version in it.</summary>
    public static Version? ParseTag(string? tag)
    {
        if (string.IsNullOrWhiteSpace(tag)) return null;
        string t = tag.Trim().TrimStart('v', 'V').TrimStart();
        int cut = t.IndexOfAny(['-', '+', ' ']);
        if (cut >= 0) t = t[..cut];
        if (!t.Contains('.') || !Version.TryParse(t, out var v)) return null;
        return new Version(v.Major, v.Minor, Math.Max(0, v.Build));
    }

    /// <summary>Answer of /releases/latest; null for drafts, pre-releases and tags without a version number.</summary>
    public static ReleaseInfo? Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var r = doc.RootElement;
        if (r.ValueKind != JsonValueKind.Object || Bool(r, "draft") || Bool(r, "prerelease")) return null;
        string? tag = Str(r, "tag_name");
        if (ParseTag(tag) is not { } version) return null;

        string? exe = null, sha = null;
        long size = 0;
        if (r.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
            foreach (var a in assets.EnumerateArray())
            {
                string? name = Str(a, "name"), url = Str(a, "browser_download_url");
                if (string.Equals(name, ExeName, StringComparison.OrdinalIgnoreCase))
                {
                    exe = url;
                    size = a.TryGetProperty("size", out var s) && s.TryGetInt64(out long n) ? n : 0;
                }
                else if (string.Equals(name, ShaName, StringComparison.OrdinalIgnoreCase)) sha = url;
            }
        return new ReleaseInfo(version, tag!, Str(r, "html_url") ?? "", Str(r, "body") ?? "", exe, size, sha);
    }

    /// <summary>"abc…  DownScaler24K.exe", "abc… *DownScaler24K.exe" or just the hash → hex in lower case; null for anything else.</summary>
    public static string? ParseChecksum(string text)
    {
        string? first = text.Trim().Split([' ', '\t', '\r', '\n', '*'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        return first is { Length: 64 } && first.All(Uri.IsHexDigit) ? first.ToLowerInvariant() : null;
    }

    /// <summary>Strictly newer in major.minor.patch (a fourth number is ignored): an update is never a downgrade.</summary>
    public static bool IsNewer(Version candidate, Version current) =>
        new Version(candidate.Major, candidate.Minor, Math.Max(0, candidate.Build)) >
        new Version(current.Major, current.Minor, Math.Max(0, current.Build));

    /// <summary>True only for pages on github.com – links from the API answer are opened in the browser.</summary>
    public static bool IsGitHubPage(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps
        && u.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase);

    private static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static bool Bool(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;
}
