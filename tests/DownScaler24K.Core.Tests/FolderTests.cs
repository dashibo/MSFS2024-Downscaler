using System.Diagnostics;
using DownScaler24K.Core.Conversion;
using DownScaler24K.Core.Library;
using DownScaler24K.Core.Textures;

namespace DownScaler24K.Core.Tests;

public sealed class FolderTests : IDisposable
{
    private readonly TempFolder _tmp = new();
    private readonly List<string> _junctions = [];

    public void Dispose()
    {
        foreach (string j in _junctions) try { Directory.Delete(j); } catch (IOException) { }
        _tmp.Dispose();
    }

    private static void MakePackage(string dir, int size)
    {
        Directory.CreateDirectory(Path.Combine(dir, "texture"));
        File.WriteAllText(Path.Combine(dir, "manifest.json"), $"{{ \"title\": \"{Path.GetFileName(dir)}\" }}");
        File.WriteAllText(Path.Combine(dir, "texture", "texture.cfg"), "[fltsim]");
        File.WriteAllBytes(Path.Combine(dir, "texture", "A.PNG.KTX2"), TestTextures.Ktx2(145, size, size, 11, PixelFormat.BC7));
    }

    private void Junction(string link, string target)
    {
        _junctions.Add(link);
        Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"") { CreateNoWindow = true, UseShellExecute = false })!.WaitForExit();
    }

    /// <summary>Community-like folder: two mods directly, one in a category subfolder, one linked in from elsewhere.</summary>
    private string BuildCommunity()
    {
        string community = Path.Combine(_tmp.Path, "Community");
        MakePackage(Path.Combine(community, "livery-a"), 2048);
        MakePackage(Path.Combine(community, "livery-b"), 1024);
        MakePackage(Path.Combine(community, "Airports", "eddf"), 2048);
        MakePackage(Path.Combine(_tmp.Path, "Addons", "aig"), 2048);
        Junction(Path.Combine(community, "aig"), Path.Combine(_tmp.Path, "Addons", "aig"));
        return community;
    }

    [Fact]
    public void A_folder_with_many_mods_is_read_as_one_combined_view()
    {
        var scan = FolderScanner.Scan(BuildCommunity());

        Assert.False(scan.IsSinglePackage);
        Assert.Equal(new[] { "aig", @"Airports\eddf", "livery-a", "livery-b" }, scan.Packages.Select(p => p.RelativePath));
        Assert.True(scan.Packages.Single(p => p.RelativePath == "aig").IsLinked);
        Assert.Equal(4, scan.Combined.Textures.Count);
        Assert.Equal("livery-b", scan.PackageOf(scan.Combined.Textures.Single(t => t.FullPath.Contains("livery-b"))).RelativePath);
    }

    [Fact]
    public void Mods_without_textures_are_left_out()
    {
        string community = BuildCommunity();
        string efb = Path.Combine(community, "some-efb");
        Directory.CreateDirectory(efb);
        File.WriteAllText(Path.Combine(efb, "manifest.json"), "{ \"title\": \"Some EFB\" }");
        File.WriteAllText(Path.Combine(efb, "panel.html"), "<html/>");

        var scan = FolderScanner.Scan(community);
        Assert.DoesNotContain(scan.Packages, p => p.RelativePath == "some-efb");
        Assert.Equal(["Some EFB"], scan.WithoutTextures);
        Assert.Equal(4, scan.Packages.Count);
    }

    [Fact]
    public void Reports_are_optional_and_the_output_is_still_recognised()
    {
        string community = BuildCommunity();
        var scan = FolderScanner.Scan(community);
        string output = Path.Combine(community, PackageWriter.CollectionFolder);
        var job = Jobs(scan, 1024).First(j => j.RelativeOutput == "livery-a");
        var progress = new List<ConversionProgress>();

        var result = PackageWriter.WriteInto(output, job, new ConversionOptions(output, OutputContent.CompletePackage, WriteReport: false),
            new SyncProgress<ConversionProgress>(progress.Add));

        Assert.Null(result.ReportPath);
        Assert.False(Directory.Exists(Path.Combine(output, PackageWriter.ReportsFolder)));
        Assert.True(PackageWriter.IsOwnCollection(output));
        Assert.Equal(4, FolderScanner.Scan(community).Packages.Count); // output folder still skipped
        Assert.Equal(1.0, progress[^1].Fraction, 3);                   // progress in bytes reaches 100 %
        Assert.True(progress.All(p => p.BytesTotal == progress[0].BytesTotal && p.BytesTotal > 0));
        // The textures in work are named with their full path.
        var inWork = progress.SelectMany(p => p.ActiveFiles).Distinct().ToList();
        Assert.NotEmpty(inWork);
        Assert.All(inWork, f => Assert.True(Path.IsPathRooted(f) && File.Exists(f), f));
        Assert.All(progress, p => Assert.True(p.CurrentFile is null || Path.IsPathRooted(p.CurrentFile), p.CurrentFile));
    }

    private sealed class SyncProgress<T>(Action<T> report) : IProgress<T> { public void Report(T value) => report(value); }

    [Fact]
    public void A_mod_folder_is_read_as_a_single_package()
    {
        string community = BuildCommunity();
        var scan = FolderScanner.Scan(Path.Combine(community, "livery-a"));
        Assert.True(scan.IsSinglePackage);
        Assert.Single(scan.Combined.Textures);
    }

    [Fact]
    public void All_mods_are_written_in_one_go_with_the_folder_structure_kept()
    {
        string community = BuildCommunity();
        var scan = FolderScanner.Scan(community);
        var rules = new TargetRules(1024, 1024, 1024);
        var jobs = scan.Packages.Select(p => new PackageJob(p.Scan, ConversionPlanner.Plan(p.Scan, rules), p.RelativePath)).ToList();
        string outParent = Path.Combine(_tmp.Path, "out");

        var result = PackageWriter.WriteAll(scan.Name, scan.RootPath, jobs, new ConversionOptions(outParent, OutputContent.CompletePackage));

        string baseDir = Path.Combine(outParent, "converted_Community", "Community");
        Assert.Equal(baseDir, result.PackageDirectory);
        Assert.Equal(3, result.Reduced); // livery-b is already 1024
        foreach (string rel in new[] { "aig", @"Airports\eddf", "livery-a", "livery-b" })
        {
            var info = TextureFile.ReadInfo(Path.Combine(baseDir, rel, "texture", "A.PNG.KTX2"));
            Assert.Equal(1024, info.Width);
            Assert.True(File.Exists(Path.Combine(baseDir, rel, "layout.json")));
            Assert.True(File.Exists(Path.Combine(baseDir, rel, "texture", "texture.cfg")));
        }
        Assert.False(new DirectoryInfo(Path.Combine(baseDir, "aig")).Attributes.HasFlag(FileAttributes.ReparsePoint)); // a real copy, not a link
        Assert.Contains("livery-b", File.ReadAllText(result.ReportPath!));
    }

    /// <summary>Mode "copy – as add-on mod" with many mods: one add-on per mod, named zzz-downscaler24k-&lt;mod&gt;, same subfolders.</summary>
    [Fact]
    public void Many_mods_can_be_written_as_add_on_mods()
    {
        string community = BuildCommunity();
        var scan = FolderScanner.Scan(community);
        string output = Path.Combine(community, PackageWriter.CollectionFolder);
        var options = new ConversionOptions(output, OutputContent.AddOnMod, WriteReport: false);
        foreach (var job in Jobs(scan, 1024).Where(j => j.Plans.Any(p => p.ChangesFile)))
            PackageWriter.WriteInto(output, job, options);

        foreach (string rel in new[] { "zzz-downscaler24k-aig", @"Airports\zzz-downscaler24k-eddf", "zzz-downscaler24k-livery-a" })   // 2048 → 1024
        {
            string dir = Path.Combine(output, rel);
            var files = Directory.GetFiles(dir, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(dir, f)).Order().ToList();
            Assert.Equal(new[] { "layout.json", "manifest.json", Path.Combine("texture", "A.PNG.KTX2") }.Order(), files);   // no texture.cfg
            Assert.Equal(1024, TextureFile.ReadInfo(Path.Combine(dir, "texture", "A.PNG.KTX2")).Width);
            Assert.Contains("\"name\": \"" + Path.GetFileName(rel).Replace("zzz-downscaler24k-", "") + "\"", File.ReadAllText(Path.Combine(dir, "manifest.json")));
        }
        Assert.False(Directory.Exists(Path.Combine(output, "zzz-downscaler24k-livery-b")));   // already 1024: nothing changes, nothing written
        Assert.True(PackageWriter.IsOwnCollection(output));
        // The output folder is not read in as mods again.
        Assert.Equal(4, FolderScanner.Scan(community).Packages.Count);
    }

    private static List<PackageJob> Jobs(FolderScan scan, int target) =>
        scan.Packages.Select(p => new PackageJob(p.Scan, ConversionPlanner.Plan(p.Scan, new TargetRules(target, target, target)), p.RelativePath)).ToList();

    [Fact]
    public void All_mods_go_into_one_converted_folder_inside_the_chosen_folder_under_their_original_names()
    {
        string community = BuildCommunity();
        var scan = FolderScanner.Scan(community);
        string output = Path.Combine(community, PackageWriter.CollectionFolder);
        var options = new ConversionOptions(output, OutputContent.CompletePackage);

        foreach (var job in Jobs(scan, 1024))
        {
            var check = PackageWriter.CheckInto(output, job, options.Content);
            Assert.False(check.InsideSource);
            Assert.False(check.Exists);
            PackageWriter.WriteInto(output, job, options);
        }

        foreach (string rel in new[] { "aig", @"Airports\eddf", "livery-a", "livery-b" })
        {
            Assert.Equal(1024, TextureFile.ReadInfo(Path.Combine(output, rel, "texture", "A.PNG.KTX2")).Width);
            Assert.True(File.Exists(Path.Combine(output, rel, "layout.json")));
            Assert.False(File.Exists(Path.Combine(output, rel, PackageWriter.ReportFileName))); // reports stay outside the mods
        }
        Assert.Equal(2048, TextureFile.ReadInfo(Path.Combine(community, "livery-a", "texture", "A.PNG.KTX2")).Width); // original untouched
        Assert.Equal(4, Directory.GetFiles(Path.Combine(output, PackageWriter.ReportsFolder)).Length);
        Assert.Empty(Directory.GetDirectories(output, ".d24k-*"));

        // Reading the folder again: the output folder is not taken for more mods.
        Assert.Equal(4, FolderScanner.Scan(community).Packages.Count);

        // A second run for one mod replaces only that mod.
        var again = Jobs(FolderScanner.Scan(community), 512).Single(j => j.RelativeOutput == "livery-a");
        var recheck = PackageWriter.CheckInto(output, again, options.Content);
        Assert.True(recheck.Exists && recheck.ExistsFromDownScaler);
        PackageWriter.WriteInto(output, again, options with { OverwriteExisting = true });
        Assert.Equal(512, TextureFile.ReadInfo(Path.Combine(output, "livery-a", "texture", "A.PNG.KTX2")).Width);
        Assert.Equal(1024, TextureFile.ReadInfo(Path.Combine(output, "livery-b", "texture", "A.PNG.KTX2")).Width);
    }

    [Fact]
    public void A_foreign_converted_folder_is_never_written_into()
    {
        string community = BuildCommunity();
        string output = Path.Combine(_tmp.Path, "Other", "converted");
        Directory.CreateDirectory(output);
        File.WriteAllText(Path.Combine(output, "mine.txt"), "user data");
        var job = Jobs(FolderScanner.Scan(community), 1024)[0];

        var check = PackageWriter.CheckInto(output, job, OutputContent.CompletePackage);
        Assert.True(check.Exists);
        Assert.False(check.ExistsFromDownScaler);
        Assert.Throws<IOException>(() => PackageWriter.WriteInto(output, job, new ConversionOptions(output, OutputContent.CompletePackage, OverwriteExisting: true)));
        Assert.Single(Directory.GetFileSystemEntries(output));
    }

    [Fact]
    public void Own_output_folders_are_not_read_as_mods()
    {
        string community = BuildCommunity();
        var scan = FolderScanner.Scan(community);
        var jobs = scan.Packages.Select(p => new PackageJob(p.Scan, ConversionPlanner.Plan(p.Scan, new TargetRules(1024, 1024, 1024)), p.RelativePath)).ToList();
        PackageWriter.WriteAll(scan.Name, scan.RootPath, jobs, new ConversionOptions(_tmp.Path, OutputContent.CompletePackage));

        // The parent now holds Community, Addons and converted_Community: only the originals count.
        var parent = FolderScanner.Scan(_tmp.Path);
        Assert.DoesNotContain(parent.Packages, p => p.RelativePath.StartsWith("converted_", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(4, parent.Packages.Count); // aig is reached directly and through the link, but listed once
    }
}
