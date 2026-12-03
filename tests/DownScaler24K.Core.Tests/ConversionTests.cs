using DownScaler24K.Core.Conversion;
using DownScaler24K.Core.Packages;
using DownScaler24K.Core.Textures;
using Xunit.Abstractions;

namespace DownScaler24K.Core.Tests;

public sealed class ConversionTests(ITestOutputHelper output) : IDisposable
{
    private readonly TempFolder _tmp = new();
    public void Dispose() => _tmp.Dispose();

    private const string Livery = @"SimObjects\Airplanes\Plane\liveries\Me\Red";

    /// <summary>Package with an 8K-style colour texture (scaled down for speed), a material map, a cockpit texture and one without mips.</summary>
    private string BuildPackage(bool withLayout = true, bool withTotalSize = false)
    {
        string root = Path.Combine(_tmp.Path, "src", "my-livery");
        string ext = Path.Combine(root, Livery, "texture.exterior");
        string vc = Path.Combine(root, Livery, "texture.interior");
        Directory.CreateDirectory(ext); Directory.CreateDirectory(vc);
        File.WriteAllText(Path.Combine(root, "manifest.json"),
            "{\n  \"title\": \"Red\",\n  \"content_type\": \"LIVERY\",\n  \"package_version\": \"1.2.3\",\n  \"minimum_game_version\": \"1.37.19\""
            + (withTotalSize ? ",\n  \"total_package_size\": \"00000000000000000000\"" : "") + "\n}");
        File.WriteAllText(Path.Combine(root, Livery, "livery.cfg"), "[GENERAL]\nname=Red\n");

        File.WriteAllBytes(Path.Combine(ext, "FUSE_ALBD.PNG.KTX2"), TestTextures.Ktx2(145, 2048, 2048, 12, PixelFormat.BC7));
        File.WriteAllText(Path.Combine(ext, "FUSE_ALBD.PNG.KTX2.json"), """{"Version":2,"Flags":["FL_BITMAP_COMPRESSION","FL_BITMAP_MIPMAP"]}""");
        File.WriteAllBytes(Path.Combine(ext, "FUSE_COMP.PNG.KTX2"), TestTextures.Ktx2(145, 2048, 2048, 12, PixelFormat.BC7));
        File.WriteAllText(Path.Combine(ext, "FUSE_COMP.PNG.KTX2.json"), """{"Version":2,"Flags":["FL_BITMAP_COMPRESSION","FL_BITMAP_MIPMAP","FL_BITMAP_NO_GAMMA_CORRECTION","FL_BITMAP_METAL_ROUGH_AO_DATA"]}""");
        File.WriteAllBytes(Path.Combine(ext, "TAIL.PNG.DDS"), TestTextures.DdsFromImage("DXT5", PixelFormat.BC3, TestTextures.Gradient(2048, 2048)));
        File.WriteAllText(Path.Combine(ext, "TAIL.PNG.DDS.json"), """{"Version":2,"Flags":["FL_BITMAP_COMPRESSION"]}""");
        File.WriteAllText(Path.Combine(ext, "TAIL.PNG.DDS.FLAGS"), "_DEFAULT=QUALITYHIGH");   // MSFS 2020 sidecar
        File.WriteAllBytes(Path.Combine(vc, "PANEL_ALBD.PNG.KTX2"), TestTextures.Ktx2(145, 1024, 1024, 11, PixelFormat.BC7));

        if (withLayout)
        {
            // Deliberately unsorted, with an extra entry, like real packages.
            var files = Directory.GetFiles(root, "*", SearchOption.AllDirectories)
                .Select(f => Path.GetRelativePath(root, f)).Where(r => r != "manifest.json").Reverse()
                .Select(r => (r, new FileInfo(Path.Combine(root, r)).Length, new FileInfo(Path.Combine(root, r)).LastWriteTimeUtc)).ToList();
            string layout = LayoutJson.Build(null, files, new HashSet<string>());
            layout = layout.Replace("\"content\": [", "\"content\": [\n    {\n      \"path\": \"MSFSLayoutGenerator.exe\",\n      \"size\": 1,\n      \"date\": 1\n    },");
            File.WriteAllText(Path.Combine(root, "layout.json"), layout);
        }
        return root;
    }

    private static TargetRules Rules(int ext, int mat, int vc) => new(ext, mat, vc);

    [Fact]
    public void Planner_respects_categories_overrides_and_never_upscales()
    {
        var scan = PackageScanner.Scan(BuildPackage());
        var rules = Rules(1024, 512, TargetRules.Original) with
        {
            Overrides = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase) { [scan.Textures.Single(x => x.Name == "PANEL_ALBD.PNG.KTX2").FullPath] = 256 },
        };
        var plans = ConversionPlanner.Plan(scan, rules).ToDictionary(p => p.Texture.Name);

