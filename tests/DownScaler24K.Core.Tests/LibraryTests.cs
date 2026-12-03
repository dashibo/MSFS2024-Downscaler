using System.Diagnostics;
using DownScaler24K.Core.Conversion;
using DownScaler24K.Core.Library;
using DownScaler24K.Core.Packages;
using DownScaler24K.Core.Textures;

namespace DownScaler24K.Core.Tests;

public sealed class LibraryTests : IDisposable
{
    private readonly TempFolder _tmp = new();
    private readonly List<string> _junctions = [];

    public void Dispose()
    {
        // Remove the links themselves first (non-recursive), then the folder.
        foreach (string j in _junctions) try { Directory.Delete(j); } catch (IOException) { }
        _tmp.Dispose();
    }

    private static void MakePackage(string dir, int textureSize = 1024)
    {
        Directory.CreateDirectory(Path.Combine(dir, "texture"));
        File.WriteAllText(Path.Combine(dir, "manifest.json"), $"{{ \"title\": \"{Path.GetFileName(dir)}\" }}");
        File.WriteAllBytes(Path.Combine(dir, "texture", "A.PNG.KTX2"), TestTextures.Ktx2(145, textureSize, textureSize, 11, PixelFormat.BC7));
    }

    /// <summary>Directory junction like an add-on linker creates (works without admin rights).</summary>
    private void Junction(string link, string target)
    {
        _junctions.Add(link);
        var p = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"") { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true });
        p!.WaitForExit();
        Assert.True(Directory.Exists(link), "Junction konnte nicht angelegt werden");
    }

    private (string Community, string Library) BuildLibrary()
    {
        string community = Path.Combine(_tmp.Path, "Community");
        string library = Path.Combine(_tmp.Path, "Addons");
        MakePackage(Path.Combine(community, "real-package"));
        MakePackage(Path.Combine(library, "Airports", "Europe", "eddf-airport"));
        MakePackage(Path.Combine(library, "Traffic", "aig-traffic"), 2048);
        Directory.CreateDirectory(Path.Combine(community, "folder-without-manifest"));
        Junction(Path.Combine(community, "aig-traffic"), Path.Combine(library, "Traffic", "aig-traffic"));
        Junction(Path.Combine(library, "Traffic", "loop"), library); // a link back up must not hang the scan
        return (community, library);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Finds_every_package_once_and_prefers_the_linked_entry(bool communityFirst)
    {
        var (community, library) = BuildLibrary();
        var c = new LibrarySource(community, "Community");
        var l = new LibrarySource(library, "Addons");

        var listing = LibraryScanner.FindPackages(communityFirst ? [c, l] : [l, c]);

        Assert.Equal(3, listing.Packages.Count);
        var aig = listing.Packages.Single(p => p.FolderName == "aig-traffic");
        Assert.True(aig.IsLinked);
        Assert.Equal("Community", aig.Source.Name);
        Assert.Equal(Path.Combine(library, "Traffic", "aig-traffic"), aig.RealPath, ignoreCase: true);
        Assert.False(listing.Packages.Single(p => p.FolderName == "real-package").IsLinked);
        Assert.Equal("Addons", listing.Packages.Single(p => p.FolderName == "eddf-airport").Source.Name);
    }

    [Fact]
    public void A_single_folder_with_categories_is_searched_in_depth()
    {
        var (_, library) = BuildLibrary();
        var listing = LibraryScanner.FindPackages([new LibrarySource(library, "Addons")]);
        Assert.Equal(["aig-traffic", "eddf-airport"], listing.Packages.Select(p => p.FolderName).Order());
        Assert.All(listing.Packages, p => Assert.False(p.IsLinked));
    }

    [Fact]
    public void Ranking_reports_savings_for_the_given_rules()
    {
        string pkg = Path.Combine(_tmp.Path, "p");
        MakePackage(pkg, 2048);
        var scan = PackageScanner.Scan(pkg);

        var none = LibraryRanking.Evaluate(scan, new TargetRules(4096, 4096, 4096));
        var half = LibraryRanking.Evaluate(scan, new TargetRules(1024, 1024, 1024));

        Assert.Equal(0, none.Saved);
        Assert.Equal(1, half.Changing);
        Assert.InRange(half.SavedFraction, 0.74, 0.76); // 2048 → 1024 keeps a quarter
    }
}
