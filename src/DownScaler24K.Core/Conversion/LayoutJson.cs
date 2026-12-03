using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DownScaler24K.Core.Conversion;

/// <summary>
/// MSFS package index (layout.json). The original file is kept as it is (entry order, extra entries such as
/// MSFSLayoutGenerator.exe); only size and date of changed files are updated. Without an original file a new
/// one is generated from all files except layout.json and manifest.json.
/// </summary>
public static class LayoutJson
{
    public const string FileName = "layout.json";
    private static readonly string[] Excluded = [FileName, "manifest.json"];

    public sealed record Entry(string Path, long Size, long Date);

    /// <param name="original">Content of the source layout.json, or null if the package has none.</param>
    /// <param name="allFiles">All package files as (relative path with backslashes, size, last write UTC).</param>
    /// <param name="changed">Relative paths of files whose size/date must be refreshed.</param>
    public static string Build(string? original, IEnumerable<(string Path, long Size, DateTime LastWriteUtc)> allFiles, ISet<string> changed)
    {
        var files = allFiles.ToDictionary(f => ToLayoutPath(f.Path), f => f, StringComparer.OrdinalIgnoreCase);
        var changedLayout = new HashSet<string>(changed.Select(ToLayoutPath), StringComparer.OrdinalIgnoreCase);

        JsonObject root;
        JsonArray content;
        if (original is not null && TryParse(original, out root!, out content!))
        {
            foreach (var node in content.OfType<JsonObject>())
            {
                string? path = node["path"]?.GetValue<string>();
                if (path is null || !changedLayout.Contains(path) || !files.TryGetValue(path, out var f)) continue;
                node["size"] = f.Size;
                node["date"] = f.LastWriteUtc.ToFileTimeUtc();
            }
        }
        else
        {
            content = [];
            foreach (var (path, f) in files.OrderBy(k => k.Key, StringComparer.Ordinal))
            {
                if (Excluded.Contains(path, StringComparer.OrdinalIgnoreCase)) continue;
                content.Add(new JsonObject { ["path"] = path, ["size"] = f.Size, ["date"] = f.LastWriteUtc.ToFileTimeUtc() });
            }
            root = new JsonObject { ["content"] = content };
        }

        return root.ToJsonString(new JsonSerializerOptions
        {
            WriteIndented = true,
            IndentSize = 2,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        });
    }

    public static IReadOnlyList<Entry> Read(string json)
    {
        if (!TryParse(json, out _, out var content)) return [];
        return content.OfType<JsonObject>()
            .Select(o => new Entry(o["path"]?.GetValue<string>() ?? "", o["size"]?.GetValue<long>() ?? 0, o["date"]?.GetValue<long>() ?? 0))
            .ToList();
    }

    public static string ToLayoutPath(string relativePath) => relativePath.Replace('\\', '/');

    public static Encoding FileEncoding { get; } = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    private static bool TryParse(string json, out JsonObject root, out JsonArray content)
    {
        root = null!;
        content = null!;
        try
        {
            if (JsonNode.Parse(json, documentOptions: new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip }) is JsonObject o
                && o["content"] is JsonArray a)
            {
                root = o;
                content = a;
                return true;
            }
        }
        catch (JsonException) { }
        return false;
    }
}
