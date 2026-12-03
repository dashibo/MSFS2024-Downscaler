using System.Text.RegularExpressions;
using DownScaler24K.Core.Imaging;
using DownScaler24K.Core.Packages;
using DownScaler24K.Core.Textures;

namespace DownScaler24K.Core.Conversion;

public enum OutputContent
{
    /// <summary>The whole package, ready to replace the original in the Community folder.</summary>
    CompletePackage,
    /// <summary>
    /// A separate add-on mod next to the original: only the changed textures with their .json/.FLAGS sidecars,
    /// its own layout.json (only its files) and manifest.json (depends on the original, loads after it).
    /// </summary>
    AddOnMod,
}

/// <summary>WriteReport: also save a text report (for troubleshooting).</summary>
public sealed record ConversionOptions(string OutputParent, OutputContent Content, bool OverwriteExisting = false, bool WriteReport = true);

/// <summary>One package of a run; RelativeOutput is its path below converted_&lt;Name&gt;\&lt;Name&gt; ("" for a single package).</summary>
public sealed record PackageJob(PackageScan Scan, IReadOnlyList<TexturePlan> Plans, string RelativeOutput);

/// <summary>Progress in files and in bytes (source size of the files handled), so many tiny files do not distort the percentage.</summary>
/// <remarks>BytesDone includes the part already done of the files in work. CurrentFile and ActiveFiles are full source paths.</remarks>
public readonly record struct ConversionProgress(int Done, int Total, string? CurrentFile, long BytesDone = 0, long BytesTotal = 0)
{
    public double Fraction => BytesTotal > 0 ? Math.Min(1, (double)BytesDone / BytesTotal) : Total > 0 ? (double)Done / Total : 0;

    /// <summary>Files being worked on right now (several textures run side by side); empty between files.</summary>
    public IReadOnlyList<string> ActiveFiles { get; init; } = [];
}

public sealed record ConversionResult(
    string OutputRoot,
    string PackageDirectory,
    int Reduced,
    int CopiedUnchanged,
    long TextureBytesBefore,
    long TextureBytesAfter,
    string? ReportPath,
    IReadOnlyList<string> Notes)
{
    /// <summary>Check of the compressed textures at their final place.</summary>
    public CompressionCheckResult Compression { get; init; } = CompressionCheckResult.None;
}

/// <summary>What the UI must know before starting a run.</summary>
public sealed record OutputCheck(
    string OutputRoot,
    string PackageDirectory,
    bool Exists,
    bool ExistsFromDownScaler,
    bool InsideSource,
    bool LooksLikeCommunityFolder,
    long RequiredBytes,
    long? FreeBytes)
{
    public bool EnoughSpace => FreeBytes is null || FreeBytes.Value > RequiredBytes + 64L * 1024 * 1024;
}

/// <summary>Writes the converted package as a copy: converted_&lt;Name&gt;\&lt;Name&gt;\… with the original folder structure.</summary>
public static partial class PackageWriter
{
    public const string Prefix = "converted_";
    public const string ReportFileName = "DownScaler24K-Bericht.txt";

    /// <summary>Small file that marks an output folder as written by DownScaler24K (reports are optional).</summary>
    public const string MarkerFileName = ".downscaler24k";

    /// <summary>True when the folder was written by DownScaler24K (marker, or the report of older versions).</summary>
    public static bool IsOwnOutput(string dir) =>
        File.Exists(Path.Combine(dir, MarkerFileName)) || File.Exists(Path.Combine(dir, ReportFileName));

    private static void WriteMarker(string dir) =>
        File.WriteAllText(Path.Combine(dir, MarkerFileName), "Von DownScaler24K erzeugt." + Environment.NewLine, System.Text.Encoding.UTF8);
    private const int Parallelism = 3;

    public static string OutputRootFor(PackageScan scan, string outputParent) =>
        Path.Combine(Path.GetFullPath(outputParent), Prefix + scan.FolderName);

    // ---- Add-on mod ----

