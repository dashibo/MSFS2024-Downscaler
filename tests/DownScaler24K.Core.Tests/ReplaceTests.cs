using System.Security.Cryptography;
using DownScaler24K.Core.Backup;
using DownScaler24K.Core.Conversion;
using DownScaler24K.Core.Packages;
using DownScaler24K.Core.Textures;

namespace DownScaler24K.Core.Tests;

[Collection("SimulatorCheck")]   // these classes switch the shared simulator check; they must not run side by side
public sealed class ReplaceTests : IDisposable
{
    private readonly TempFolder _tmp = new();
    private readonly string _backups;

    public ReplaceTests()
    {
        SimulatorCheck.Override = () => []; // never depend on a simulator running on the test machine
        _backups = Path.Combine(_tmp.Path, "backups");
    }

    public void Dispose()
    {
        SimulatorCheck.Override = null;
        _tmp.Dispose();
    }

    private const string Tex = @"SimObjects\Airplanes\P\liveries\X\texture.exterior";

    private string BuildPackage(bool withLayout = true)
    {
        string root = Path.Combine(_tmp.Path, "Community", "my-livery");
        Directory.CreateDirectory(Path.Combine(root, Tex));
        File.WriteAllText(Path.Combine(root, "manifest.json"), "{ \"title\": \"X\", \"total_package_size\": \"00000000000000000000\" }");
        File.WriteAllText(Path.Combine(root, @"SimObjects\Airplanes\P\liveries\X\livery.cfg"), "[GENERAL]");
        File.WriteAllBytes(Path.Combine(root, Tex, "A_ALBD.PNG.KTX2"), TestTextures.Ktx2(145, 1024, 1024, 11, PixelFormat.BC7));
        File.WriteAllBytes(Path.Combine(root, Tex, "B_ALBD.PNG.DDS"), TestTextures.DdsFromImage("DXT5", PixelFormat.BC3, TestTextures.Gradient(1024, 1024)));
        File.WriteAllBytes(Path.Combine(root, Tex, "SMALL.PNG.KTX2"), TestTextures.Ktx2(145, 256, 256, 9, PixelFormat.BC7));
        if (withLayout)
        {
            var files = Directory.GetFiles(root, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(root, f)).Where(r => r != "manifest.json")
                .Select(r => (r, new FileInfo(Path.Combine(root, r)).Length, new FileInfo(Path.Combine(root, r)).LastWriteTimeUtc)).ToList();
            File.WriteAllText(Path.Combine(root, "layout.json"), LayoutJson.Build(null, files, new HashSet<string>()));
        }
        return root;
    }

