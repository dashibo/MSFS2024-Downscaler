namespace DownScaler24K.Core.Library;

/// <summary>A folder the user added that contains add-on packages (Community folder, add-on linker library, …).</summary>
public sealed record LibrarySource(string Path, string Name);

/// <summary>A package folder found in a source.</summary>
public sealed record FoundPackage(string Path, string RealPath, bool IsLinked, LibrarySource Source)
{
    public string FolderName => System.IO.Path.GetFileName(Path.TrimEnd('\\'));
}

public sealed record LibraryListing(IReadOnlyList<FoundPackage> Packages);

/// <summary>
/// Finds package folders (folders with a manifest.json) in the folders the user added. Packages may sit
/// directly in a folder or in category subfolders (searched a few levels deep). Every package is listed once;
/// if it is reachable both directly and through a link (e.g. from an add-on linker into the Community folder),
/// the linked entry is kept, because that is the one the simulator loads.
/// </summary>
public static class LibraryScanner
{
    public const int MaxDepth = 4;

    public static LibraryListing FindPackages(IEnumerable<LibrarySource> sources, CancellationToken cancel = default)
    {
        var byReal = new Dictionary<string, FoundPackage>(StringComparer.OrdinalIgnoreCase);
        var order = new List<string>();
        foreach (var source in sources)
        {
            if (!Directory.Exists(source.Path)) continue;
            var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            Walk(source, new DirectoryInfo(source.Path), 0, byReal, order, visited, cancel);
        }
        return new LibraryListing(order.Select(r => byReal[r]).ToList());
    }

    private static void Walk(LibrarySource source, DirectoryInfo dir, int depth, Dictionary<string, FoundPackage> byReal, List<string> order,
        HashSet<string> visited, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        if (!visited.Add(Real(dir))) return; // link loop or second link to the same folder

        List<DirectoryInfo> children;
        try { children = dir.EnumerateDirectories().ToList(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return; }

        foreach (var child in children)
        {
            if (IsDownScalerOutput(child)) continue; // our own copies would otherwise show up as duplicate mods
            string childReal = Real(child);
            if (File.Exists(Path.Combine(child.FullName, "manifest.json")))
            {
                bool linked = child.Attributes.HasFlag(FileAttributes.ReparsePoint)
                              || !string.Equals(childReal, child.FullName.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
                var found = new FoundPackage(child.FullName, childReal, linked, source);
                if (!byReal.TryGetValue(childReal, out var existing)) { byReal[childReal] = found; order.Add(childReal); }
                else if (linked && !existing.IsLinked) byReal[childReal] = found; // prefer the entry the simulator uses
                continue; // never search inside a package
            }
            if (depth + 1 < MaxDepth) Walk(source, child, depth + 1, byReal, order, visited, cancel);
        }
    }

    /// <summary>
    /// A folder made by this app that must never be read in as mods: an output folder (marker or report), an
    /// unfinished temporary one, an add-on mod (zzz-downscaler24k-…), or a backup – its "Originale" folder holds
    /// the saved manifest.json and would otherwise look like a mod whose textures could be "reduced in place".
    /// </summary>
    public static bool IsDownScalerOutput(DirectoryInfo dir) =>
        dir.Name.Contains(".d24k-", StringComparison.OrdinalIgnoreCase)
        || dir.Name.StartsWith(Conversion.PackageWriter.AddOnPrefix, StringComparison.OrdinalIgnoreCase)
        || dir.Name.Equals(Backup.BackupStore.FolderName, StringComparison.OrdinalIgnoreCase)
        || (File.Exists(Path.Combine(dir.FullName, Backup.BackupInfo.FileName)) && !File.Exists(Path.Combine(dir.FullName, "manifest.json")))
        || Conversion.PackageWriter.IsOwnOutput(dir.FullName);

    private static string Real(DirectoryInfo dir)
    {
        try
        {
            if (dir.LinkTarget is not null && dir.ResolveLinkTarget(returnFinalTarget: true) is { } target)
                return Path.GetFullPath(target.FullName).TrimEnd('\\');
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return Path.GetFullPath(dir.FullName).TrimEnd('\\');
    }
}
