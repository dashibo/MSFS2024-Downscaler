using System.Buffers.Binary;
using System.Security.Cryptography;
using DownScaler24K.Core.Backup;
using DownScaler24K.Core.Conversion;
using DownScaler24K.Core.Imaging;
using DownScaler24K.Core.Library;
using DownScaler24K.Core.Packages;
using DownScaler24K.Core.Textures;

namespace DownScaler24K.Core.Tests;

/// <summary>Cases found in the logic review of v1.2 – each one was a real error before.</summary>
[Collection("SimulatorCheck")]
public sealed class LogicReviewTests : IDisposable
{
    private readonly TempFolder _tmp = new();

    public LogicReviewTests() => SimulatorCheck.Override = () => [];

    public void Dispose()
    {
        SimulatorCheck.Override = null;
        _tmp.Dispose();
    }

    private static TextureEntry Entry(string path, TextureRole role = TextureRole.Color) => new()
    {
        RelativePath = Path.GetFileName(path),
        FullPath = path,
        FileLength = new FileInfo(path).Length,
        Info = TextureFile.ReadInfo(path),
        Role = role,
        Category = TextureCategory.ExteriorColor,
    };

    /// <summary>Uncompressed RGBA8 KTX2 (vkFormat 37) holding a smooth picture, one level.</summary>
    private string Rgba8Ktx2(string name, int w, int h)
    {
        var bytes = TestTextures.Ktx2(37, w, h, 1, PixelFormat.RGBA8);
        string path = TestTextures.WriteTemp(_tmp.Path, name, bytes);
        TestTextures.Gradient(w, h).Pixels.CopyTo(bytes, TextureFile.ReadInfo(path).Levels[0].Offset);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    private static readonly TargetRules To128 = new(128, 128, 128);
    private static readonly PlanOptions NoCompress = new(CompressUncompressed: false);

    // ---- Planner ----

    [Fact]
    public void Without_the_compress_option_an_uncompressed_texture_keeps_its_format_when_reduced()
    {
        string src = Rgba8Ktx2("u.ktx2", 256, 256);
        var plan = ConversionPlanner.Plan(Entry(src), To128, NoCompress);
        Assert.Equal((PlannedAction.ReduceResample, PixelFormat.RGBA8), (plan.Action, plan.OutputFormat));

        string dst = Path.Combine(_tmp.Path, "out", "u.ktx2");
        var result = TextureTranscoder.Write(ConversionPlanner.RequestFor(plan), dst);
        Assert.Equal((PixelFormat.RGBA8, 128, 128), (result.Format, result.Width, result.Height));
        Assert.Equal(37u, BinaryPrimitives.ReadUInt32LittleEndian(File.ReadAllBytes(dst).AsSpan(12)));   // still R8G8B8A8_UNORM
        Assert.Equal(plan.NewBytes, new FileInfo(dst).Length);

        // With the option on, the same texture is compressed.
        var compressed = ConversionPlanner.Plan(Entry(src), To128, new PlanOptions(CompressUncompressed: true));
        Assert.Equal((PlannedAction.Compress, PixelFormat.BC7), (compressed.Action, compressed.OutputFormat));
    }

    [Theory]
    [InlineData(2, 2)]
    [InlineData(3, 3)]
    [InlineData(4, 4)]
    public void Tiny_uncompressed_textures_are_left_alone_instead_of_failing_the_run(int w, int h)
    {
        string src = TestTextures.WriteTemp(_tmp.Path, "tiny.dds", TestTextures.DdsDx10(28, w, h, 1, PixelFormat.RGBA8));
        var plan = ConversionPlanner.Plan(Entry(src), new TargetRules(4096, 4096, 4096), new PlanOptions(CompressUncompressed: true));
        Assert.Equal(PlannedAction.KeepAlreadySmall, plan.Action);   // compressing would make the file larger
        Assert.False(plan.ChangesFile);
    }

    [Fact]
    public void Float_textures_with_mipmaps_are_reduced_losslessly_also_with_the_compress_option_on()
    {
        string src = TestTextures.WriteTemp(_tmp.Path, "hdr.dds", TestTextures.DdsDx10(10, 256, 256, 9, PixelFormat.RGBA16F));
        var entry = Entry(src);
        Assert.False(ConversionPlanner.IsCompressible(entry));
        var plan = ConversionPlanner.Plan(entry, To128, new PlanOptions(CompressUncompressed: true));
        Assert.Equal((PlannedAction.ReduceLossless, 1, 128), (plan.Action, plan.FirstLevel, plan.NewWidth));
        var result = TextureFile.WriteFromLevel(entry.Info!, plan.FirstLevel, Path.Combine(_tmp.Path, "out", "hdr.dds"));
        Assert.Equal((PixelFormat.RGBA16F, 128, 8), (result.Format, result.Width, result.MipCount));
    }

    [Theory]
    [InlineData(9u, PixelFormat.R8)]     // VK_FORMAT_R8_UNORM
    [InlineData(16u, PixelFormat.RG8)]   // VK_FORMAT_R8G8_UNORM
    public void One_and_two_channel_textures_are_reduced_in_their_own_format_without_the_compress_option(uint vk, PixelFormat format)
    {
        int bpp = format == PixelFormat.R8 ? 1 : 2;
        var bytes = TestTextures.Ktx2(vk, 256, 256, 1, format);
        string src = TestTextures.WriteTemp(_tmp.Path, $"{format}.ktx2", bytes);
        long offset = TextureFile.ReadInfo(src).Levels[0].Offset;
        for (int y = 0; y < 256; y++)
            for (int x = 0; x < 256; x++)
                for (int c = 0; c < bpp; c++) bytes[offset + (y * 256 + x) * bpp + c] = (byte)(c == 0 ? x : y);
        File.WriteAllBytes(src, bytes);

        var plan = ConversionPlanner.Plan(Entry(src, TextureRole.Material), To128, NoCompress);
        Assert.Equal((PlannedAction.ReduceResample, format), (plan.Action, plan.OutputFormat));
        string dst = Path.Combine(_tmp.Path, "out", Path.GetFileName(src));
        var result = TextureTranscoder.Write(ConversionPlanner.RequestFor(plan), dst);
        Assert.Equal((format, 128), (result.Format, result.Width));
        // Pixel (10, 20) of the result is the average of the 2×2 block at (20, 40): x ≈ 20.5, y ≈ 40.5.
        var img = TextureDecoder.DecodeRegion(result, 0, 10, 20, 1, 1);
        Assert.InRange(img.Pixels[0], 20, 21);
        if (bpp == 2) Assert.InRange(img.Pixels[1], 40, 41);
    }

    [Fact]
    public void A_tiny_ktx2_with_large_key_value_data_is_not_compressed_into_a_larger_file()
    {
        // 16×16 R8 = 256 bytes of pixels; BC4 would save 128 bytes, but the new header must not be underestimated.
        var bytes = TestTextures.Ktx2(9, 16, 16, 1, PixelFormat.R8, TestTextures.KeyValue("KTXwriter", new string('x', 1500)));
        string src = TestTextures.WriteTemp(_tmp.Path, "kv.ktx2", bytes);
        var plan = ConversionPlanner.Plan(Entry(src, TextureRole.Material), new TargetRules(4096, 4096, 4096), new PlanOptions(CompressUncompressed: true));
        Assert.Equal(PlannedAction.KeepAlreadySmall, plan.Action);
    }

    // ---- Texture code ----

    [Theory]
    [InlineData(1024, 2)]
    [InlineData(2, 1024)]
    [InlineData(512, 1)]
    public void Very_narrow_textures_are_recalculated_without_reading_past_their_edge(int w, int h)
    {
        string src = Rgba8Ktx2($"n{w}x{h}.ktx2", w, h);
        var plan = ConversionPlanner.Plan(Entry(src), new TargetRules(256, 256, 256), NoCompress);
        Assert.Equal(PlannedAction.ReduceResample, plan.Action);
        var result = TextureTranscoder.Write(ConversionPlanner.RequestFor(plan), Path.Combine(_tmp.Path, "out", Path.GetFileName(src)));
        Assert.Equal(256, result.MaxSide);
        Assert.Equal((plan.NewWidth, plan.NewHeight), (result.Width, result.Height));
        // Also the reduced view used for checks and previews.
        var small = TextureDecoder.DecodeLevelFitted(TextureFile.ReadInfo(src), 0, 64);
        Assert.Equal(64, Math.Max(small.Width, small.Height));
    }

    [Fact]
    public void Dds_mip_count_is_used_even_when_the_writer_forgot_the_flag()
    {
        var bytes = TestTextures.DdsLegacy("DXT5", 256, 256, 9, PixelFormat.BC3);
        uint flags = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(8));
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(8), flags & ~0x20000u);   // DDSD_MIPMAPCOUNT off, count stays 9
        string src = TestTextures.WriteTemp(_tmp.Path, "noflag.dds", bytes);
        var info = TextureFile.ReadInfo(src);
        Assert.Equal(9, info.MipCount);
        Assert.Equal(PlannedAction.ReduceLossless, ConversionPlanner.Plan(Entry(src), To128).Action);