    private static Dictionary<string, string> Hashes(string root) =>
        Directory.GetFiles(root, "*", SearchOption.AllDirectories)
            .ToDictionary(f => Path.GetRelativePath(root, f), f => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(f))));

    private (PackageScan Scan, IReadOnlyList<TexturePlan> Plans) Plan(string root, int target = 512)
    {
        var scan = PackageScanner.Scan(root);
        return (scan, ConversionPlanner.Plan(scan, new TargetRules(target, target, target)));
    }

    [Fact]
    public void Replace_and_restore_round_trip_gives_back_the_original_bytes()
    {
        string root = BuildPackage();
        var before = Hashes(root);
        var (scan, plans) = Plan(root);

        var result = PackageReplacer.Replace(scan, plans, _backups, "Test 512");

        Assert.Equal(2, result.Replaced);
        Assert.Equal(512, TextureFile.ReadInfo(Path.Combine(root, Tex, "A_ALBD.PNG.KTX2")).Width);
        Assert.Equal(512, TextureFile.ReadInfo(Path.Combine(root, Tex, "B_ALBD.PNG.DDS")).Width);
        Assert.Equal(before[Path.Combine(Tex, "SMALL.PNG.KTX2")], Hashes(root)[Path.Combine(Tex, "SMALL.PNG.KTX2")]);
        Assert.All(LayoutJson.Read(File.ReadAllText(Path.Combine(root, "layout.json"))),
            e => Assert.Equal(new FileInfo(Path.Combine(root, e.Path)).Length, e.Size));
        Assert.DoesNotContain("00000000000000000000", File.ReadAllText(Path.Combine(root, "manifest.json")));
        Assert.True(File.Exists(result.ReportPath));
        Assert.False(Directory.Exists(Path.Combine(result.Backup.Directory, "_neu")));

        var active = BackupStore.ActiveFor(root, [_backups]);
        Assert.NotNull(active);
        Assert.Equal(BackupState.Complete, active.State);
        Assert.Equal(4, active.Files.Count); // two textures, layout.json, manifest.json
        Assert.Throws<InvalidOperationException>(() => PackageReplacer.Replace(PackageScanner.Scan(root), plans, _backups, "again"));

        var restore = PackageReplacer.Restore(active);
        Assert.True(restore.BackupRemoved);
        Assert.Empty(restore.Skipped);
        Assert.Equal(before, Hashes(root));
        Assert.Null(BackupStore.ActiveFor(root, [_backups]));
    }

    [Fact]
    public void Deleting_a_backup_removes_only_the_backup_and_keeps_the_reduced_package()
    {
        string root = BuildPackage();
        var (scan, plans) = Plan(root);
        var result = PackageReplacer.Replace(scan, plans, _backups, "Test 512", writeReport: false);
        Assert.Null(result.ReportPath);
        var reduced = Hashes(root);

        BackupStore.Delete(BackupStore.FindAll([_backups]).Single());

        Assert.Empty(BackupStore.FindAll([_backups]));
        Assert.Empty(Directory.GetFileSystemEntries(_backups)); // the empty package folder is gone too
        Assert.Equal(reduced, Hashes(root));                     // the package keeps its reduced textures

        // A folder that is not a backup is never deleted.
        string other = Path.Combine(_tmp.Path, "not-a-backup");
        Directory.CreateDirectory(other);
        Assert.Throws<InvalidOperationException>(() => BackupStore.Delete(new BackupInfo { Directory = other }));
        Assert.True(Directory.Exists(other));
    }

    [Fact]
    public void Nothing_is_touched_while_the_simulator_runs()
    {
        string root = BuildPackage();
        var before = Hashes(root);
        var (scan, plans) = Plan(root);
        SimulatorCheck.Override = () => ["MSFS 2024"];

        var ex = Assert.Throws<InvalidOperationException>(() => PackageReplacer.Replace(scan, plans, _backups, "x"));
        Assert.Contains("MSFS 2024", ex.Message);
        Assert.Equal(before, Hashes(root));
        Assert.False(Directory.Exists(_backups) && Directory.EnumerateFileSystemEntries(_backups).Any());
    }

    [Fact]
    public void Cancelling_leaves_the_package_and_no_backup()
    {
        string root = BuildPackage();
        var before = Hashes(root);
        var (scan, plans) = Plan(root);
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Assert.ThrowsAny<OperationCanceledException>(() => PackageReplacer.Replace(scan, plans, _backups, "x", cancel: cts.Token));
        Assert.Equal(before, Hashes(root));
        Assert.Empty(BackupStore.FindAll([_backups]));
    }

    [Fact]
    public void A_locked_file_rolls_everything_back()
    {
        string root = BuildPackage();
        var before = Hashes(root);
        var (scan, plans) = Plan(root);

        // Keep the second texture open (readable, but not movable): the swap fails half-way through.
        using (new FileStream(Path.Combine(root, Tex, "B_ALBD.PNG.DDS"), FileMode.Open, FileAccess.Read, FileShare.Read))
            Assert.ThrowsAny<IOException>(() => PackageReplacer.Replace(scan, plans, _backups, "x"));

        Assert.Equal(before, Hashes(root));
        Assert.Empty(BackupStore.FindAll([_backups]));
    }

    [Fact]
    public void Restore_keeps_files_that_changed_after_the_replace()
    {
        string root = BuildPackage();
        var (scan, plans) = Plan(root);
        var result = PackageReplacer.Replace(scan, plans, _backups, "x");

        string updated = Path.Combine(root, Tex, "A_ALBD.PNG.KTX2");
        File.WriteAllBytes(updated, [1, 2, 3]); // e.g. the add-on got an update

        var restore = PackageReplacer.Restore(result.Backup);
        Assert.Equal([Path.Combine(Tex, "A_ALBD.PNG.KTX2")], restore.Skipped);
        Assert.False(restore.BackupRemoved);
        Assert.Equal([1, 2, 3], File.ReadAllBytes(updated));
        Assert.Equal(1024, TextureFile.ReadInfo(Path.Combine(root, Tex, "B_ALBD.PNG.DDS")).Width);
        Assert.Single(BackupStore.ActiveFor(root, [_backups])!.Files);
    }

    [Fact]
    public void A_layout_created_by_the_replace_is_removed_again()
    {
        string root = BuildPackage(withLayout: false);
        var before = Hashes(root);
        var (scan, plans) = Plan(root);
        var result = PackageReplacer.Replace(scan, plans, _backups, "x");
        Assert.True(File.Exists(Path.Combine(root, "layout.json")));
        Assert.Contains(result.Backup.Files, f => f.RelativePath == "layout.json" && f.OriginalSize == -1);

        PackageReplacer.Restore(result.Backup);
        Assert.Equal(before, Hashes(root));
    }

    [Fact]
    public void Default_backup_root_is_on_the_package_drive_and_outside_the_community_folder()
    {
        string root = BuildPackage();
        string backupRoot = BackupStore.DefaultRootFor(root);
        Assert.Equal(Path.GetPathRoot(root), Path.GetPathRoot(backupRoot), ignoreCase: true);
        Assert.DoesNotContain(@"\Community\", backupRoot + @"\", StringComparison.OrdinalIgnoreCase);
    }
}
