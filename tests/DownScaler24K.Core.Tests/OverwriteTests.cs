using System.Security.Cryptography;
using DownScaler24K.Core.Backup;
using DownScaler24K.Core.Conversion;
using DownScaler24K.Core.Packages;
using DownScaler24K.Core.Textures;

namespace DownScaler24K.Core.Tests;

/// <summary>"Replace directly without backup": the originals are overwritten, no backup is made anywhere.</summary>
[Collection("SimulatorCheck")]   // switches the shared simulator check
public sealed class OverwriteTests : IDisposable
{
    private readonly TempFolder _tmp = new();
    private readonly string _backups;

    public OverwriteTests()
    {
        SimulatorCheck.Override = () => [];
        _backups = Path.Combine(_tmp.Path, "backups");
    }

    public void Dispose()
    {
        SimulatorCheck.Override = null;
        _tmp.Dispose();
    }

    private const string Tex = @"SimObjects\Airplanes\P\liveries\X\texture.exterior";

    private string BuildPackage()
    {
        string root = Path.Combine(_tmp.Path, "Community", "my-livery");
        Directory.CreateDirectory(Path.Combine(root, Tex));
        File.WriteAllText(Path.Combine(root, "manifest.json"), "{ \"title\": \"X\", \"total_package_size\": \"00000000000000000000\" }");
        File.WriteAllText(Path.Combine(root, @"SimObjects\Airplanes\P\liveries\X\livery.cfg"), "[GENERAL]");
        File.WriteAllBytes(Path.Combine(root, Tex, "A_ALBD.PNG.KTX2"), TestTextures.Ktx2(145, 1024, 1024, 11, PixelFormat.BC7));
        File.WriteAllBytes(Path.Combine(root, Tex, "B_ALBD.PNG.DDS"), TestTextures.DdsFromImage("DXT5", PixelFormat.BC3, TestTextures.Gradient(1024, 1024)));
        File.WriteAllBytes(Path.Combine(root, Tex, "SMALL.PNG.KTX2"), TestTextures.Ktx2(145, 256, 256, 9, PixelFormat.BC7));
        var files = Directory.GetFiles(root, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(root, f)).Where(r => r != "manifest.json")
            .Select(r => (r, new FileInfo(Path.Combine(root, r)).Length, new FileInfo(Path.Combine(root, r)).LastWriteTimeUtc)).ToList();
        File.WriteAllText(Path.Combine(root, "layout.json"), LayoutJson.Build(null, files, new HashSet<string>()));
        return root;
    }

