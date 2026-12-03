using DownScaler24K.Core.Packages;
using DownScaler24K.Core.Textures;
using Xunit.Abstractions;

namespace DownScaler24K.Core.Tests;

public sealed class PackageScannerTests(ITestOutputHelper output) : IDisposable
{
    private readonly TempFolder _tmp = new();
    public void Dispose() => _tmp.Dispose();

    private string BuildPackage()
    {
        string root = Path.Combine(_tmp.Path, "my-livery");
        string ext = Path.Combine(root, "SimObjects", "Airplanes", "Plane", "liveries", "Me", "Red", "texture.exterior");
        string vc = Path.Combine(root, "SimObjects", "Airplanes", "Plane", "liveries", "Me", "Red", "texture.interior");
        string thumb = Path.Combine(root, "SimObjects", "Airplanes", "Plane", "liveries", "Me", "Red", "thumbnail");
        Directory.CreateDirectory(ext); Directory.CreateDirectory(vc); Directory.CreateDirectory(thumb);
        File.WriteAllText(Path.Combine(root, "manifest.json"), """{ "title": "Red Livery", "content_type": "LIVERY", "creator": "Me" }""");
        File.WriteAllText(Path.Combine(root, "layout.json"), """{ "content": [] }""");

        File.WriteAllBytes(Path.Combine(ext, "FUSE_ALBD.PNG.KTX2"), TestTextures.Ktx2(145, 1024, 1024, 11, PixelFormat.BC7));
        File.WriteAllText(Path.Combine(ext, "FUSE_ALBD.PNG.KTX2.json"), """{"Version":2,"Flags":["FL_BITMAP_COMPRESSION","FL_BITMAP_MIPMAP"]}""");
        File.WriteAllBytes(Path.Combine(ext, "FUSE_COMP.PNG.KTX2"), TestTextures.Ktx2(145, 512, 512, 1, PixelFormat.BC7));
        File.WriteAllText(Path.Combine(ext, "FUSE_COMP.PNG.KTX2.json"), """{"Version":2,"Flags":["FL_BITMAP_COMPRESSION","FL_BITMAP_NO_GAMMA_CORRECTION","FL_BITMAP_METAL_ROUGH_AO_DATA"]}""");
        File.WriteAllBytes(Path.Combine(ext, "FUSE_N.PNG.KTX2"), TestTextures.DdsLegacy("BC5S", 256, 256, 9, PixelFormat.BC5));
        File.WriteAllBytes(Path.Combine(vc, "PANEL_ALBD.PNG.KTX2"), TestTextures.Ktx2(145, 2048, 2048, 12, PixelFormat.BC7));
        File.WriteAllBytes(Path.Combine(vc, "BROKEN.PNG.KTX2"), [1, 2, 3, 4, 5]);
        File.WriteAllBytes(Path.Combine(thumb, "thumbnail.png"), PngHeader(3958, 1440));
        File.WriteAllBytes(Path.Combine(thumb, "thumbnail_small.png"), PngHeader(412, 170));

        string nested = Path.Combine(root, "SimObjects", "Extra");
        Directory.CreateDirectory(nested);
        File.WriteAllText(Path.Combine(nested, "manifest.json"), "{}");
        return root;
    }

    [Fact]
    public void Scans_textures_sidecars_thumbnails_and_structure()
    {
        var progress = new List<ScanProgress>();
        var scan = PackageScanner.Scan(BuildPackage(), new SyncProgress<ScanProgress>(progress.Add));

        Assert.Equal("Red Livery", scan.Title);
        Assert.Equal("LIVERY", scan.Manifest!.ContentType);
        Assert.Equal(SimulatorFormat.Msfs2024, scan.Simulator);
        Assert.True(scan.HasLayoutJson);
        Assert.Equal(5, scan.Textures.Count);
        Assert.Equal(2, scan.Thumbnails.Count);
        Assert.Equal((3958, 1440), (scan.Thumbnails[0].Width, scan.Thumbnails[0].Height));
        Assert.Single(scan.NestedPackages);
        Assert.Equal(3, scan.OtherFileCount); // manifest, layout, nested manifest
        Assert.Equal(5, progress.Last().Done);

        var albd = scan.Textures.Single(t => t.Name == "FUSE_ALBD.PNG.KTX2");
        Assert.Equal(TextureRole.Color, albd.Role);
        Assert.Equal(TextureCategory.ExteriorColor, albd.Category);
        Assert.True(albd.IsSrgb); // UNORM format, but no NO_GAMMA flag → colour data

        var comp = scan.Textures.Single(t => t.Name == "FUSE_COMP.PNG.KTX2");
        Assert.Equal(TextureRole.Material, comp.Role);
        Assert.Equal(TextureCategory.ExteriorNormalMaterial, comp.Category);
        Assert.False(comp.IsSrgb);

        var normal = scan.Textures.Single(t => t.Name == "FUSE_N.PNG.KTX2");
        Assert.Equal(TextureRole.Normal, normal.Role);
        Assert.True(normal.Info!.ExtensionMismatch);

        Assert.Equal(TextureCategory.Cockpit, scan.Textures.Single(t => t.Name == "PANEL_ALBD.PNG.KTX2").Category);
        var broken = scan.Textures.Single(t => t.Name == "BROKEN.PNG.KTX2");
        Assert.False(broken.IsUsable);
        Assert.NotNull(broken.Problem);
    }

