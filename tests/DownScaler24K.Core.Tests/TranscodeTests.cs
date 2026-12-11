using System.Buffers.Binary;
using DownScaler24K.Core.Conversion;
using DownScaler24K.Core.Imaging;
using DownScaler24K.Core.Packages;
using DownScaler24K.Core.Textures;
using Xunit.Abstractions;

namespace DownScaler24K.Core.Tests;

public sealed class TranscodeTests(ITestOutputHelper output) : IDisposable
{
    private readonly TempFolder _tmp = new();
    public void Dispose() => _tmp.Dispose();

    private static TextureEntry Entry(string path, TextureRole role = TextureRole.Color, TextureSidecar? sidecar = null) => new()
    {
        RelativePath = Path.GetFileName(path),
        FullPath = path,
        FileLength = new FileInfo(path).Length,
        Info = TextureFile.ReadInfo(path),
        Sidecar = sidecar,
        Role = role,
        Category = TextureCategory.ExteriorColor,
    };

    [Fact]
    public void Srgb_colours_are_averaged_in_linear_light()
    {
        // 1-pixel black/white checkerboard. Correct sRGB average is ~188, a naive average 128.
        var img = new RgbaImage(4, 4);
        for (int i = 0; i < 16; i++)
        {
            byte v = (byte)(((i % 4) + (i / 4)) % 2 == 0 ? 0 : 255);
            img.Pixels[i * 4] = img.Pixels[i * 4 + 1] = img.Pixels[i * 4 + 2] = v;
            img.Pixels[i * 4 + 3] = 255;
        }
        Assert.InRange(Resampler.Reduce(img, 2, SampleMode.Srgb, false).Pixels[0], 186, 190);
        Assert.InRange(Resampler.Reduce(img, 2, SampleMode.Linear, false).Pixels[0], 127, 128);
    }

    [Fact]
    public void Comp_textures_average_occlusion_in_linear_light_and_roughness_metal_as_stored()
    {
        // Same checkerboard in all channels: red (occlusion) must come out like a colour, green and blue plain.
        var img = new RgbaImage(4, 4);
        for (int i = 0; i < 16; i++)
        {
            byte v = (byte)(((i % 4) + (i / 4)) % 2 == 0 ? 0 : 255);
            img.Pixels[i * 4] = img.Pixels[i * 4 + 1] = img.Pixels[i * 4 + 2] = v;
            img.Pixels[i * 4 + 3] = (byte)(v / 2);
        }
        var r = Resampler.Reduce(img, 2, SampleMode.OcclusionRoughMetal, false);
        Assert.InRange(r.Pixels[0], 186, 190);
        Assert.InRange(r.Pixels[1], 127, 128);
        Assert.InRange(r.Pixels[2], 127, 128);
        Assert.InRange(r.Pixels[3], 63, 64);   // alpha: plain
        // A flat texture stays exactly as it is in every channel.
        var flat = new RgbaImage(2, 2, [.. Enumerable.Repeat(new byte[] { 90, 140, 200, 255 }, 4).SelectMany(p => p)]);
        Assert.Equal(new byte[] { 90, 140, 200, 255 }, Resampler.Reduce(flat, 2, SampleMode.OcclusionRoughMetal, false).Pixels);
    }

