using System.Text.Json;
using DownScaler24K.Core.Textures;

namespace DownScaler24K.Core.Packages;

/// <summary>Progress of reading; counts textures, or packages when a folder with many packages is read.</summary>
public readonly record struct ScanProgress(int Done, int Total, string? CurrentFile, bool CountsPackages = false);

/// <summary>Reads a package folder: manifest, every texture header with its .json sidecar, thumbnails and structure problems.</summary>
public static class PackageScanner
{
    public static PackageScan Scan(string rootPath, IProgress<ScanProgress>? progress = null, CancellationToken cancel = default)
    {
        var root = new DirectoryInfo(Path.GetFullPath(rootPath));
        if (!root.Exists) throw new DirectoryNotFoundException($"Ordner nicht gefunden: {rootPath}");

        var files = new List<FileInfo>();
        var nested = new List<string>();
        var links = new List<string>();
        Walk(root, root, files, nested, links, cancel);

        var textureFiles = files.Where(f => TextureFile.IsTextureFileName(f.Name)).ToList();
        var thumbs = new List<ThumbnailEntry>();
        var textures = new List<TextureEntry>(textureFiles.Count);
        int other = 0;
        long total = 0;

        foreach (var f in files)
        {
            total += f.Length;
            if (TextureFile.IsTextureFileName(f.Name)) continue;
            if (IsSidecar(f.Name)) continue;
            if (IsThumbnail(f.Name))
            {
                var size = ImageHeader.TryReadSize(f.FullName);
                thumbs.Add(new ThumbnailEntry(Rel(root, f), f.FullName, size?.Width ?? 0, size?.Height ?? 0, f.Length));
            }
            else other++;
        }

        for (int i = 0; i < textureFiles.Count; i++)
        {
            cancel.ThrowIfCancellationRequested();
            var f = textureFiles[i];
            progress?.Report(new ScanProgress(i, textureFiles.Count, f.Name));
            textures.Add(ReadTexture(root, f));
        }
        progress?.Report(new ScanProgress(textureFiles.Count, textureFiles.Count, null));

        return new PackageScan
        {
            RootPath = root.FullName,
            FolderName = root.Name,
            Manifest = ReadManifest(Path.Combine(root.FullName, "manifest.json")),
            Textures = textures.OrderBy(t => t.RelativePath, StringComparer.OrdinalIgnoreCase).ToList(),
            Thumbnails = thumbs.OrderBy(t => t.RelativePath, StringComparer.OrdinalIgnoreCase).ToList(),
            Files = files.Select(f => new PackageFile(Rel(root, f), f.Length)).ToList(),
            NestedPackages = nested,
            SkippedLinks = links,
            OtherFileCount = other,
            TotalBytes = total,
            HasLayoutJson = File.Exists(Path.Combine(root.FullName, "layout.json")),
            IsLinkedRoot = root.LinkTarget is not null,
        };
    }

    private static TextureEntry ReadTexture(DirectoryInfo root, FileInfo f)
    {
        string rel = Rel(root, f);
        var sidecar = ReadSidecar(f.FullName + ".json");
        TextureInfo? info = null;
        string? error = null;
        try { info = TextureFile.ReadInfo(f.FullName); }
        catch (TextureFormatException ex) { error = ex.Message; }
        catch (IOException ex) { error = "Datei kann nicht gelesen werden: " + ex.Message; }
        catch (UnauthorizedAccessException) { error = "Kein Zugriff auf die Datei."; }

        var role = TextureClassifier.Role(f.Name, sidecar, info?.Format ?? PixelFormat.Unknown);
        return new TextureEntry
        {
            RelativePath = rel,
            FullPath = f.FullName,
            FileLength = f.Length,
            Info = info,
            Error = error,
            Sidecar = sidecar,
            Role = role,
            Category = TextureClassifier.Category(rel, role),
        };
    }

    /// <summary>Recursive walk that never follows junctions or symlinks below the root, so a link loop cannot hang the scan.</summary>
    private static void Walk(DirectoryInfo root, DirectoryInfo dir, List<FileInfo> files, List<string> nested, List<string> links, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        foreach (var f in dir.EnumerateFiles())
            files.Add(f);
        foreach (var d in dir.EnumerateDirectories())
        {
            if (d.Attributes.HasFlag(FileAttributes.ReparsePoint)) { links.Add(Rel(root, d)); continue; }
            // New files of an unfinished "replace without backup" (removed by the next run) are not part of the package.
            if (dir.FullName == root.FullName && d.Name.Equals(Backup.PackageReplacer.OverwriteStagingFolder, StringComparison.OrdinalIgnoreCase)) continue;
            if (File.Exists(Path.Combine(d.FullName, "manifest.json"))) nested.Add(Rel(root, d));
            Walk(root, d, files, nested, links, cancel);
        }
    }

    public static TextureSidecar? ReadSidecar(string path)
    {
        if (!File.Exists(path)) return null;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllBytes(path), new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            var flags = new List<string>();
            bool transp = false;
            foreach (var p in doc.RootElement.EnumerateObject())
            {
                if (p.NameEquals("Flags") && p.Value.ValueKind == JsonValueKind.Array)
                    flags.AddRange(p.Value.EnumerateArray().Where(v => v.ValueKind == JsonValueKind.String).Select(v => v.GetString()!));
                else if (p.NameEquals("HasTransp") && p.Value.ValueKind is JsonValueKind.True)
                    transp = true;
            }
            return new TextureSidecar(flags, transp);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static PackageManifest? ReadManifest(string path)
    {
        if (!File.Exists(path)) return null;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllBytes(path), new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            string? S(string name) => doc.RootElement.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            return new PackageManifest(S("title"), S("content_type"), S("creator"), S("package_version"), S("minimum_game_version"));
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static bool IsSidecar(string name) =>
        name.EndsWith(".ktx2.json", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".dds.json", StringComparison.OrdinalIgnoreCase);

    private static bool IsThumbnail(string name) =>
        name.StartsWith("thumbnail", StringComparison.OrdinalIgnoreCase)
        && (name.EndsWith(".png", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".jpeg", StringComparison.OrdinalIgnoreCase));

    private static string Rel(DirectoryInfo root, FileSystemInfo item) => Path.GetRelativePath(root.FullName, item.FullName);
}
