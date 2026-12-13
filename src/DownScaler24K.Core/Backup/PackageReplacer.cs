using DownScaler24K.Core.Conversion;
using DownScaler24K.Core.Packages;

namespace DownScaler24K.Core.Backup;

public sealed record ReplaceResult(BackupInfo Backup, int Replaced, long TextureBytesBefore, long TextureBytesAfter, string? ReportPath, IReadOnlyList<string> Notes)
{
    /// <summary>Check of the compressed textures in the package after the swap.</summary>
    public CompressionCheckResult Compression { get; init; } = CompressionCheckResult.None;
}

public sealed record RestoreResult(int Restored, IReadOnlyList<string> Skipped, bool BackupRemoved);

/// <summary>Result of "replace without backup".</summary>
public sealed record OverwriteResult(int Replaced, long TextureBytesBefore, long TextureBytesAfter, string? ReportPath, IReadOnlyList<string> Notes)
{
    public CompressionCheckResult Compression { get; init; } = CompressionCheckResult.None;
}

/// <summary>
/// Replaces textures directly in the package. All new files are written and verified first (cancellable);
/// only then the originals are moved into the backup and the new files moved in. If a move fails, everything
/// already moved is put back.
/// </summary>
public static class PackageReplacer
{
    private const string StagingFolder = "_neu";