        Assert.Equal(PlannedAction.ReduceLossless, plans["FUSE_ALBD.PNG.KTX2"].Action);
        Assert.Equal((1024, 1024, 11), (plans["FUSE_ALBD.PNG.KTX2"].NewWidth, plans["FUSE_ALBD.PNG.KTX2"].NewHeight, plans["FUSE_ALBD.PNG.KTX2"].NewMipCount));
        Assert.Equal(512, plans["FUSE_COMP.PNG.KTX2"].NewWidth);
        Assert.Equal(PlannedAction.ReduceResample, plans["TAIL.PNG.DDS"].Action);
        Assert.Equal((1024, 1024, 1), (plans["TAIL.PNG.DDS"].NewWidth, plans["TAIL.PNG.DDS"].NewHeight, plans["TAIL.PNG.DDS"].NewMipCount));
        Assert.Equal(256, plans["PANEL_ALBD.PNG.KTX2"].NewWidth);
        Assert.True(plans["PANEL_ALBD.PNG.KTX2"].IsOverride);

        var big = ConversionPlanner.Plan(scan, Rules(8192, 8192, 8192)).ToDictionary(p => p.Texture.Name);
        Assert.All(big.Values, p => Assert.False(p.ChangesFile));
        Assert.Equal(PlannedAction.KeepAlreadySmall, big["FUSE_ALBD.PNG.KTX2"].Action);