    [Theory]
    // MSFS 2024 COMP textures (flag or name) get the occlusion-aware averaging …
    [InlineData("A_COMP.PNG.KTX2", TextureRole.Material, true, PixelFormat.BC7, SampleMode.OcclusionRoughMetal)]
    [InlineData("A_COMP.PNG.KTX2", TextureRole.Material, false, PixelFormat.BC1, SampleMode.OcclusionRoughMetal)]
    [InlineData("A_M.PNG.KTX2", TextureRole.Material, true, PixelFormat.RGBA8, SampleMode.OcclusionRoughMetal)]
    // … everything else keeps its mode: MSFS 2020, other material names without the flag, single channel, colour.
    [InlineData("A_COMP.PNG.DDS", TextureRole.Material, true, PixelFormat.BC3, SampleMode.Linear)]
    [InlineData("A_M.PNG.KTX2", TextureRole.Material, false, PixelFormat.BC7, SampleMode.Linear)]
    [InlineData("A_COMP.PNG.KTX2", TextureRole.Material, true, PixelFormat.R8, SampleMode.Linear)]
    [InlineData("A_COMP.PNG.KTX2", TextureRole.Linear, false, PixelFormat.BC7, SampleMode.Linear)]
    [InlineData("A_ALBD.PNG.KTX2", TextureRole.Color, false, PixelFormat.BC7, SampleMode.Srgb)]
    [InlineData("A_N.PNG.KTX2", TextureRole.Normal, false, PixelFormat.BC5, SampleMode.Normal)]
    public void Averaging_mode_follows_role_flag_and_simulator(string name, TextureRole role, bool metalRoughAoFlag, PixelFormat format, SampleMode expected)
    {
        var info = new TextureInfo
        {
            Path = name, Container = name.EndsWith(".DDS") ? TextureContainer.Dds : TextureContainer.Ktx2, Format = format,
            Width = 4, Height = 4, Levels = [new MipLevel(0, 4, 4, 0, 16)], FileLength = 16,
        };
        var sidecar = new TextureSidecar(metalRoughAoFlag ? ["FL_BITMAP_METAL_ROUGH_AO_DATA", "FL_BITMAP_NO_GAMMA_CORRECTION"] : [], false);
        var entry = new TextureEntry
        {
            RelativePath = name, FullPath = Path.Combine(@"C:\pkg", name), FileLength = 16, Info = info, Sidecar = sidecar,
            Role = role, Category = TextureCategory.ExteriorNormalMaterial,
        };
        Assert.Equal(expected, TranscodeRequest.For(entry, 2, generateMipmaps: false).Mode);
    }