    public static ReplaceResult Replace(PackageScan scan, IReadOnlyList<TexturePlan> plans, string backupRoot, string rulesText,
        IProgress<ConversionProgress>? progress = null, CancellationToken cancel = default, bool writeReport = true)
    {
        if (SimulatorCheck.Running() is { Count: > 0 } running)
            throw new InvalidOperationException($"{string.Join(", ", running)} läuft. Beende den Simulator, bevor Dateien im Paket ersetzt werden.");
        if (BackupStore.ActiveFor(scan.RootPath, [backupRoot]) is { } existing)
            throw new InvalidOperationException($"Für dieses Paket gibt es schon ein Backup vom {existing.Created:dd.MM.yyyy HH:mm}. Stelle es zuerst wieder her.");

        var reduce = plans.Where(p => p.ChangesFile).ToList();
        if (reduce.Count == 0) throw new InvalidOperationException("Mit diesen Regeln wird keine Textur verkleinert.");

        string dir = Path.Combine(backupRoot, Safe(scan.FolderName), DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss"));
        // Two packages with the same folder name replaced within one second must not share a backup folder.
        for (int n = 2; Directory.Exists(dir); n++)
            dir = Path.Combine(backupRoot, Safe(scan.FolderName), DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss") + "_" + n);

        // The backup must never lie inside the package (e.g. backup folder = the folder that holds the package:
        // <backup>\<package name> would then be the package itself), and the package never inside the backup.
        string realRoot = BackupStore.RealPath(scan.RootPath);
        if (PackageWriter.IsInside(dir, scan.RootPath) || PackageWriter.IsInside(dir, realRoot)
            || PackageWriter.IsInside(scan.RootPath, dir) || PackageWriter.IsInside(realRoot, dir))
            throw new InvalidOperationException($"Der Backup-Ordner „{backupRoot}“ würde das Backup in das Paket selbst legen ({dir}). Wähle einen anderen Backup-Ordner.");

        string staging = Path.Combine(dir, StagingFolder);
        Directory.CreateDirectory(staging);
        long needed = reduce.Sum(p => p.NewBytes) + 64L * 1024 * 1024;
        // On another drive the originals are copied into the backup instead of moved: they need room there too.
        if (!string.Equals(Path.GetPathRoot(Path.GetFullPath(dir)), Path.GetPathRoot(realRoot), StringComparison.OrdinalIgnoreCase))
            needed += reduce.Sum(p => p.Texture.FileLength);
        if (FreeBytes(dir) is long free && free < needed)
        {
            TryDelete(dir);
            TryDeleteIfEmpty(Path.GetDirectoryName(dir));
            throw new IOException("Auf dem Backup-Laufwerk ist nicht genug Platz für die neuen Texturen und die Originale frei.");
        }

        var started = DateTime.Now;
        var changed = new HashSet<string>(reduce.Select(p => p.Texture.RelativePath), StringComparer.OrdinalIgnoreCase);
        var files = new List<BackupFile>();
        string? reportPath = writeReport ? Path.Combine(dir, PackageWriter.ReportFileName) : null;
        List<string> notes;

        // Phase 1: write everything new into the staging folder (can be cancelled, the package is untouched).
        try
        {
            var work = new WorkTracker(progress, reduce.Count, reduce.Sum(p => p.Texture.FileLength));
            work.Report();
            PackageWriter.WriteTextures(reduce, staging, work, cancel);

            foreach (var p in reduce)
                files.Add(new BackupFile(p.Texture.RelativePath, p.Texture.FileLength, new FileInfo(Path.Combine(staging, p.Texture.RelativePath)).Length));

            string layout = PackageWriter.BuildLayout(scan, changed, staging);
            File.WriteAllText(Path.Combine(staging, LayoutJson.FileName), layout, LayoutJson.FileEncoding);
            files.Add(new BackupFile(LayoutJson.FileName, OriginalSize(scan, LayoutJson.FileName), new FileInfo(Path.Combine(staging, LayoutJson.FileName)).Length));

            if (PackageWriter.UpdatedManifest(scan, changed, staging) is { } manifest)
            {
                File.WriteAllText(Path.Combine(staging, "manifest.json"), manifest, LayoutJson.FileEncoding);
                files.Add(new BackupFile("manifest.json", OriginalSize(scan, "manifest.json"), new FileInfo(Path.Combine(staging, "manifest.json")).Length));
            }

            notes = PackageWriter.Notes(scan, plans);
            if (reportPath is not null)
                File.WriteAllText(reportPath, ConversionReport.Build(scan, plans, "Direkt ersetzt, Originale im Backup", scan.RootPath, staging, started, notes),
                System.Text.Encoding.UTF8);
            cancel.ThrowIfCancellationRequested();
        }
        catch
        {
            TryDelete(dir);
            TryDeleteIfEmpty(Path.GetDirectoryName(dir));
            throw;
        }

        if (SimulatorCheck.Running() is { Count: > 0 } runningNow)
        {
            TryDelete(dir);
            TryDeleteIfEmpty(Path.GetDirectoryName(dir));
            throw new InvalidOperationException($"{string.Join(", ", runningNow)} wurde inzwischen gestartet. Es wurde nichts ersetzt.");
        }

        var info = new BackupInfo
        {
            Directory = dir,
            PackageRoot = BackupStore.RealPath(scan.RootPath),
            PackageName = scan.FolderName,
            Title = scan.Title,
            Created = started,
            State = BackupState.InProgress,
            Rules = rulesText,
            BytesBefore = reduce.Sum(p => p.Texture.FileLength),
            BytesAfter = files.Where(f => changed.Contains(f.RelativePath)).Sum(f => f.NewSize),
            Files = files,
        };
        Directory.CreateDirectory(info.FilesDirectory);
        info.Save();

        // Phase 2: swap files. Not cancellable; on any error everything moved so far is put back.
        var swapped = new List<BackupFile>();
        try
        {
            foreach (var f in files)
            {
                string current = Path.Combine(scan.RootPath, f.RelativePath);
                string original = Path.Combine(info.FilesDirectory, f.RelativePath);
                if (File.Exists(current))
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(original)!);
                    File.Move(current, original);
                }
                File.Move(Path.Combine(staging, f.RelativePath), current);
                swapped.Add(f);
            }
        }
        catch (Exception ex)
        {
            foreach (var f in Enumerable.Reverse(swapped)) UndoSwap(scan.RootPath, info.FilesDirectory, f);
            // A failed swap may have moved the original without moving the new file in.
            if (files.Except(swapped).FirstOrDefault() is { } failed && !File.Exists(Path.Combine(scan.RootPath, failed.RelativePath)))
                UndoSwap(scan.RootPath, info.FilesDirectory, failed);

            // Originals that could not be put back (file locked …) are still in the backup: never delete them.
            // The backup stays, reduced to these files, so "restore" can finish the job later.
            // The same goes for a file the replace created (a new layout.json) that could not be removed again.
            var stuck = files.Where(f => File.Exists(Path.Combine(info.FilesDirectory, f.RelativePath))
                                         || (f.OriginalSize < 0 && swapped.Contains(f) && File.Exists(Path.Combine(scan.RootPath, f.RelativePath)))).ToList();
            if (stuck.Count == 0)
            {
                TryDelete(dir);
                TryDeleteIfEmpty(Path.GetDirectoryName(dir));
                throw;
            }
            try
            {
                info.Files = stuck;
                info.Save();
            }
            catch (Exception saveError) when (saveError is IOException or UnauthorizedAccessException) { }   // the full list written before stays valid
            TryDelete(staging);
            throw new IOException($"{ex.Message} {stuck.Count} Originaldatei(en) konnten nicht zurückgelegt werden. Sie liegen sicher im Backup {dir} – stelle es über die Seite „Backups“ wieder her.", ex);
        }

        info.State = BackupState.Complete;
        info.Save();
        TryDelete(staging);
        return new ReplaceResult(info, reduce.Count, info.BytesBefore, info.BytesAfter, reportPath, notes)
        {
            Compression = CompressionCheck.Run(reduce, scan.RootPath),   // the files now in the package
        };
    }

