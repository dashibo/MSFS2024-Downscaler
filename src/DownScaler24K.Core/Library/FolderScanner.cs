using DownScaler24K.Core.Packages;

namespace DownScaler24K.Core.Library;

/// <summary>One mod found in the chosen folder. RelativePath is its path below that folder ("" if the folder is the mod).</summary>
public sealed record FolderPackage(string RelativePath, bool IsLinked, PackageScan Scan);

/// <summary>A chosen folder: either a single mod or a folder with many mods (Community folder, add-on linker library, …).</summary>
public sealed class FolderScan
{
    public required string RootPath { get; init; }
    public required IReadOnlyList<FolderPackage> Packages { get; init; }

    /// <summary>All mods together, for the analysis and the texture list.</summary>
    public required PackageScan Combined { get; init; }

    /// <summary>Mods found in the folder that contain no texture at all (not listed in <see cref="Packages"/>).</summary>
    public IReadOnlyList<string> WithoutTextures { get; init; } = [];

    public bool IsSinglePackage => Packages.Count == 1 && Packages[0].RelativePath.Length == 0;
    /// <summary>Folder name; for a drive root the drive itself ("E:\").</summary>
    public string Name => Path.GetFileName(Path.TrimEndingDirectorySeparator(RootPath)) is { Length: > 0 } name ? name : RootPath;

    private Dictionary<string, FolderPackage>? _byTexture;

    /// <summary>The mod a texture belongs to.</summary>
    public FolderPackage PackageOf(TextureEntry texture)
    {
        _byTexture ??= Packages.SelectMany(p => p.Scan.Textures.Select(t => (t.FullPath, p)))
            .ToDictionary(x => x.FullPath, x => x.p, StringComparer.OrdinalIgnoreCase);
        return _byTexture[texture.FullPath];
    }
}

/// <summary>
/// Reads a chosen folder. If it is a mod itself (manifest.json) it is read as one package; otherwise every mod
/// below it is found (also in category subfolders and through links) and read, so all of them can be reduced
/// in one go.
/// </summary>
public static class FolderScanner
{
    public static FolderScan Scan(string path, IProgress<ScanProgress>? progress = null, CancellationToken cancel = default)
    {
        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));   // keeps "E:\" for a drive (not the drive-relative "E:")
        if (!Directory.Exists(root)) throw new DirectoryNotFoundException($"Ordner nicht gefunden: {path}");

        var found = File.Exists(Path.Combine(root, "manifest.json"))
            ? []
            : LibraryScanner.FindPackages([new LibrarySource(root, Path.GetFileName(root))], cancel).Packages;

        if (found.Count == 0)
        {
            // The folder is a mod (or at least treated as one, the analysis then warns about the missing manifest).
            var single = PackageScanner.Scan(root, progress, cancel);
            return new FolderScan { RootPath = root, Packages = [new FolderPackage("", single.IsLinkedRoot, single)], Combined = single };
        }

        var scans = new PackageScan?[found.Count];
        int done = 0;
        progress?.Report(new ScanProgress(0, found.Count, null, CountsPackages: true));
        try
        {
            Parallel.For(0, found.Count, new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = cancel }, i =>
            {
                try { scans[i] = PackageScanner.Scan(found[i].Path, cancel: cancel); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { scans[i] = null; }
                progress?.Report(new ScanProgress(Interlocked.Increment(ref done), found.Count, found[i].FolderName, CountsPackages: true));
            });
        }
        catch (AggregateException ae)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(ae.Flatten().InnerExceptions[0]);
        }

        var all = found.Select((f, i) => (f, s: scans[i]))
            .Where(x => x.s is not null)
            .Select(x => new FolderPackage(Path.GetRelativePath(root, x.f.Path), x.f.IsLinked, x.s!))
            .OrderBy(p => p.RelativePath, StringComparer.OrdinalIgnoreCase)
            .ToList();
        // Mods without any texture (EFB, sound packs, …) have nothing to reduce and are left out.
        var packages = all.Where(p => p.Scan.Textures.Count > 0).ToList();

        return new FolderScan
        {
            RootPath = root, Packages = packages, Combined = Combine(root, packages),
            WithoutTextures = all.Where(p => p.Scan.Textures.Count == 0).Select(p => p.Scan.Title).ToList(),
        };
    }

    /// <summary>One virtual package with the textures of all mods (for analysis, rules and the texture list).</summary>
    private static PackageScan Combine(string root, IReadOnlyList<FolderPackage> packages) => new()
    {
        RootPath = root,
        FolderName = Path.GetFileName(root),
        Manifest = null,
        Textures = packages.SelectMany(p => p.Scan.Textures).ToList(),
        Thumbnails = packages.SelectMany(p => p.Scan.Thumbnails).ToList(),
        Files = [],
        NestedPackages = packages.SelectMany(p => p.Scan.NestedPackages.Select(n => Path.Combine(p.RelativePath, n))).ToList(),
        SkippedLinks = packages.SelectMany(p => p.Scan.SkippedLinks.Select(n => Path.Combine(p.RelativePath, n))).ToList(),
        OtherFileCount = packages.Sum(p => p.Scan.OtherFileCount),
        TotalBytes = packages.Sum(p => p.Scan.TotalBytes),
        HasLayoutJson = packages.All(p => p.Scan.HasLayoutJson),
        IsLinkedRoot = false,
    };
}
