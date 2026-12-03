using System.Text.Json;
using System.Text.Json.Serialization;

namespace DownScaler24K.Core.Backup;

public enum BackupState
{
    /// <summary>Replacing was started but not finished (e.g. power loss). Restore puts everything back.</summary>
    InProgress,
    /// <summary>The package was replaced; the originals are in the backup.</summary>
    Complete,
}

/// <summary>One file the replace touched. OriginalSize −1 means the file did not exist before (e.g. a new layout.json).</summary>
public sealed record BackupFile(string RelativePath, long OriginalSize, long NewSize);

/// <summary>Contents of backup.json – everything needed to undo a replace.</summary>
public sealed class BackupInfo
{
    public const string FileName = "backup.json";
    public const string FilesFolder = "Originale";

    public int Version { get; set; } = 1;
    public string PackageRoot { get; set; } = "";
    public string PackageName { get; set; } = "";
    public string Title { get; set; } = "";
    public DateTime Created { get; set; }
    public BackupState State { get; set; }
    public string Rules { get; set; } = "";
    public long BytesBefore { get; set; }
    public long BytesAfter { get; set; }
    public List<BackupFile> Files { get; set; } = [];

    /// <summary>Folder of this backup (not stored, set when loading).</summary>
    [JsonIgnore] public string Directory { get; set; } = "";

    [JsonIgnore] public string FilesDirectory => Path.Combine(Directory, FilesFolder);

    private string? _realPackageRoot;

    /// <summary>The package folder with every link in its path resolved (computed once).</summary>
    [JsonIgnore] public string RealPackageRoot => _realPackageRoot ??= BackupStore.RealPath(PackageRoot);

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public void Save()
    {
        string path = Path.Combine(Directory, FileName);
        string temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(this, Json));
        File.Move(temp, path, overwrite: true);
    }

    public static BackupInfo? Load(string directory)
    {
        string path = Path.Combine(directory, FileName);
        if (!File.Exists(path)) return null;
        try
        {
            var info = JsonSerializer.Deserialize<BackupInfo>(File.ReadAllText(path), Json);
            if (info is null) return null;
            info.Directory = directory;
            return info;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}

/// <summary>Where backups live and how they are found again.</summary>
public static class BackupStore
{
    public const string FolderName = "DownScaler24K_Backup";

    /// <summary>
    /// Backup root on the same drive as the package (so originals are moved, not copied), but never inside the
    /// Community folder: %LOCALAPPDATA%\DownScaler24K\Backups on the system drive, otherwise X:\DownScaler24K_Backup.
    /// </summary>
    public static string DefaultRootFor(string packageRoot)
    {
        string real = RealPath(packageRoot);
        string drive = Path.GetPathRoot(real) ?? real;
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.Equals(Path.GetPathRoot(local), drive, StringComparison.OrdinalIgnoreCase))
            return Path.Combine(local, "DownScaler24K", "Backups");
        return Path.Combine(drive, FolderName);
    }

    /// <summary>Resolves junctions/symlinks (e.g. from an add-on linker) to the real folder.</summary>
    /// <remarks>Links anywhere in the path count (a package inside a linked category folder), not only the last folder.</remarks>
    public static string RealPath(string folder) => RealPath(folder, 0);

    private static string RealPath(string folder, int depth)
    {
        string full = Path.GetFullPath(folder);
        try
        {
            string root = Path.GetPathRoot(full) ?? "";
            string current = root;
            foreach (string part in full[root.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
            {
                current = Path.Combine(current, part);
                var di = new DirectoryInfo(current);
                if (di.Exists && di.LinkTarget is not null && di.ResolveLinkTarget(returnFinalTarget: true) is { } target)
                    current = depth < 8 ? RealPath(target.FullName, depth + 1) : Path.GetFullPath(target.FullName);   // the target may lie behind another link
            }
            return current.Length == 0 ? full : current;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return full; }
    }

    /// <summary>
    /// Deletes a backup for good – the original files in it are lost and the package can no longer be restored.
    /// Only a folder holding backup.json is deleted; the package folder above it goes too once it is empty.
    /// </summary>
    public static void Delete(BackupInfo backup)
    {
        string dir = Path.GetFullPath(backup.Directory).TrimEnd('\\');
        if (!File.Exists(Path.Combine(dir, BackupInfo.FileName)))
            throw new InvalidOperationException($"Das ist kein Backup-Ordner von DownScaler24K: {dir}");
        foreach (var f in new DirectoryInfo(dir).EnumerateFiles("*", SearchOption.AllDirectories))
            if (f.IsReadOnly) f.IsReadOnly = false;
        System.IO.Directory.Delete(dir, recursive: true);
        string? parent = Path.GetDirectoryName(dir);
        if (parent is not null && System.IO.Directory.Exists(parent) && !System.IO.Directory.EnumerateFileSystemEntries(parent).Any())
            System.IO.Directory.Delete(parent);
    }

    /// <summary>All backups below the given roots (each root: &lt;root&gt;\&lt;package&gt;\&lt;timestamp&gt;\backup.json).</summary>
    public static List<BackupInfo> FindAll(IEnumerable<string> roots)
    {
        var result = new List<BackupInfo>();
        foreach (string root in roots.Distinct(StringComparer.OrdinalIgnoreCase).Where(System.IO.Directory.Exists))
        {
            try
            {
                foreach (string pkg in System.IO.Directory.EnumerateDirectories(root))
                    foreach (string dir in System.IO.Directory.EnumerateDirectories(pkg))
                        if (BackupInfo.Load(dir) is { } b) result.Add(b);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return result.OrderByDescending(b => b.Created).ToList();
    }

    /// <summary>The backup that currently holds the originals of this package, if any.</summary>
    public static BackupInfo? ActiveFor(string packageRoot, IEnumerable<string> roots) => ActiveIn(packageRoot, FindAll(roots));

    /// <summary>Like <see cref="ActiveFor"/>, with backups already found (one search for many packages).</summary>
    public static BackupInfo? ActiveIn(string packageRoot, IEnumerable<BackupInfo> backups)
    {
        string real = RealPath(packageRoot).TrimEnd('\\'), full = Path.GetFullPath(packageRoot).TrimEnd('\\');
        bool Same(string a, string b) => string.Equals(a.TrimEnd('\\'), b, StringComparison.OrdinalIgnoreCase);
        return backups.FirstOrDefault(b => Same(Path.GetFullPath(b.PackageRoot), real) || Same(Path.GetFullPath(b.PackageRoot), full))
               // Backups of older versions stored the path as it was opened (links in parent folders not resolved).
               ?? backups.FirstOrDefault(b => Same(b.RealPackageRoot, real));
    }
}