    private static Dictionary<string, string> Hashes(string root) =>
        Directory.GetFiles(root, "*", SearchOption.AllDirectories)
            .ToDictionary(f => Path.GetRelativePath(root, f), f => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(f))));

    private static (PackageScan Scan, IReadOnlyList<TexturePlan> Plans) Plan(string root, int target = 512)
    {
        var scan = PackageScanner.Scan(root);
        return (scan, ConversionPlanner.Plan(scan, new TargetRules(target, target, target)));
    }

    private static void AssertLayoutMatches(string root) =>
        Assert.All(LayoutJson.Read(File.ReadAllText(Path.Combine(root, "layout.json"))),
            e => Assert.Equal(new FileInfo(Path.Combine(root, e.Path)).Length, e.Size));

    [Fact]
    public void Overwrite_reduces_in_place_and_makes_no_backup()
    {
        string root = BuildPackage();
        var before = Hashes(root);
        var (scan, plans) = Plan(root);

        var result = PackageReplacer.Overwrite(scan, plans, "Test 512", knownBackupRoots: [_backups]);

        Assert.Equal(2, result.Replaced);
        Assert.True(result.TextureBytesAfter < result.TextureBytesBefore);
        Assert.Equal(512, TextureFile.ReadInfo(Path.Combine(root, Tex, "A_ALBD.PNG.KTX2")).Width);
        Assert.Equal(512, TextureFile.ReadInfo(Path.Combine(root, Tex, "B_ALBD.PNG.DDS")).Width);
        Assert.Equal(before[Path.Combine(Tex, "SMALL.PNG.KTX2")], Hashes(root)[Path.Combine(Tex, "SMALL.PNG.KTX2")]);
        AssertLayoutMatches(root);
        Assert.DoesNotContain("00000000000000000000", File.ReadAllText(Path.Combine(root, "manifest.json")));
        // No backup anywhere, no staging folder or temp file left in the package, the report lies next to the package.
        Assert.False(Directory.Exists(_backups));
        Assert.False(Directory.Exists(Path.Combine(root, PackageReplacer.OverwriteStagingFolder)));
        Assert.Empty(Directory.GetFiles(root, "*.d24k.tmp", SearchOption.AllDirectories));
        Assert.NotNull(result.ReportPath);
        Assert.Equal(Path.GetDirectoryName(root), Path.GetDirectoryName(result.ReportPath));
        Assert.True(File.Exists(result.ReportPath));
        // Exactly the same set of files as before (nothing added inside the package).
        Assert.Equal(before.Keys.Order(), Hashes(root).Keys.Order());

        // A second run with the same rules finds nothing to do (never enlarged, never reduced twice).
        var (again, plansAgain) = Plan(root);
        Assert.DoesNotContain(plansAgain, p => p.ChangesFile);
        Assert.Throws<InvalidOperationException>(() => PackageReplacer.Overwrite(again, plansAgain, "again"));
    }

    [Fact]
    public void Nothing_is_touched_while_the_simulator_runs()
    {
        string root = BuildPackage();
        var before = Hashes(root);
        var (scan, plans) = Plan(root);
        SimulatorCheck.Override = () => ["MSFS 2024"];

        var ex = Assert.Throws<InvalidOperationException>(() => PackageReplacer.Overwrite(scan, plans, "x"));
        Assert.Contains("MSFS 2024", ex.Message);
        Assert.Equal(before, Hashes(root));
    }

    [Fact]
    public void Cancelling_leaves_the_package_untouched()
    {
        string root = BuildPackage();
        var before = Hashes(root);
        var (scan, plans) = Plan(root);
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Assert.ThrowsAny<OperationCanceledException>(() => PackageReplacer.Overwrite(scan, plans, "x", cancel: cts.Token));
        Assert.Equal(before, Hashes(root));
        Assert.False(Directory.Exists(Path.Combine(root, PackageReplacer.OverwriteStagingFolder)));
    }

    [Fact]
    public void A_locked_file_stops_half_way_and_layout_matches_the_real_files()
    {
        string root = BuildPackage();
        var before = Hashes(root);
        var (scan, plans) = Plan(root);

        // The second texture stays open (readable, not replaceable): the first one is overwritten, the second stays.
        IOException ex;
        using (new FileStream(Path.Combine(root, Tex, "B_ALBD.PNG.DDS"), FileMode.Open, FileAccess.Read, FileShare.Read))
            ex = Assert.ThrowsAny<IOException>(() => PackageReplacer.Overwrite(scan, plans, "x", writeReport: false));

        Assert.Contains("1 von 2", ex.Message);
        Assert.Equal(512, TextureFile.ReadInfo(Path.Combine(root, Tex, "A_ALBD.PNG.KTX2")).Width);
        Assert.Equal(before[Path.Combine(Tex, "B_ALBD.PNG.DDS")], Hashes(root)[Path.Combine(Tex, "B_ALBD.PNG.DDS")]);
        AssertLayoutMatches(root);
        Assert.False(Directory.Exists(Path.Combine(root, PackageReplacer.OverwriteStagingFolder)));
    }

    [Fact]
    public void A_package_with_a_backup_is_refused()
    {
        string root = BuildPackage();
        var (scan, plans) = Plan(root);
        PackageReplacer.Replace(scan, plans, _backups, "with backup", writeReport: false);
        var reduced = Hashes(root);

        var (scan2, plans2) = Plan(root, 256);
        Assert.Throws<InvalidOperationException>(() => PackageReplacer.Overwrite(scan2, plans2, "x", knownBackupRoots: [_backups]));
        Assert.Equal(reduced, Hashes(root));
    }

    [Fact]
    public void Leftovers_of_a_killed_run_are_ignored_and_removed_and_read_only_originals_are_replaced()
    {
        string root = BuildPackage();
        string leftover = Path.Combine(root, PackageReplacer.OverwriteStagingFolder, Tex);
        Directory.CreateDirectory(leftover);
        File.WriteAllBytes(Path.Combine(leftover, "A_ALBD.PNG.KTX2"), TestTextures.Ktx2(145, 64, 64, 7, PixelFormat.BC7));
        new FileInfo(Path.Combine(root, Tex, "A_ALBD.PNG.KTX2")).IsReadOnly = true;

        var (scan, plans) = Plan(root);
        Assert.DoesNotContain(scan.Textures, t => t.RelativePath.StartsWith(PackageReplacer.OverwriteStagingFolder, StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(scan.Files, f => f.RelativePath.StartsWith(PackageReplacer.OverwriteStagingFolder, StringComparison.OrdinalIgnoreCase));

        PackageReplacer.Overwrite(scan, plans, "x", writeReport: false);

        Assert.False(Directory.Exists(Path.Combine(root, PackageReplacer.OverwriteStagingFolder)));
        Assert.Equal(512, TextureFile.ReadInfo(Path.Combine(root, Tex, "A_ALBD.PNG.KTX2")).Width);
        AssertLayoutMatches(root);
    }
}