        var original = ConversionPlanner.Plan(scan, Rules(TargetRules.Original, 512, 512)).ToDictionary(p => p.Texture.Name);
        Assert.Equal(PlannedAction.KeepRuleOriginal, original["FUSE_ALBD.PNG.KTX2"].Action);
    }

    [Fact]
    public void Complete_package_keeps_structure_and_updates_only_changed_layout_entries()
    {
        string src = BuildPackage(withTotalSize: true);
        var scan = PackageScanner.Scan(src);
        var plans = ConversionPlanner.Plan(scan, Rules(1024, 512, 512));
        string outParent = Path.Combine(_tmp.Path, "out");

        var result = PackageWriter.Write(scan, plans, new ConversionOptions(outParent, OutputContent.CompletePackage));

        string pkg = Path.Combine(outParent, "converted_my-livery", "my-livery");
        Assert.Equal(pkg, result.PackageDirectory);
        Assert.Equal(4, result.Reduced);
        Assert.True(File.Exists(result.ReportPath));
        Assert.False(File.Exists(Path.Combine(pkg, PackageWriter.ReportFileName))); // report stays outside the package
        Assert.DoesNotContain(Directory.GetDirectories(outParent), d => d.Contains(".d24k-"));

        // Same files, same folders.
        var srcFiles = Directory.GetFiles(src, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(src, f)).Order().ToList();
        var outFiles = Directory.GetFiles(pkg, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(pkg, f)).Order().ToList();
        Assert.Equal(srcFiles, outFiles);

        // Unchanged files are byte-identical; the texture without mipmaps is re-encoded at the new size.
        var tail = TextureFile.ReadInfo(Path.Combine(pkg, Livery, "texture.exterior", "TAIL.PNG.DDS"));
        Assert.Equal((1024, PixelFormat.BC3, 1), (tail.Width, tail.Format, tail.MipCount));
        foreach (string rel in new[] { Path.Combine(Livery, "livery.cfg"), Path.Combine(Livery, "texture.exterior", "FUSE_ALBD.PNG.KTX2.json") })
            Assert.Equal(File.ReadAllBytes(Path.Combine(src, rel)), File.ReadAllBytes(Path.Combine(pkg, rel)));

        Assert.Equal(1024, TextureFile.ReadInfo(Path.Combine(pkg, Livery, "texture.exterior", "FUSE_ALBD.PNG.KTX2")).Width);
        Assert.Equal(512, TextureFile.ReadInfo(Path.Combine(pkg, Livery, "texture.interior", "PANEL_ALBD.PNG.KTX2")).Width);

        // layout.json: same order and entries, sizes match the files on disk.
        var before = LayoutJson.Read(File.ReadAllText(Path.Combine(src, "layout.json")));
        var after = LayoutJson.Read(File.ReadAllText(Path.Combine(pkg, "layout.json")));
        Assert.Equal(before.Select(e => e.Path), after.Select(e => e.Path));
        Assert.Equal("MSFSLayoutGenerator.exe", after[0].Path);
        foreach (var e in after.Skip(1))
            Assert.Equal(new FileInfo(Path.Combine(pkg, e.Path)).Length, e.Size);
        var unchangedEntry = after.Single(e => e.Path.EndsWith("livery.cfg"));
        Assert.Equal(before.Single(e => e.Path.EndsWith("livery.cfg")), unchangedEntry);

        // manifest: total size updated with the same width.
        string manifest = File.ReadAllText(Path.Combine(pkg, "manifest.json"));
        Assert.Matches("\"total_package_size\": \"\\d{20}\"", manifest);
        Assert.DoesNotContain("00000000000000000000", manifest);
    }

    /// <summary>
    /// Add-on mod: a separate package next to the original – only the reduced textures with their .json/.FLAGS,
    /// its own layout.json (only its files) and a manifest.json that depends on the original and loads after it.
    /// </summary>
    [Fact]
    public void Add_on_mod_holds_only_reduced_textures_with_sidecars_and_its_own_layout_and_manifest()
    {
        string src = BuildPackage();
        var scan = PackageScanner.Scan(src);
        var plans = ConversionPlanner.Plan(scan, Rules(1024, TargetRules.Original, TargetRules.Original));
        string outParent = Path.Combine(_tmp.Path, "out");

        var result = PackageWriter.Write(scan, plans, new ConversionOptions(outParent, OutputContent.AddOnMod));

        string pkg = Path.Combine(outParent, "converted_my-livery", "zzz-downscaler24k-my-livery");
        Assert.Equal(pkg, result.PackageDirectory);
        string ext = Path.Combine(Livery, "texture.exterior");
        var files = Directory.GetFiles(pkg, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(pkg, f)).Order().ToList();
        Assert.Equal(new[]
        {
            Path.Combine(ext, "FUSE_ALBD.PNG.KTX2"), Path.Combine(ext, "FUSE_ALBD.PNG.KTX2.json"),
            Path.Combine(ext, "TAIL.PNG.DDS"), Path.Combine(ext, "TAIL.PNG.DDS.json"), Path.Combine(ext, "TAIL.PNG.DDS.FLAGS"),
            "layout.json", "manifest.json",
        }.Order(), files);
        // Sidecars are taken over unchanged; nothing of the untouched rest (livery.cfg, COMP, cockpit) is in the mod.
        foreach (string s in new[] { "FUSE_ALBD.PNG.KTX2.json", "TAIL.PNG.DDS.json", "TAIL.PNG.DDS.FLAGS" })
            Assert.Equal(File.ReadAllBytes(Path.Combine(src, ext, s)), File.ReadAllBytes(Path.Combine(pkg, ext, s)));

        // layout.json lists exactly the add-on's own files with their sizes.
        var layout = LayoutJson.Read(File.ReadAllText(Path.Combine(pkg, "layout.json")));
        Assert.Equal(files.Where(f => f is not ("layout.json" or "manifest.json")).Select(LayoutJson.ToLayoutPath).Order(StringComparer.Ordinal),
            layout.Select(e => e.Path).Order(StringComparer.Ordinal));
        Assert.All(layout, e => Assert.Equal(new FileInfo(Path.Combine(pkg, e.Path)).Length, e.Size));

        // manifest.json: depends on the original, MISC, loads after aircraft/liveries, own size.
        var m = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Path.Combine(pkg, "manifest.json")))!;
        Assert.Equal("my-livery", (string?)m["dependencies"]![0]!["name"]);
        Assert.Equal("1.2.3", (string?)m["dependencies"]![0]!["package_version"]);
        Assert.Equal("MISC", (string?)m["content_type"]);
        Assert.Equal("CUSTOM_SIMOBJECTS_PATCH", (string?)m["package_order_hint"]);
        Assert.Equal("1.37.19", (string?)m["minimum_game_version"]);
        Assert.Equal("Red – DownScaler24K", (string?)m["title"]);
        Assert.Equal(layout.Sum(e => e.Size).ToString().PadLeft(20, '0'), (string?)m["total_package_size"]);
    }

    [Fact]
    public void Generates_layout_when_the_package_has_none()
    {
        var scan = PackageScanner.Scan(BuildPackage(withLayout: false));
        var result = PackageWriter.Write(scan, ConversionPlanner.Plan(scan, TargetRules.Balanced with { ExteriorColor = 1024 }),
            new ConversionOptions(Path.Combine(_tmp.Path, "out"), OutputContent.CompletePackage));

        var layout = LayoutJson.Read(File.ReadAllText(Path.Combine(result.PackageDirectory, "layout.json")));
        Assert.DoesNotContain(layout, e => e.Path is "layout.json" or "manifest.json");
        Assert.Equal(layout.Select(e => e.Path).Order(StringComparer.Ordinal), layout.Select(e => e.Path));
        Assert.All(layout, e => Assert.Equal(new FileInfo(Path.Combine(result.PackageDirectory, e.Path)).Length, e.Size));
        Assert.Contains(result.Notes, n => n.Contains("keine layout.json"));
    }

    [Fact]
    public void Existing_output_is_only_replaced_when_allowed_and_created_by_DownScaler24K()
    {
        var scan = PackageScanner.Scan(BuildPackage());
        var plans = ConversionPlanner.Plan(scan, Rules(1024, 1024, 1024));
        string outParent = Path.Combine(_tmp.Path, "out");
        var opts = new ConversionOptions(outParent, OutputContent.CompletePackage);

        PackageWriter.Write(scan, plans, opts);
        Assert.Throws<IOException>(() => PackageWriter.Write(scan, plans, opts));
        PackageWriter.Write(scan, plans, opts with { OverwriteExisting = true });

        // A foreign folder with the same name is never deleted.
        string foreignParent = Path.Combine(_tmp.Path, "foreign");
        Directory.CreateDirectory(Path.Combine(foreignParent, "converted_my-livery"));
        File.WriteAllText(Path.Combine(foreignParent, "converted_my-livery", "mine.txt"), "keep");
        Assert.Throws<IOException>(() => PackageWriter.Write(scan, plans, new ConversionOptions(foreignParent, OutputContent.CompletePackage, OverwriteExisting: true)));
        Assert.True(File.Exists(Path.Combine(foreignParent, "converted_my-livery", "mine.txt")));
    }

    [Fact]
    public void Refuses_output_inside_the_source_and_leaves_nothing_behind_when_cancelled()
    {
        string src = BuildPackage();
        var scan = PackageScanner.Scan(src);
        var plans = ConversionPlanner.Plan(scan, Rules(1024, 1024, 1024));

        Assert.True(PackageWriter.Check(scan, plans, new ConversionOptions(src, OutputContent.CompletePackage)).InsideSource);
        Assert.Throws<InvalidOperationException>(() => PackageWriter.Write(scan, plans, new ConversionOptions(src, OutputContent.CompletePackage)));

        string outParent = Path.Combine(_tmp.Path, "out");
        Directory.CreateDirectory(outParent);
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => PackageWriter.Write(scan, plans, new ConversionOptions(outParent, OutputContent.CompletePackage), cancel: cts.Token));
        Assert.Empty(Directory.GetFileSystemEntries(outParent));
    }

    [Fact]
    public void Converts_a_real_example_package_with_valid_layout()
    {
        string? examples = FindExamples();
        if (examples is null) { output.WriteLine("Ordner Beispiele nicht gefunden – übersprungen."); return; }

        string src = Path.Combine(examples, "MS24 Format", "tfdi-md11-D-ALCD");
        var scan = PackageScanner.Scan(src);
        var plans = ConversionPlanner.Plan(scan, TargetRules.Balanced);
        string outParent = Path.Combine(_tmp.Path, "out");

        var sw = System.Diagnostics.Stopwatch.StartNew();
        var result = PackageWriter.Write(scan, plans, new ConversionOptions(outParent, OutputContent.CompletePackage));
        output.WriteLine($"{result.Reduced} verkleinert, {result.CopiedUnchanged} unverändert, Texturen {result.TextureBytesBefore / 1048576} → {result.TextureBytesAfter / 1048576} MB in {sw.Elapsed.TotalSeconds:0.0} s");

        var layout = LayoutJson.Read(File.ReadAllText(Path.Combine(result.PackageDirectory, "layout.json")));
        var original = LayoutJson.Read(File.ReadAllText(Path.Combine(src, "layout.json")));
        Assert.Equal(original.Select(e => e.Path), layout.Select(e => e.Path));
        Assert.All(layout, e => Assert.Equal(new FileInfo(Path.Combine(result.PackageDirectory, e.Path)).Length, e.Size));
        Assert.Equal(Directory.GetFiles(src, "*", SearchOption.AllDirectories).Length,
            Directory.GetFiles(result.PackageDirectory, "*", SearchOption.AllDirectories).Length);
        Assert.True(result.Reduced > 0);
        output.WriteLine(File.ReadAllText(result.ReportPath!).Split('\n').Take(16).Aggregate((a, b) => a + "\n" + b));
    }

    private static string? FindExamples()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (Directory.Exists(Path.Combine(dir.FullName, "Beispiele"))) return Path.Combine(dir.FullName, "Beispiele");
        return null;
    }
}