    [Fact]
    public void Analysis_groups_by_size_and_flags_oversized_thumbnails()
    {
        var a = PackageAnalysis.From(PackageScanner.Scan(BuildPackage()));

        Assert.Equal(5, a.TextureCount);
        Assert.Equal(1, a.Unsupported);
        Assert.Equal(3, a.WithMipmaps);
        Assert.Equal(1, a.WithoutMipmaps);
        Assert.Equal([2048, 1024, 512, 256], a.Groups.Select(g => g.Size));
        Assert.Equal(1, a.ExtensionMismatches);
        Assert.Equal(2, a.Categories[TextureCategory.Cockpit]);
        Assert.Single(a.OversizedThumbnails);
    }

    [Theory]
    [InlineData(16384, 8192)]
    [InlineData(8192, 8192)]
    [InlineData(4000, 2048)]
    [InlineData(300, 256)]
    [InlineData(64, 256)]
    public void Size_classes(int maxSide, int bucket) => Assert.Equal(bucket, PackageAnalysis.BucketOf(maxSide));

    [Theory]
    [InlineData("PMDG_NG3_VC_08_ALBEDO.PNG.ktx2", @"SimObjects\A\texture.vc\x", TextureCategory.Cockpit)]
    [InlineData("TF_MD11_FUSE1_F_ALBD.PNG.KTX2", @"Simobjects\A\liveries\X\texture.exterior\x", TextureCategory.ExteriorColor)]
    [InlineData("TF_MD11_DOORS_INT_ALBD.PNG.KTX2", @"Simobjects\A\liveries\X\texture.interior\x", TextureCategory.Cockpit)]
    [InlineData("IFLY737MAX_VC_P123BG01.PNG.DDS", @"SimObjects\A\texture.C-GEHI\x", TextureCategory.Cockpit)]
    [InlineData("IFLY737MAX8_FUSELAGE1_M.PNG.DDS", @"SimObjects\A\texture.C-GEHI\x", TextureCategory.ExteriorNormalMaterial)]
    [InlineData("IFLY737MAX_CABIN04.PNG.DDS", @"SimObjects\A\texture.C-GEHI\x", TextureCategory.ExteriorColor)]
    public void Classifies_example_names(string file, string dir, TextureCategory expected)
    {
        var role = TextureClassifier.Role(file, null, PixelFormat.BC3);
        Assert.Equal(expected, TextureClassifier.Category(Path.Combine(dir.TrimEnd('x'), file), role));
    }

    [Fact]
    public void Reads_jpeg_size()
    {
        byte[] jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x04, 0x00, 0x00, 0xFF, 0xC0, 0x00, 0x11, 0x08, 0x00, 0x3A, 0x00, 0xA0, 0x03];
        Assert.Equal((160, 58), ImageHeader.TryReadSize(jpeg));
    }

    [Fact]
    public void Scans_every_example_package()
    {
        string? examples = FindExamples();
        if (examples is null) { output.WriteLine("Ordner Beispiele nicht gefunden – übersprungen."); return; }

        int total = 0;
        foreach (string group in Directory.GetDirectories(examples))
        foreach (string pkg in Directory.GetDirectories(group).Where(d => !Path.GetFileName(d).StartsWith("converted_", StringComparison.OrdinalIgnoreCase)))
        {
            var scan = PackageScanner.Scan(pkg);
            var a = PackageAnalysis.From(scan);
            total += scan.Textures.Count;
            Assert.Equal(0, a.Unsupported);
            output.WriteLine($"{scan.FolderName}: {scan.Simulator}, „{scan.Title}“, {a.TextureCount} Texturen, " +
                             $"{a.WithMipmaps} mit/{a.WithoutMipmaps} ohne Mipmaps, Kategorien {string.Join(" ", a.Categories.Select(c => $"{c.Key}={c.Value}"))}, " +
                             $"verschachtelt {scan.NestedPackages.Count}, Vorschaubilder übergroß {a.OversizedThumbnails.Count}");

            if (scan.FolderName == "ifly-aircraft-737max8-ROU-C-FTJV") Assert.NotEmpty(scan.NestedPackages);
            if (scan.FolderName == "tfdi-md11-D-ALCD") Assert.NotEmpty(a.OversizedThumbnails);
            if (scan.FolderName.StartsWith("tfdi")) Assert.Equal(SimulatorFormat.Msfs2024, scan.Simulator);
            if (scan.FolderName.StartsWith("ifly")) Assert.Equal(SimulatorFormat.Msfs2020, scan.Simulator);
        }
        Assert.Equal(423, total);
    }

    private static string? FindExamples()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (Directory.Exists(Path.Combine(dir.FullName, "Beispiele"))) return Path.Combine(dir.FullName, "Beispiele");
        return null;
    }

    private static byte[] PngHeader(int w, int h)
    {
        var b = new byte[33];
        new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, 0x49, 0x48, 0x44, 0x52 }.CopyTo(b, 0);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(b.AsSpan(16), (uint)w);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(b.AsSpan(20), (uint)h);
        return b;
    }

    private sealed class SyncProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }
}