    /// <summary>Folder name of the add-on mod; "zzz-" keeps it after the original also where packages load by name.</summary>
    public static string AddOnFolderName(string packageFolderName) => AddOnPrefix + packageFolderName;

    /// <summary>Folder name prefix of add-on mods made by this app (they are never read in as mods themselves).</summary>
    public const string AddOnPrefix = "zzz-downscaler24k-";

    /// <summary>Name of the package folder inside converted_&lt;Name&gt; (a single package).</summary>
    public static string PackageFolderName(string rootName, OutputContent content) =>
        content == OutputContent.AddOnMod ? AddOnFolderName(rootName) : rootName;

    /// <summary>Relative output folder of a job: for an add-on mod the last folder gets the add-on name.</summary>
    private static string JobFolder(PackageJob job, OutputContent content)
    {
        if (content != OutputContent.AddOnMod || string.IsNullOrEmpty(job.RelativeOutput)) return job.RelativeOutput;
        string? parent = Path.GetDirectoryName(job.RelativeOutput);
        string name = AddOnFolderName(Path.GetFileName(job.RelativeOutput));
        return string.IsNullOrEmpty(parent) ? name : Path.Combine(parent, name);
    }

    private static string Describe(OutputContent content) =>
        content == OutputContent.CompletePackage ? "Komplettes Paket" : "Zusatz-Mod (nur geänderte Texturen, eigenes manifest.json/layout.json)";

    public static OutputCheck Check(PackageScan scan, IReadOnlyList<TexturePlan> plans, ConversionOptions options) =>
        CheckAll(scan.FolderName, scan.RootPath, [new PackageJob(scan, plans, "")], options);

    /// <summary>Checks the output for one or many packages that share one converted_&lt;Name&gt; folder.</summary>
    public static OutputCheck CheckAll(string rootName, string sourceRoot, IReadOnlyList<PackageJob> jobs, ConversionOptions options)
    {
        string root = Path.Combine(Path.GetFullPath(options.OutputParent), Prefix + rootName);
        string pkg = Path.Combine(root, InnerName(rootName, jobs, options.Content));
        bool exists = Directory.Exists(root);
        long required = 0;
        foreach (var job in jobs)
        {
            long savings = job.Plans.Where(p => p.ChangesFile).Sum(p => p.Savings);
            required += options.Content == OutputContent.CompletePackage
                ? job.Scan.TotalBytes - savings
                : job.Plans.Where(p => p.ChangesFile).Sum(p => p.NewBytes) + 1024 * 1024;
        }
        long? free = null;
        try { free = new DriveInfo(Path.GetPathRoot(root)!).AvailableFreeSpace; }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException) { }