    [Fact]
    public void Normals_are_renormalised_and_transparent_pixels_do_not_bleed()
    {
        // Two normals tilted left and right average to straight up.
        var n = new RgbaImage(2, 2);
        for (int i = 0; i < 4; i++)
        {
            n.Pixels[i * 4] = (byte)(i % 2 == 0 ? 37 : 218); // x ≈ −0.71 / +0.71
            n.Pixels[i * 4 + 1] = 128; n.Pixels[i * 4 + 2] = 218; n.Pixels[i * 4 + 3] = 255;
        }
        var r = Resampler.Reduce(n, 2, SampleMode.Normal, false);
        Assert.InRange(r.Pixels[0], 126, 130);
        Assert.Equal(255, r.Pixels[2]);

        // Red opaque pixel next to transparent black: with alpha weighting the colour stays red.
        var a = new RgbaImage(2, 1, [255, 0, 0, 255, 0, 0, 0, 0]);
        var weighted = Resampler.Reduce(new RgbaImage(2, 2, [.. a.Pixels, .. a.Pixels]), 2, SampleMode.Srgb, alphaWeighted: true);
        Assert.Equal(255, weighted.Pixels[0]);
        Assert.InRange(weighted.Pixels[3], 127, 128);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Own_bc5_encoder_round_trips_normals(bool signed)
    {
        var img = new RgbaImage(64, 64);
        for (int y = 0; y < 64; y++)
            for (int x = 0; x < 64; x++)
            {
                int o = (y * 64 + x) * 4;
                double nx = (x - 32) / 64.0, ny = (y - 32) / 64.0, nz = Math.Sqrt(1 - nx * nx - ny * ny);
                img.Pixels[o] = (byte)Math.Round((nx * 0.5 + 0.5) * 255);
                img.Pixels[o + 1] = (byte)Math.Round((ny * 0.5 + 0.5) * 255);
                img.Pixels[o + 2] = (byte)Math.Round((nz * 0.5 + 0.5) * 255);
                img.Pixels[o + 3] = 255;
            }
        var back = TextureTranscoder.SimulateCompression(img, PixelFormat.BC5, signed);
        Assert.True(TextureTranscoder.MeanDifference(img, back, channels: 2) < 2.0);
    }

    [Theory]
    [InlineData("DXT1", PixelFormat.BC1)]
    [InlineData("DXT5", PixelFormat.BC3)]
    public void Texture_without_mipmaps_is_resampled_in_its_own_format(string fourCC, PixelFormat format)
    {
        string src = TestTextures.WriteTemp(_tmp.Path, "a.dds", TestTextures.DdsFromImage(fourCC, format, TestTextures.Gradient(512, 256)));
        var plan = ConversionPlanner.Plan(Entry(src), new TargetRules(128, 128, 128));
        Assert.Equal(PlannedAction.ReduceResample, plan.Action);
        Assert.Equal(4, plan.Factor);

        string dst = Path.Combine(_tmp.Path, "out", "a.dds");
        var result = TextureTranscoder.Write(ConversionPlanner.RequestFor(plan), dst);

        Assert.Equal((128, 64, 1, format), (result.Width, result.Height, result.MipCount, result.Format));
        Assert.Equal(TextureContainer.Dds, result.Container);
        Assert.Equal(plan.NewBytes, result.FileLength);
        Assert.False(File.Exists(dst + ".d24k.tmp"));
    }

    [Fact]
    public void Mipmaps_can_be_generated_for_resampled_textures()
    {
        string src = TestTextures.WriteTemp(_tmp.Path, "a.dds", TestTextures.DdsFromImage("DXT5", PixelFormat.BC3, TestTextures.Gradient(256, 256)));
        var plan = ConversionPlanner.Plan(Entry(src), new TargetRules(128, 128, 128), new PlanOptions(GenerateMipmaps: true));
        Assert.True(plan.GeneratesMipmaps);
        Assert.Equal(8, plan.NewMipCount);

        var result = TextureTranscoder.Write(ConversionPlanner.RequestFor(plan), Path.Combine(_tmp.Path, "b.dds"));
        Assert.Equal(8, result.MipCount);
        Assert.Equal((1, 1), (result.Levels[^1].Width, result.Levels[^1].Height));
        Assert.Equal(result.FileLength, result.Levels[^1].Offset + result.Levels[^1].Length);

        // Level 1 looks like level 0 reduced.
        var l0 = TextureDecoder.DecodeRegion(result, 0, 0, 0, 128, 128).Downsample(2);
        var l1 = TextureDecoder.DecodeRegion(result, 1, 0, 0, 64, 64);
        Assert.True(TextureTranscoder.MeanDifference(l0, l1) < 6);
    }

    [Fact]
    public void Uncompressed_dds_is_compressed_to_bc7_with_dx10_header()
    {
        var bytes = TestTextures.DdsLegacy("\0\0\0\0", 128, 128, 1, PixelFormat.RGBA8);
        var h = bytes.AsSpan();
        BinaryPrimitives.WriteUInt32LittleEndian(h[80..], 0x41);   // RGB | ALPHAPIXELS
        BinaryPrimitives.WriteUInt32LittleEndian(h[88..], 32);
        BinaryPrimitives.WriteUInt32LittleEndian(h[92..], 0x000000FF);
        BinaryPrimitives.WriteUInt32LittleEndian(h[96..], 0x0000FF00);
        BinaryPrimitives.WriteUInt32LittleEndian(h[100..], 0x00FF0000);
        BinaryPrimitives.WriteUInt32LittleEndian(h[104..], 0xFF000000);
        TestTextures.Gradient(128, 128).Pixels.CopyTo(bytes, 128);
        string src = TestTextures.WriteTemp(_tmp.Path, "u.dds", bytes);
        Assert.Equal(PixelFormat.RGBA8, TextureFile.ReadInfo(src).Format);

        var plan = ConversionPlanner.Plan(Entry(src), new TargetRules(4096, 4096, 4096));
        Assert.Equal(PlannedAction.Compress, plan.Action);
        var result = TextureTranscoder.Write(ConversionPlanner.RequestFor(plan), Path.Combine(_tmp.Path, "c.dds"));

        Assert.Equal((PixelFormat.BC7, 128, 148L), (result.Format, result.Width, result.Levels[0].Offset));
        Assert.True(result.FileLength < bytes.Length / 3);
        Assert.Equal(PlannedAction.KeepRuleOriginal, ConversionPlanner.Plan(Entry(src), new TargetRules(0, 0, 0)).Action);
        Assert.Equal(PlannedAction.KeepAlreadySmall, ConversionPlanner.Plan(Entry(src), new TargetRules(4096, 4096, 4096), new PlanOptions(CompressUncompressed: false)).Action);

        // Checked afterwards: the written file is really BC7 and smaller; an uncompressed file in its place is reported.
        string done = Path.Combine(_tmp.Path, "done"), wrong = Path.Combine(_tmp.Path, "wrong");
        Directory.CreateDirectory(done); Directory.CreateDirectory(wrong);
        File.Copy(Path.Combine(_tmp.Path, "c.dds"), Path.Combine(done, "u.dds"));
        File.Copy(src, Path.Combine(wrong, "u.dds"));
        Assert.Equal((1, 0), (CompressionCheck.Run([plan], done).Checked, CompressionCheck.Run([plan], done).Problems.Count));
        var bad = CompressionCheck.Run([plan], wrong);
        Assert.Equal(0, bad.Checked);
        Assert.Contains("nicht komprimiert", Assert.Single(bad.Problems));
        Assert.Contains(Path.Combine(wrong, "u.dds"), bad.Problems[0]);
    }

    [Fact]
    public void Uncompressed_ktx2_gets_bc7_format_and_matching_format_descriptor()
    {
        var file = TestTextures.Ktx2(37, 64, 64, 7, PixelFormat.RGBA8, TestTextures.KeyValue("KTXwriter", "x"));
        var info0 = TextureFile.ReadInfo(TestTextures.WriteTemp(_tmp.Path, "probe.ktx2", file));
        // Replace the noise of level 0 with a smooth picture.
        TestTextures.Gradient(64, 64).Pixels.CopyTo(file, (int)info0.Levels[0].Offset);
        string src = TestTextures.WriteTemp(_tmp.Path, "u.ktx2", file);

        var plan = ConversionPlanner.Plan(Entry(src), new TargetRules(4096, 4096, 4096));
        var result = TextureTranscoder.Write(ConversionPlanner.RequestFor(plan), Path.Combine(_tmp.Path, "c.ktx2"));

        var bytes = File.ReadAllBytes(result.Path);
        Assert.Equal(145u, BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(12)));   // VK_FORMAT_BC7_UNORM_BLOCK
        Assert.Equal(PixelFormat.BC7, result.Format);
        Assert.Equal(7, result.MipCount);                                              // the original had mipmaps
        uint dfdOff = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(48));
        Assert.Equal(134, bytes[dfdOff + 12]);                                          // KHR_DF_MODEL_BC7
        Assert.Equal(16, bytes[dfdOff + 20]);                                           // bytesPlane0
        Assert.Equal((3, 3), (bytes[dfdOff + 16], bytes[dfdOff + 17]));                 // 4×4 blocks
    }

    [Fact]
    public void Real_example_textures_without_mipmaps_are_resampled()
    {
        string? examples = Examples();
        if (examples is null) { output.WriteLine("Ordner Beispiele nicht gefunden – übersprungen."); return; }

        var picks = Directory.EnumerateFiles(examples, "*", SearchOption.AllDirectories)
            .Where(TextureFile.IsTextureFileName)
            .Where(p => !p.Contains(@"\converted_", StringComparison.OrdinalIgnoreCase))
            .Select(p => (Path: p, Info: TextureFile.ReadInfo(p)))
            .Where(t => !t.Info.HasMipmaps && t.Info.MaxSide >= 4096)
            .GroupBy(t => (t.Info.Container, t.Info.Format))
            .Select(g => g.OrderBy(t => t.Info.FileLength).First())
            .ToList();
        Assert.NotEmpty(picks);

        foreach (var (path, info) in picks)
        {
            var sidecar = PackageScanner.ReadSidecar(path + ".json");
            var role = TextureClassifier.Role(Path.GetFileName(path), sidecar, info.Format);
            var entry = Entry(path, role, sidecar);
            var plan = ConversionPlanner.Plan(entry, new TargetRules(2048, 2048, 2048));
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var result = TextureTranscoder.Write(ConversionPlanner.RequestFor(plan), Path.Combine(_tmp.Path, Guid.NewGuid() + Path.GetExtension(path)));
            output.WriteLine($"{info.Container} {info.Format} {info.Width}² ({role}) → {result.Width}² in {sw.Elapsed.TotalSeconds:0.0} s, {info.FileLength / 1048576.0:0.0} → {result.FileLength / 1048576.0:0.0} MB – {Path.GetFileName(path)}");
            Assert.Equal(2048, result.MaxSide);
            Assert.Equal(info.Format, result.Format);
        }
    }

    private static string? Examples()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (Directory.Exists(Path.Combine(dir.FullName, "Beispiele"))) return Path.Combine(dir.FullName, "Beispiele");
        return null;
    }
}