        // A count the file does not hold is not believed.
        string cut = TestTextures.WriteTemp(_tmp.Path, "cut.dds", bytes[..(128 + 256 * 256)]);   // only level 0
        Assert.Equal(1, TextureFile.ReadInfo(cut).MipCount);
    }

    [Fact]
    public void Legacy_dds_without_alpha_channel_is_read_as_opaque()
    {
        var bytes = TestTextures.DdsLegacy("\0\0\0\0", 64, 64, 1, PixelFormat.RGBA8);
        var h = bytes.AsSpan();
        BinaryPrimitives.WriteUInt32LittleEndian(h[80..], 0x40);   // DDPF_RGB only – no ALPHAPIXELS (X8B8G8R8)
        BinaryPrimitives.WriteUInt32LittleEndian(h[88..], 32);
        BinaryPrimitives.WriteUInt32LittleEndian(h[92..], 0x000000FF);
        BinaryPrimitives.WriteUInt32LittleEndian(h[96..], 0x0000FF00);
        BinaryPrimitives.WriteUInt32LittleEndian(h[100..], 0x00FF0000);
        BinaryPrimitives.WriteUInt32LittleEndian(h[104..], 0);
        for (int p = 128; p < bytes.Length; p += 4) { bytes[p] = 200; bytes[p + 1] = 100; bytes[p + 2] = 50; bytes[p + 3] = 0; }   // X byte = 0
        string src = TestTextures.WriteTemp(_tmp.Path, "x8.dds", bytes);
        var info = TextureFile.ReadInfo(src);
        Assert.True(info.IgnoreAlpha);
        var img = TextureDecoder.DecodeRegion(info, 0, 0, 0, 64, 64);
        Assert.Equal((200, 100, 50, 255), (img.Pixels[0], img.Pixels[1], img.Pixels[2], img.Pixels[3]));
    }

    [Fact]
    public void Ktx2_level_count_zero_keeps_its_meaning_when_recalculated()
    {
        // levelCount 0 = one stored level, mipmaps are generated when loading.
        var img = TestTextures.Gradient(256, 256);
        var bytes = TestTextures.Ktx2(145, 256, 256, 1, PixelFormat.BC7);
        string src = TestTextures.WriteTemp(_tmp.Path, "lc0.ktx2", bytes);
        TextureEncoder.Encode(img, PixelFormat.BC7, false, false).CopyTo(bytes, TextureFile.ReadInfo(src).Levels[0].Offset);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(40), 0);
        File.WriteAllBytes(src, bytes);

        var plan = ConversionPlanner.Plan(Entry(src), To128);
        Assert.Equal(PlannedAction.ReduceResample, plan.Action);
        string dst = Path.Combine(_tmp.Path, "out", "lc0.ktx2");
        var result = TextureTranscoder.Write(ConversionPlanner.RequestFor(plan), dst);
        Assert.Equal((128, 1), (result.Width, result.MipCount));
        Assert.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(File.ReadAllBytes(dst).AsSpan(40)));
    }

    // ---- Scanner ----

    private static void MakePackage(string dir, int size = 1024)
    {
        Directory.CreateDirectory(Path.Combine(dir, "texture"));
        File.WriteAllText(Path.Combine(dir, "manifest.json"), $"{{ \"title\": \"{Path.GetFileName(dir)}\", \"total_package_size\": \"00000000000000000000\" }}");
        File.WriteAllBytes(Path.Combine(dir, "texture", "A.PNG.KTX2"), TestTextures.Ktx2(145, size, size, 11, PixelFormat.BC7));
    }

    [Fact]
    public void Backups_and_add_on_mods_inside_the_chosen_folder_are_not_read_in_as_mods()
    {
        string library = Path.Combine(_tmp.Path, "MSFS");
        MakePackage(Path.Combine(library, "Community", "plane-a"));
        MakePackage(Path.Combine(library, "Community", "plane-b"));
        // A fixed backup folder below the library, reports off (so no report file marks it): replace plane-a.
        string backups = Path.Combine(library, "Backups");
        var scan = PackageScanner.Scan(Path.Combine(library, "Community", "plane-a"));
        var replaced = PackageReplacer.Replace(scan, ConversionPlanner.Plan(scan, new TargetRules(512, 512, 512)), backups, "512", writeReport: false);
        Assert.True(File.Exists(Path.Combine(replaced.Backup.FilesDirectory, "manifest.json")));   // looks like a mod …
        // The automatic backup folder name, and an installed add-on mod.
        MakePackage(Path.Combine(library, BackupStore.FolderName, "plane-c", "2026-01-01_00-00-00", "Originale"));
        MakePackage(Path.Combine(library, "Community", PackageWriter.AddOnFolderName("plane-b")));

        // A real mod that happens to contain a file called backup.json is still a mod.
        MakePackage(Path.Combine(library, "Community", "plane-d"));
        File.WriteAllText(Path.Combine(library, "Community", "plane-d", "backup.json"), "{}");

        var found = FolderScanner.Scan(library);
        Assert.Equal(new[] { @"Community\plane-a", @"Community\plane-b", @"Community\plane-d" }, found.Packages.Select(p => p.RelativePath));
    }

    [Fact]
    public void A_drive_root_like_folder_keeps_its_trailing_separator()
    {
        // "E:\" must not become the drive-relative "E:". Checked with the path logic only (no second drive needed).
        string root = Path.GetPathRoot(_tmp.Path)!;
        Assert.Equal(root, Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)));
        Assert.Equal(root, new FolderScan { RootPath = root, Packages = [], Combined = PackageScanner.Scan(_tmp.Path) }.Name);
    }

    // ---- Writer ----

    [Fact]
    public void A_failed_first_mod_does_not_leave_an_output_folder_with_only_the_marker()
    {
        string community = Path.Combine(_tmp.Path, "Community");
        MakePackage(Path.Combine(community, "plane-a"));
        var scan = FolderScanner.Scan(Path.Combine(community, "plane-a")).Packages[0].Scan;
        var job = new PackageJob(scan, ConversionPlanner.Plan(scan, new TargetRules(512, 512, 512)), "plane-a");
        string output = Path.Combine(community, PackageWriter.CollectionFolder);

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => PackageWriter.WriteInto(output, job, new ConversionOptions(output, OutputContent.CompletePackage, WriteReport: false), cancel: cts.Token));
        Assert.False(Directory.Exists(output));   // otherwise the retry would be refused: "output folder already exists"

        // The retry works, and a later failure keeps what is already there.
        PackageWriter.WriteInto(output, job, new ConversionOptions(output, OutputContent.CompletePackage, WriteReport: false));
        Assert.True(Directory.Exists(Path.Combine(output, "plane-a")));
    }

    [Fact]
    public void A_read_only_original_does_not_block_the_complete_copy()
    {
        string pkg = Path.Combine(_tmp.Path, "Community", "plane-a");
        MakePackage(pkg);
        string manifest = Path.Combine(pkg, "manifest.json");
        File.SetAttributes(manifest, File.GetAttributes(manifest) | FileAttributes.ReadOnly);
        try
        {
            var scan = PackageScanner.Scan(pkg);
            var result = PackageWriter.Write(scan, ConversionPlanner.Plan(scan, new TargetRules(512, 512, 512)),
                new ConversionOptions(Path.Combine(_tmp.Path, "out"), OutputContent.CompletePackage, WriteReport: false));
            Assert.DoesNotContain("00000000000000000000", File.ReadAllText(Path.Combine(result.PackageDirectory, "manifest.json")));   // size was updated
            Assert.False(new FileInfo(Path.Combine(result.PackageDirectory, "manifest.json")).IsReadOnly);
        }
        finally { File.SetAttributes(manifest, FileAttributes.Normal); }
    }

    // ---- Replace with backup ----

    private static Dictionary<string, string> Hashes(string root) =>
        Directory.GetFiles(root, "*", SearchOption.AllDirectories)
            .ToDictionary(f => Path.GetRelativePath(root, f), f => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(f))));

    [Fact]
    public void A_backup_folder_that_would_put_the_backup_into_the_package_is_refused()
    {
        string community = Path.Combine(_tmp.Path, "Community");
        string pkg = Path.Combine(community, "plane-a");
        MakePackage(pkg);
        var before = Hashes(pkg);
        var scan = PackageScanner.Scan(pkg);
        var plans = ConversionPlanner.Plan(scan, new TargetRules(512, 512, 512));

        // Backup folder = the folder that holds the package: <backup>\plane-a\<time> would be inside the package.
        Assert.Throws<InvalidOperationException>(() => PackageReplacer.Replace(scan, plans, community, "512"));
        Assert.Throws<InvalidOperationException>(() => PackageReplacer.Replace(scan, plans, Path.Combine(pkg, "backup"), "512"));
        Assert.Equal(before, Hashes(pkg));
    }

    private sealed class SyncProgress(Action<ConversionProgress> report) : IProgress<ConversionProgress>
    {
        public void Report(ConversionProgress value) => report(value);
    }

    [Fact]
    public void Originals_that_cannot_be_put_back_after_a_failed_replace_stay_in_the_backup()
    {
        string pkg = Path.Combine(_tmp.Path, "Community", "plane-a");
        MakePackage(pkg);
        File.WriteAllText(Path.Combine(pkg, "layout.json"), LayoutJson.Build(null,
            [(@"texture\A.PNG.KTX2", new FileInfo(Path.Combine(pkg, "texture", "A.PNG.KTX2")).Length, DateTime.UtcNow)], new HashSet<string>()));
        var before = Hashes(pkg);
        string backups = Path.Combine(_tmp.Path, "backups");
        var scan = PackageScanner.Scan(pkg);
        var plans = ConversionPlanner.Plan(scan, new TargetRules(512, 512, 512));

        // layout.json is locked (the swap fails there), and the new texture is read-only, so the roll-back cannot
        // remove it again: the original texture cannot be put back.
        FileStream? layoutLock = null;
        var progress = new SyncProgress(p =>
        {
            if (p.Done != p.Total || p.Total == 0 || layoutLock is not null) return;
            string staged = Directory.GetFiles(backups, "A.PNG.KTX2", SearchOption.AllDirectories).Single(f => f.Contains(@"\_neu\"));
            File.SetAttributes(staged, FileAttributes.ReadOnly);
            layoutLock = new FileStream(Path.Combine(pkg, "layout.json"), FileMode.Open, FileAccess.Read, FileShare.Read);
        });

        IOException ex;
        try { ex = Assert.Throws<IOException>(() => PackageReplacer.Replace(scan, plans, backups, "512", progress, writeReport: false)); }
        finally { layoutLock?.Dispose(); }
        Assert.Contains("Backup", ex.Message);

        // The backup is still there and holds the original; it was NOT deleted with the failed run.
        var backup = Assert.Single(BackupStore.FindAll([backups]));
        Assert.Equal(BackupState.InProgress, backup.State);
        Assert.Equal([@"texture\A.PNG.KTX2"], backup.Files.Select(f => f.RelativePath));
        Assert.True(File.Exists(Path.Combine(backup.FilesDirectory, "texture", "A.PNG.KTX2")));
        Assert.NotNull(BackupStore.ActiveFor(pkg, [backups]));

        // Once the file can be removed again, "restore" finishes the job: the package is as before.
        File.SetAttributes(Path.Combine(pkg, "texture", "A.PNG.KTX2"), FileAttributes.Normal);
        var restored = PackageReplacer.Restore(backup);
        Assert.True(restored.BackupRemoved);
        Assert.Equal(before, Hashes(pkg));
    }

    [Fact]
    public void Two_packages_with_the_same_folder_name_get_separate_backup_folders()
    {
        string a = Path.Combine(_tmp.Path, "A", "plane"), b = Path.Combine(_tmp.Path, "B", "plane");
        MakePackage(a); MakePackage(b);
        string backups = Path.Combine(_tmp.Path, "backups");
        var rules = new TargetRules(512, 512, 512);
        var sa = PackageScanner.Scan(a); var sb = PackageScanner.Scan(b);
        var ra = PackageReplacer.Replace(sa, ConversionPlanner.Plan(sa, rules), backups, "512", writeReport: false);
        var rb = PackageReplacer.Replace(sb, ConversionPlanner.Plan(sb, rules), backups, "512", writeReport: false);   // within the same second
        Assert.NotEqual(ra.Backup.Directory, rb.Backup.Directory);
        Assert.Equal(2, BackupStore.FindAll([backups]).Count);
        Assert.NotNull(BackupStore.ActiveFor(a, [backups]));
        Assert.NotNull(BackupStore.ActiveFor(b, [backups]));
    }
}