    /// <summary>Hidden folder inside the package that holds the new files while they are written ("replace without backup").</summary>
    public const string OverwriteStagingFolder = ".downscaler24k-neu";

    /// <summary>
    /// Replaces textures directly in the package <b>without a backup</b> – the originals are gone afterwards.
    /// All new files are written and verified first in a hidden folder inside the package (same drive, so the swap is
    /// a rename; cancellable, the package stays untouched). Then each original is replaced in one step, and
    /// layout.json / manifest.json follow. If a replace fails half-way, the files replaced so far stay (there is no
    /// copy to go back to), the rest stays original and layout.json is written to match what is really in the package.
    /// </summary>
    public static OverwriteResult Overwrite(PackageScan scan, IReadOnlyList<TexturePlan> plans, string rulesText,
        IProgress<ConversionProgress>? progress = null, CancellationToken cancel = default, bool writeReport = true,
        IEnumerable<string>? knownBackupRoots = null)
    {
        if (SimulatorCheck.Running() is { Count: > 0 } running)
            throw new InvalidOperationException($"{string.Join(", ", running)} läuft. Beende den Simulator, bevor Dateien im Paket überschrieben werden.");
        // An existing backup would no longer match the package (restoring would skip every overwritten file).
        if (knownBackupRoots is not null && BackupStore.ActiveFor(scan.RootPath, knownBackupRoots) is { } existing)
            throw new InvalidOperationException($"Für dieses Paket gibt es ein Backup vom {existing.Created:dd.MM.yyyy HH:mm}. Stelle es zuerst wieder her.");

        var reduce = plans.Where(p => p.ChangesFile).ToList();
        if (reduce.Count == 0) throw new InvalidOperationException("Mit diesen Regeln wird keine Textur verkleinert.");

        string staging = Path.Combine(scan.RootPath, OverwriteStagingFolder);
        TryDelete(staging);   // left over from an earlier run that was killed
        long needed = reduce.Sum(p => p.NewBytes) + 64L * 1024 * 1024;
        if (FreeBytes(scan.RootPath) is long free && free < needed)
            throw new IOException("Auf dem Laufwerk des Pakets ist nicht genug Platz für die neuen Texturen frei.");

        var started = DateTime.Now;
        var changed = new HashSet<string>(reduce.Select(p => p.Texture.RelativePath), StringComparer.OrdinalIgnoreCase);
        List<string> notes;
        string? report = null;

        // Phase 1: write and verify everything new (cancellable, the package itself is untouched).
        try
        {
            var dirInfo = Directory.CreateDirectory(staging);
            dirInfo.Attributes |= FileAttributes.Hidden;
            var work = new WorkTracker(progress, reduce.Count, reduce.Sum(p => p.Texture.FileLength));
            work.Report();
            PackageWriter.WriteTextures(reduce, staging, work, cancel);
            notes = PackageWriter.Notes(scan, plans);
            if (writeReport)
                report = ConversionReport.Build(scan, plans, "Direkt überschrieben, ohne Backup", scan.RootPath, staging, started, notes);
            cancel.ThrowIfCancellationRequested();
        }
        catch
        {
            TryDelete(staging);
            throw;
        }

        if (SimulatorCheck.Running() is { Count: > 0 } runningNow)
        {
            TryDelete(staging);
            throw new InvalidOperationException($"{string.Join(", ", runningNow)} wurde inzwischen gestartet. Es wurde nichts überschrieben.");
        }

        long before = reduce.Sum(p => p.Texture.FileLength);
        long after = reduce.Sum(p => new FileInfo(Path.Combine(staging, p.Texture.RelativePath)).Length);

        // Phase 2: replace the originals, one file at a time (each replace is a single rename). Not cancellable.
        var swapped = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        Exception? failure = null;
        foreach (var p in reduce)
        {
            string target = Path.Combine(scan.RootPath, p.Texture.RelativePath);
            try
            {
                var existingFile = new FileInfo(target);
                if (existingFile.Exists && existingFile.IsReadOnly) existingFile.IsReadOnly = false;
                File.Move(Path.Combine(staging, p.Texture.RelativePath), target, overwrite: true);
                swapped.Add(p.Texture.RelativePath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                failure = ex;
                break;
            }
        }

        // layout.json and manifest.json describe what is really in the package now (all, or the part that was replaced).
        if (swapped.Count > 0)
        {
            WriteReplacing(Path.Combine(scan.RootPath, LayoutJson.FileName), PackageWriter.BuildLayout(scan, swapped, scan.RootPath));
            if (PackageWriter.UpdatedManifest(scan, swapped, scan.RootPath) is { } manifest)
                WriteReplacing(Path.Combine(scan.RootPath, "manifest.json"), manifest);
        }
        TryDelete(staging);

        if (failure is not null)
            throw new IOException($"{failure.Message} {swapped.Count} von {reduce.Count} Texturen wurden überschrieben, die übrigen sind unverändert. "
                + "layout.json passt zum jetzigen Stand.", failure);

        string? reportPath = null;
        if (report is not null)
        {
            // Next to the package (never inside it: the simulator would see an unknown file in the package folder).
            string? parent = Path.GetDirectoryName(Path.GetFullPath(scan.RootPath).TrimEnd('\\'));
            if (parent is not null)
            {
                reportPath = Path.Combine(parent, $"{Safe(scan.FolderName)} - {PackageWriter.ReportFileName}");
                try { File.WriteAllText(reportPath, report, System.Text.Encoding.UTF8); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { reportPath = null; }
            }
        }

        return new OverwriteResult(reduce.Count, before, after, reportPath, notes)
        {
            Compression = CompressionCheck.Run(reduce, scan.RootPath),
        };
    }

    /// <summary>Writes a small text file next to the target first and then replaces the target in one step.</summary>
    private static void WriteReplacing(string path, string content)
    {
        string temp = path + ".d24k.tmp";
        File.WriteAllText(temp, content, LayoutJson.FileEncoding);
        var existing = new FileInfo(path);
        if (existing.Exists && existing.IsReadOnly) existing.IsReadOnly = false;
        File.Move(temp, path, overwrite: true);
    }

    /// <summary>
    /// Puts the originals back. Files that were changed after the replace (e.g. by an add-on update) are left alone
    /// and stay in the backup; the backup folder is removed only when everything was restored.
    /// </summary>
    public static RestoreResult Restore(BackupInfo backup)
    {
        if (SimulatorCheck.Running() is { Count: > 0 } running)
            throw new InvalidOperationException($"{string.Join(", ", running)} läuft. Beende den Simulator, bevor das Paket wiederhergestellt wird.");
        if (!Directory.Exists(backup.PackageRoot))
            throw new DirectoryNotFoundException($"Das Paket wurde nicht gefunden: {backup.PackageRoot}");

        var skipped = new List<string>();
        var remaining = new List<BackupFile>();
        int restored = 0;
        foreach (var f in backup.Files)
        {
            string current = Path.Combine(backup.PackageRoot, f.RelativePath);
            string original = Path.Combine(backup.FilesDirectory, f.RelativePath);
            bool currentIsOurs = File.Exists(current) && new FileInfo(current).Length == f.NewSize;

            if (File.Exists(current) && !currentIsOurs && File.Exists(original))
            {
                // Changed since the replace (add-on update?) – do not overwrite it with an old original.
                skipped.Add(f.RelativePath);
                remaining.Add(f);
                continue;
            }
            if (File.Exists(original))
            {
                if (File.Exists(current)) File.Delete(current);
                File.Move(original, current);
                restored++;
            }
            else if (f.OriginalSize < 0 && currentIsOurs)
            {
                File.Delete(current); // created by the replace (e.g. a new layout.json)
                restored++;
            }
        }

        if (remaining.Count == 0)
        {
            TryDelete(backup.Directory);
            TryDeleteIfEmpty(Path.GetDirectoryName(backup.Directory));
            return new RestoreResult(restored, skipped, BackupRemoved: true);
        }
        backup.Files = remaining;
        backup.Save();
        return new RestoreResult(restored, skipped, BackupRemoved: false);
    }

    private static void UndoSwap(string root, string filesDir, BackupFile f)
    {
        string current = Path.Combine(root, f.RelativePath);
        string original = Path.Combine(filesDir, f.RelativePath);
        try
        {
            if (File.Exists(current)) File.Delete(current);
            if (File.Exists(original)) File.Move(original, current);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static long OriginalSize(PackageScan scan, string rel) =>
        scan.Files.FirstOrDefault(f => f.RelativePath.Equals(rel, StringComparison.OrdinalIgnoreCase))?.Length ?? -1;

    private static long? FreeBytes(string path)
    {
        try { return new DriveInfo(Path.GetPathRoot(Path.GetFullPath(path))!).AvailableFreeSpace; }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException) { return null; }
    }

    private static string Safe(string name) => string.Concat(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));

    private static void TryDelete(string dir)
    {
        try { if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static void TryDeleteIfEmpty(string? dir)
    {
        try { if (dir is not null && Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any()) Directory.Delete(dir); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}

/// <summary>Detects a running MSFS 2020 or MSFS 2024 (their files are locked while the simulator runs).</summary>
public static class SimulatorCheck
{
    /// <summary>Process names: MSFS 2020 = FlightSimulator.exe, MSFS 2024 = FlightSimulator2024.exe.</summary>
    private static readonly (string Process, string Name)[] Known = [("FlightSimulator", "MSFS 2020"), ("FlightSimulator2024", "MSFS 2024")];

    /// <summary>For tests: replaces the real process check.</summary>
    public static Func<IReadOnlyList<string>>? Override { get; set; }

    public static IReadOnlyList<string> Running()
    {
        if (Override is { } o) return o();
        var result = new List<string>();
        foreach (var (process, name) in Known)
        {
            var found = System.Diagnostics.Process.GetProcessesByName(process);
            if (found.Length > 0) result.Add(name);
            foreach (var p in found) p.Dispose();
        }
        return result;
    }
}