        bool inside = IsInside(root, sourceRoot) || IsInside(sourceRoot, root)
                      || jobs.Any(j => IsInside(root, j.Scan.RootPath) || IsInside(j.Scan.RootPath, root));
        return new OutputCheck(root, pkg, exists, exists && IsOwnOutput(root), inside,
            root.Split(Path.DirectorySeparatorChar).Any(p => p.Equals("Community", StringComparison.OrdinalIgnoreCase)),
            required, free);
    }

    public static ConversionResult Write(PackageScan scan, IReadOnlyList<TexturePlan> plans, ConversionOptions options,
        IProgress<ConversionProgress>? progress = null, CancellationToken cancel = default) =>
        WriteAll(scan.FolderName, scan.RootPath, [new PackageJob(scan, plans, "")], options, progress, cancel);

    /// <summary>
    /// Writes one or many packages as a copy: converted_&lt;Name&gt;\&lt;Name&gt;\&lt;relative path of each package&gt;\…
    /// with the original folder structure. Everything is written to a temporary folder first and only moved
    /// into place when all packages are complete.
    /// </summary>
    public static ConversionResult WriteAll(string rootName, string sourceRoot, IReadOnlyList<PackageJob> jobs, ConversionOptions options,
        IProgress<ConversionProgress>? progress = null, CancellationToken cancel = default)
    {
        var check = CheckAll(rootName, sourceRoot, jobs, options);
        if (check.InsideSource) throw new InvalidOperationException("Der Ausgabeordner darf nicht im Paket liegen.");
        if (check.Exists && !options.OverwriteExisting) throw new IOException($"Der Ausgabeordner existiert bereits: {check.OutputRoot}");
        if (check.Exists && !check.ExistsFromDownScaler)
            throw new IOException($"Der Ausgabeordner existiert bereits und stammt nicht von DownScaler24K. Er wird nicht überschrieben: {check.OutputRoot}");
        if (!check.EnoughSpace) throw new IOException("Auf dem Ziellaufwerk ist nicht genug Platz frei.");

        string tempRoot = check.OutputRoot + ".d24k-" + Guid.NewGuid().ToString("N")[..8];
        string tempBase = Path.Combine(tempRoot, InnerName(rootName, jobs, options.Content));
        var started = DateTime.Now;
        string content = Describe(options.Content);

        try
        {
            var work = new WorkTracker(progress, jobs.Sum(j => CountWork(j, options.Content)), jobs.Sum(j => BytesOfWork(j, options.Content)));
            work.Report();

            var report = new System.Text.StringBuilder();
            var notes = new List<string>();
            int reduced = 0, unchanged = 0;
            long before = 0, after = 0;
            foreach (var job in jobs)
            {
                cancel.ThrowIfCancellationRequested();
                string rel = JobFolder(job, options.Content);
                string tempPkg = string.IsNullOrEmpty(rel) ? tempBase : Path.Combine(tempBase, rel);
                string finalPkg = string.IsNullOrEmpty(rel) ? check.PackageDirectory : Path.Combine(check.PackageDirectory, rel);
                var r = WritePackageInto(job.Scan, job.Plans, options.Content, tempPkg, work, cancel);
                reduced += r.Reduced; unchanged += job.Plans.Count - r.Reduced; before += r.Before; after += r.After;
                var jobNotes = Notes(job.Scan, job.Plans);
                notes.AddRange(jobs.Count == 1 ? jobNotes : jobNotes.Select(n => $"{job.Scan.Title}: {n}"));
                if (report.Length > 0) report.AppendLine().AppendLine(new string('#', 60)).AppendLine();
                report.Append(ConversionReport.Build(job.Scan, job.Plans, content, finalPkg, tempPkg, started, jobNotes));
            }
            WriteMarker(tempRoot);
            if (options.WriteReport) File.WriteAllText(Path.Combine(tempRoot, ReportFileName), report.ToString(), System.Text.Encoding.UTF8);

            cancel.ThrowIfCancellationRequested();
            MoveIntoPlace(tempRoot, check.OutputRoot);

            var compression = CompressionCheckResult.None;
            foreach (var job in jobs)
            {
                string rel = JobFolder(job, options.Content);
                compression = compression.Add(CompressionCheck.Run(job.Plans, string.IsNullOrEmpty(rel) ? check.PackageDirectory : Path.Combine(check.PackageDirectory, rel)));
            }
            return new ConversionResult(check.OutputRoot, check.PackageDirectory, reduced, unchanged,
                before, after, options.WriteReport ? Path.Combine(check.OutputRoot, ReportFileName) : null, notes) { Compression = compression };
        }
        catch (AggregateException ae)
        {
            TryDeleteDirectory(tempRoot);
            // Parallel.ForEach wraps the first real error; pass that on unchanged.
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(ae.Flatten().InnerExceptions[0]);
            throw;
        }
        catch
        {
            TryDeleteDirectory(tempRoot);
            throw;
        }
    }

    // ---- Many mods: one output folder "converted" with every mod under its original name ----

    /// <summary>Default name of the output folder inside the chosen folder.</summary>
    public const string CollectionFolder = "converted";

    /// <summary>Folder with the reports, inside the output folder (outside every mod).</summary>
    public const string ReportsFolder = "_DownScaler24K-Berichte";

    /// <summary>Folder of one mod in the output folder: its relative path, for an add-on mod with the add-on name.</summary>
    public static string CollectionTarget(string outputRoot, PackageJob job, OutputContent content = OutputContent.CompletePackage)
    {
        var withPath = string.IsNullOrEmpty(job.RelativeOutput) ? job with { RelativeOutput = job.Scan.FolderName } : job;
        return Path.Combine(outputRoot, JobFolder(withPath, content));
    }

    private static string InnerName(string rootName, IReadOnlyList<PackageJob> jobs, OutputContent content) =>
        jobs.All(j => string.IsNullOrEmpty(j.RelativeOutput)) ? PackageFolderName(rootName, content) : rootName;

    /// <summary>True when the folder was made by DownScaler24K (it holds our report).</summary>
    public static bool IsOwnCollection(string outputRoot) => IsOwnOutput(outputRoot);

    /// <summary>Check for one mod written into &lt;outputRoot&gt;\&lt;relative path&gt;.</summary>
    public static OutputCheck CheckInto(string outputRoot, PackageJob job, OutputContent content)
    {
        string root = Path.GetFullPath(outputRoot);
        string target = CollectionTarget(root, job, content);
        bool exists = Directory.Exists(target);
        bool rootIsOurs = IsOwnCollection(root);
        bool foreignRoot = Directory.Exists(root) && !rootIsOurs && Directory.EnumerateFileSystemEntries(root).Any();
        long savings = job.Plans.Where(p => p.ChangesFile).Sum(p => p.Savings);
        long required = content == OutputContent.CompletePackage
            ? job.Scan.TotalBytes - savings
            : job.Plans.Where(p => p.ChangesFile).Sum(p => p.NewBytes) + 1024 * 1024;
        long? free = null;
        try { free = new DriveInfo(Path.GetPathRoot(root)!).AvailableFreeSpace; }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException) { }
        string real = Backup.BackupStore.RealPath(job.Scan.RootPath);
        bool inside = IsInside(target, job.Scan.RootPath) || IsInside(job.Scan.RootPath, target) || IsInside(target, real) || IsInside(real, target);
        return new OutputCheck(root, target, exists || foreignRoot, (exists || foreignRoot) && rootIsOurs, inside,
            root.Split(Path.DirectorySeparatorChar).Any(p => p.StartsWith("Community", StringComparison.OrdinalIgnoreCase)),
            required, free);
    }

    /// <summary>
    /// Writes one mod into &lt;outputRoot&gt;\&lt;relative path&gt; under its original name. The mod is written to a
    /// temporary folder first and moved into place when complete; other mods in the output folder stay untouched.
    /// </summary>
    public static ConversionResult WriteInto(string outputRoot, PackageJob job, ConversionOptions options,
        IProgress<ConversionProgress>? progress = null, CancellationToken cancel = default)
    {
        var check = CheckInto(outputRoot, job, options.Content);
        if (check.InsideSource) throw new InvalidOperationException("Der Ausgabeordner darf nicht im Mod liegen.");
        if (check.Exists && !check.ExistsFromDownScaler)
            throw new IOException($"Der Ausgabeordner existiert bereits und stammt nicht von DownScaler24K. Er wird nicht überschrieben: {check.OutputRoot}");
        if (check.Exists && !options.OverwriteExisting) throw new IOException($"Der Ausgabeordner existiert bereits: {check.PackageDirectory}");
        if (!check.EnoughSpace) throw new IOException("Auf dem Ziellaufwerk ist nicht genug Platz frei.");

        string root = check.OutputRoot;
        Directory.CreateDirectory(root);
        if (!IsOwnOutput(root)) WriteMarker(root);

        string temp = Path.Combine(root, ".d24k-" + Guid.NewGuid().ToString("N")[..8]);
        var started = DateTime.Now;
        string content = Describe(options.Content);
        try
        {
            var work = new WorkTracker(progress, CountWork(job, options.Content), BytesOfWork(job, options.Content));
            work.Report();

            var r = WritePackageInto(job.Scan, job.Plans, options.Content, temp, work, cancel);
            var notes = Notes(job.Scan, job.Plans);
            string? report = null;
            if (options.WriteReport)
            {
                string reports = Path.Combine(root, ReportsFolder);
                Directory.CreateDirectory(reports);
                report = Path.Combine(reports, (string.IsNullOrEmpty(job.RelativeOutput) ? job.Scan.FolderName : job.RelativeOutput).Replace(Path.DirectorySeparatorChar, '_') + ".txt");
                File.WriteAllText(report, ConversionReport.Build(job.Scan, job.Plans, content, check.PackageDirectory, temp, started, notes), System.Text.Encoding.UTF8);
            }

            cancel.ThrowIfCancellationRequested();
            Directory.CreateDirectory(Path.GetDirectoryName(check.PackageDirectory)!);
            MoveIntoPlace(temp, check.PackageDirectory);
            return new ConversionResult(root, check.PackageDirectory, r.Reduced, job.Plans.Count - r.Reduced, r.Before, r.After, report, notes)
            {
                Compression = CompressionCheck.Run(job.Plans, check.PackageDirectory),
            };
        }
        catch (AggregateException ae)
        {
            TryDeleteDirectory(temp);
            RemoveIfOnlyMarker(root);
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(ae.Flatten().InnerExceptions[0]);
            throw;
        }
        catch
        {
            TryDeleteDirectory(temp);
            RemoveIfOnlyMarker(root);
            throw;
        }
    }

    /// <summary>
    /// A cancelled or failed first mod must not leave an output folder that holds nothing but our marker:
    /// the next run would be refused because "the output folder already exists".
    /// </summary>
    private static void RemoveIfOnlyMarker(string root)
    {
        try
        {
            if (!Directory.Exists(root)) return;
            var entries = Directory.EnumerateFileSystemEntries(root).Take(2).ToList();
            if (entries.Count == 0 || (entries.Count == 1 && Path.GetFileName(entries[0]).Equals(MarkerFileName, StringComparison.OrdinalIgnoreCase)))
                Directory.Delete(root, recursive: true);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    /// <summary>
    /// Moves a finished temporary folder to its final place. An existing folder there is first renamed aside and
    /// only deleted once the new one is in place – so a locked or read-only file can never leave a half-deleted
    /// old result and a lost new one.
    /// </summary>
    private static void MoveIntoPlace(string temp, string final)
    {
        string? aside = null;
        if (Directory.Exists(final))
        {
            aside = final + ".d24k-alt-" + Guid.NewGuid().ToString("N")[..8];
            Directory.Move(final, aside);
        }
        try { Directory.Move(temp, final); }
        catch
        {
            if (aside is not null && !Directory.Exists(final)) Directory.Move(aside, final);   // put the old result back
            throw;
        }
        if (aside is null) return;
        try
        {
            foreach (var f in new DirectoryInfo(aside).EnumerateFiles("*", SearchOption.AllDirectories))
                if (f.IsReadOnly) f.IsReadOnly = false;
            Directory.Delete(aside, recursive: true);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    /// <summary>Source bytes handled for a job (changed textures plus copied files), for the progress in percent.</summary>
    private static long BytesOfWork(PackageJob job, OutputContent content) =>
        job.Plans.Where(p => p.ChangesFile).Sum(p => p.Texture.FileLength) + CopiedFiles(job.Scan, job.Plans, content).Sum(f => f.Length);

    private static int CountWork(PackageJob job, OutputContent content) =>
        job.Plans.Count(p => p.ChangesFile) + CopiedFiles(job.Scan, job.Plans, content).Count;

    /// <summary>
    /// Files copied unchanged: the whole rest of the package (complete package), or for an add-on mod the
    /// sidecars of the changed textures (&lt;texture&gt;.json and, for MSFS 2020, &lt;texture&gt;.FLAGS). Without the
    /// .json the simulator can show the overriding texture as a magenta checkerboard.
    /// </summary>
    private static List<PackageFile> CopiedFiles(PackageScan scan, IReadOnlyList<TexturePlan> plans, OutputContent content)
    {
        var changing = plans.Where(p => p.ChangesFile).Select(p => p.Texture.RelativePath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (content == OutputContent.CompletePackage)
            return scan.Files.Where(f => !changing.Contains(f.RelativePath) && !IsLayout(f.RelativePath)).ToList();
        return scan.Files.Where(f => IsSidecarOf(f.RelativePath, changing)).ToList();
    }

    private static bool IsSidecarOf(string rel, ISet<string> textures)
    {
        foreach (string ext in (string[])[".json", ".FLAGS"])
            if (rel.EndsWith(ext, StringComparison.OrdinalIgnoreCase) && textures.Contains(rel[..^ext.Length])) return true;
        return false;
    }

    private sealed record PackageWritten(int Reduced, long Before, long After);

    /// <summary>Writes one package (textures, copies, layout.json, manifest.json) into <paramref name="targetPkg"/>.</summary>
    private static PackageWritten WritePackageInto(PackageScan scan, IReadOnlyList<TexturePlan> plans, OutputContent content, string targetPkg,
        WorkTracker work, CancellationToken cancel)
    {
        Directory.CreateDirectory(targetPkg);
        var reduce = plans.Where(p => p.ChangesFile).ToList();
        var copies = CopiedFiles(scan, plans, content);

        WriteTextures(reduce, targetPkg, work, cancel);

        foreach (var f in copies)
        {
            cancel.ThrowIfCancellationRequested();
            string src = Path.Combine(scan.RootPath, f.RelativePath);
            string dst = Path.Combine(targetPkg, f.RelativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
            File.Copy(src, dst, overwrite: false);
            var copied = new FileInfo(dst);
            if (copied.Length != f.Length) throw new IOException($"Kopie unvollständig: {f.RelativePath}");
            // A read-only original (manifest.json …) must not make the copy unwritable or undeletable.
            if (copied.IsReadOnly) copied.IsReadOnly = false;
            work.Finish(src, f.Length);
        }

        var changed = new HashSet<string>(reduce.Select(p => p.Texture.RelativePath), StringComparer.OrdinalIgnoreCase);
        if (content == OutputContent.AddOnMod)
        {
            // The add-on describes only its own files and depends on the original, which stays installed.
            var own = Directory.EnumerateFiles(targetPkg, "*", SearchOption.AllDirectories)
                .Select(f => new FileInfo(f))
                .Select(fi => (Path: Path.GetRelativePath(targetPkg, fi.FullName), Size: fi.Length, LastWriteUtc: fi.LastWriteTimeUtc))
                .ToList();
            File.WriteAllText(Path.Combine(targetPkg, LayoutJson.FileName), LayoutJson.Build(null, own, new HashSet<string>()), LayoutJson.FileEncoding);
            File.WriteAllText(Path.Combine(targetPkg, "manifest.json"), AddOnManifest(scan, own.Sum(f => f.Size)), LayoutJson.FileEncoding);
        }
        else
        {
            // layout.json and manifest.json describe the package with the new texture sizes.
            File.WriteAllText(Path.Combine(targetPkg, LayoutJson.FileName), BuildLayout(scan, changed, targetPkg), LayoutJson.FileEncoding);
            if (UpdatedManifest(scan, changed, targetPkg) is { } manifest)
                File.WriteAllText(Path.Combine(targetPkg, "manifest.json"), manifest, LayoutJson.FileEncoding);
        }

        long before = plans.Sum(p => p.Texture.FileLength);
        long after = plans.Sum(p => p.ChangesFile ? new FileInfo(Path.Combine(targetPkg, p.Texture.RelativePath)).Length : p.Texture.FileLength);
        return new PackageWritten(reduce.Count, before, after);
    }

    /// <summary>Writes all changing textures below <paramref name="targetDir"/> (same relative paths). Each file is verified.</summary>
    internal static void WriteTextures(IReadOnlyList<TexturePlan> reduce, string targetDir, WorkTracker work, CancellationToken cancel)
    {
        try { WriteTexturesParallel(reduce, targetDir, work, cancel); }
        catch (AggregateException ae)
        {
            // Parallel.ForEach wraps the first real error; pass that on unchanged.
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(ae.Flatten().InnerExceptions[0]);
        }
    }

    private static void WriteTexturesParallel(IReadOnlyList<TexturePlan> reduce, string targetDir, WorkTracker work, CancellationToken cancel)
    {
        // Verified mip copies, a few at a time …
        Parallel.ForEach(reduce.Where(p => p.IsLossless), new ParallelOptions { MaxDegreeOfParallelism = Parallelism, CancellationToken = cancel }, plan =>
            Guarded(plan, work, cancel, (token, _) =>
                TextureFile.WriteFromLevel(plan.Texture.Info!, plan.FirstLevel, Path.Combine(targetDir, plan.Texture.RelativePath), token)));
        // … then re-encoded textures; the BC encoder itself uses all cores, so only two run side by side.
        Parallel.ForEach(reduce.Where(p => p.ChangesFile && !p.IsLossless), new ParallelOptions { MaxDegreeOfParallelism = 2, CancellationToken = cancel }, plan =>
            Guarded(plan, work, cancel, (token, step) =>
                TextureTranscoder.Write(ConversionPlanner.RequestFor(plan), Path.Combine(targetDir, plan.Texture.RelativePath), token, step)));
    }

    /// <summary>One texture under the watchdog, with its progress (0–1) shown as part of its source size.</summary>
    private static void Guarded(TexturePlan plan, WorkTracker work, CancellationToken cancel, Action<CancellationToken, Action<double>> write)
    {
        string path = plan.Texture.FullPath;
        long size = plan.Texture.FileLength;
        work.Start(path);
        TextureWatchdog.Run(path, cancel, (token, alive) => write(token, f =>
        {
            alive();
            work.Partial(path, (long)(Math.Clamp(f, 0, 1) * size));
        }));
        work.Finish(path, size);
    }

    /// <summary>The package's own layout.json with size and date refreshed for the changed files (read from <paramref name="newFilesDir"/>).</summary>
    internal static string BuildLayout(PackageScan scan, ISet<string> changed, string newFilesDir)
    {
        string layoutSrc = Path.Combine(scan.RootPath, LayoutJson.FileName);
        string? original = File.Exists(layoutSrc) ? File.ReadAllText(layoutSrc) : null;
        return LayoutJson.Build(original, FileInfos(scan, changed, newFilesDir), changed);
    }

    /// <summary>
    /// manifest.json of an add-on mod: depends on the original package (its folder name is the package name),
    /// content type MISC, loaded after aircraft (CUSTOM_SIMOBJECTS_PATCH) – like texture patch packages of
    /// add-on makers. <paramref name="ownBytes"/> is the size of its files without layout.json/manifest.json.
    /// </summary>
    internal static string AddOnManifest(PackageScan scan, long ownBytes)
    {
        var m = scan.Manifest;
        string type = (m?.ContentType ?? "").ToUpperInvariant();
        var root = new System.Text.Json.Nodes.JsonObject
        {
            ["dependencies"] = new System.Text.Json.Nodes.JsonArray(new System.Text.Json.Nodes.JsonObject
            {
                ["name"] = scan.FolderName,
                ["package_version"] = string.IsNullOrWhiteSpace(m?.PackageVersion) ? "0.1.0" : m!.PackageVersion,
            }),
            ["content_type"] = "MISC",
            ["title"] = $"{scan.Title} – DownScaler24K",
            ["manufacturer"] = "",
            ["creator"] = "DownScaler24K",
            ["package_version"] = "1.0.0",
            ["minimum_game_version"] = string.IsNullOrWhiteSpace(m?.MinimumGameVersion) ? "1.0.0" : m!.MinimumGameVersion,
            ["release_notes"] = new System.Text.Json.Nodes.JsonObject
            {
                ["neutral"] = new System.Text.Json.Nodes.JsonObject
                {
                    ["LastUpdate"] = $"Reduced textures for \"{scan.Title}\" ({scan.FolderName}), made with DownScaler24K. "
                                     + "The original package stays installed and unchanged. Create this add-on again after an update of the original.",
                },
            },
        };
        // Aircraft and liveries: load after them. Other content (scenery …) loads by name; "zzz-" sorts it last.
        if (type is "AIRCRAFT" or "LIVERY" or "MISC" or "")
            root["package_order_hint"] = "CUSTOM_SIMOBJECTS_PATCH";
        root["total_package_size"] = ownBytes.ToString().PadLeft(20, '0');
        return root.ToJsonString(new System.Text.Json.JsonSerializerOptions
        {
            WriteIndented = true,
            IndentSize = 2,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        });
    }

    /// <summary>manifest.json with a new total_package_size, or null when the package has none (nothing to change).</summary>
    internal static string? UpdatedManifest(PackageScan scan, ISet<string> changed, string newFilesDir)
    {
        string src = Path.Combine(scan.RootPath, "manifest.json");
        if (!File.Exists(src)) return null;
        long newTotal = FileInfos(scan, changed, newFilesDir).Where(f => !IsManifest(f.Path)).Sum(f => f.Size);
        string text = File.ReadAllText(src);
        string updated = TotalSize().Replace(text, m => m.Groups[1].Value + newTotal.ToString().PadLeft(m.Groups[2].Value.Length, '0') + m.Groups[3].Value, 1);
        return updated == text ? null : updated;
    }

    private static List<(string Path, long Size, DateTime LastWriteUtc)> FileInfos(PackageScan scan, ISet<string> changed, string newFilesDir) =>
        scan.Files.Where(f => !IsLayout(f.RelativePath)).Select(f =>
        {
            var fi = new FileInfo(Path.Combine(changed.Contains(f.RelativePath) ? newFilesDir : scan.RootPath, f.RelativePath));
            return (f.RelativePath, fi.Length, fi.LastWriteTimeUtc);
        }).ToList();

    internal static List<string> Notes(PackageScan scan, IReadOnlyList<TexturePlan> plans)
    {
        var notes = new List<string>();
        int resample = plans.Count(p => p.Action == PlannedAction.ReduceResample);
        if (resample > 0)
            notes.Add($"{resample} Texturen ohne Mipmaps wurden farbraumrichtig neu berechnet und neu komprimiert (nicht verlustfrei).");
        int generated = plans.Count(p => p.GeneratesMipmaps);
        if (generated > 0) notes.Add($"Für {generated} Texturen wurden neue Mipmaps erzeugt.");
        int compressed = plans.Count(p => p.Action == PlannedAction.Compress);
        if (compressed > 0) notes.Add($"{compressed} unkomprimierte Texturen wurden komprimiert.");
        int unsupported = plans.Count(p => p.Action == PlannedAction.KeepUnsupported);
        if (unsupported > 0) notes.Add($"{unsupported} Texturen konnten nicht gelesen werden und wurden unverändert übernommen.");
        foreach (string n in scan.NestedPackages) notes.Add($"Verschachteltes Paket im Unterordner {n} (eigene manifest.json).");
        foreach (string l in scan.SkippedLinks) notes.Add($"Verknüpfter Ordner {l} wurde nicht mitkopiert.");
        if (!scan.HasLayoutJson) notes.Add("Das Original hatte keine layout.json; sie wurde neu erzeugt.");
        return notes;
    }

    public static bool IsInside(string path, string folder)
    {
        string p = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        string f = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return p.StartsWith(f, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsLayout(string rel) => rel.Equals(LayoutJson.FileName, StringComparison.OrdinalIgnoreCase);
    private static bool IsManifest(string rel) => rel.Equals("manifest.json", StringComparison.OrdinalIgnoreCase);

    private static void TryDeleteDirectory(string path)
    {
        try { if (Directory.Exists(path)) Directory.Delete(path, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    [GeneratedRegex("(\"total_package_size\"\\s*:\\s*\")(\\d+)(\")")]
    private static partial Regex TotalSize();
}