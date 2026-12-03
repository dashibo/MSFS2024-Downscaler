using System.Buffers.Binary;
using DownScaler24K.Core.Conversion;
using DownScaler24K.Core.Imaging;
using DownScaler24K.Core.Packages;
using DownScaler24K.Core.Textures;

namespace DownScaler24K.Core.Tests;

/// <summary>
/// Guards against the classic "pale / washed out" bug (an unintended sRGB / gamma lift): reduced, recalculated and
/// compressed textures must keep their brightness, their sRGB/UNORM flag and their colour-space description (DFD).
/// MSFS 2024 stores even colour textures as UNORM; the simulator applies the gamma itself.
/// </summary>
public sealed class ColourFidelityTests : IDisposable
{
    private readonly TempFolder _tmp = new();
    public void Dispose() => _tmp.Dispose();

    private const byte TransferLinear = 1, TransferSrgb = 2;

    /// <summary>Largest allowed brightness shift per channel (0–255). A gamma lift would shift mid tones by 40 and more.</summary>
    private const double MaxBias = 1.0;

    private static TextureEntry Entry(string path, TextureRole role) => new()
    {
        RelativePath = Path.GetFileName(path),
        FullPath = path,
        FileLength = new FileInfo(path).Length,
        Info = TextureFile.ReadInfo(path),
        Role = role,
        Category = role == TextureRole.Color ? TextureCategory.ExteriorColor : TextureCategory.ExteriorNormalMaterial,
    };

    /// <summary>Flat mid grey plus a smooth gradient – a lift shows on both.</summary>
    private static RgbaImage Picture(int size)
    {
        var img = TestTextures.Gradient(size, size);
        for (int y = 0; y < size / 4; y++)
            for (int x = 0; x < size; x++)
            {
                int o = (y * size + x) * 4;
                img.Pixels[o] = img.Pixels[o + 1] = img.Pixels[o + 2] = 128;
            }
        return img;
    }

    /// <summary>KTX2 whose levels hold the picture (encoded for BC formats), with a DFD stating the transfer function.</summary>
    private string Ktx2(string name, uint vk, PixelFormat format, RgbaImage img, int mips, byte transfer)
    {
        var bytes = TestTextures.Ktx2(vk, img.Width, img.Height, mips, format);
        int dfd = (int)BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(48));
        bytes[dfd + 13] = 1; bytes[dfd + 14] = transfer;                 // primaries BT.709, transfer function
        string path = TestTextures.WriteTemp(_tmp.Path, name, bytes);
        var info = TextureFile.ReadInfo(path);
        for (int i = 0; i < mips; i++)
        {
            var level = img.Downsample(1 << i);
            byte[] data = PixelFormatInfo.IsBlockCompressed(format) ? TextureEncoder.Encode(level, format, false, false) : level.Pixels;
            Assert.Equal(info.Levels[i].Length, data.Length);
            data.CopyTo(bytes, info.Levels[i].Offset);
        }
        File.WriteAllBytes(path, bytes);
        return path;
    }

    private static (uint Vk, byte Transfer, byte[] Dfd, byte[] Kvd) Ktx2Meta(string path)
    {
        byte[] f = File.ReadAllBytes(path);
        uint V(int o) => BinaryPrimitives.ReadUInt32LittleEndian(f.AsSpan(o));
        return (V(12), f[(int)V(48) + 14], f.AsSpan((int)V(48), (int)V(52)).ToArray(), f.AsSpan((int)V(56), (int)V(60)).ToArray());
    }

    private static void AssertSameBrightness(RgbaImage expected, RgbaImage actual)
    {
        Assert.Equal((expected.Width, expected.Height), (actual.Width, actual.Height));
        for (int c = 0; c < 3; c++)
        {
            double sum = 0;
            for (int p = c; p < expected.Pixels.Length; p += 4) sum += actual.Pixels[p] - expected.Pixels[p];
            double bias = sum / (expected.Pixels.Length / 4);
            Assert.True(Math.Abs(bias) <= MaxBias, $"Channel {"RGB"[c]} shifted by {bias:+0.00;-0.00} (allowed ±{MaxBias}).");
        }
        // Flat mid grey stays mid grey (a gamma lift would turn 128 into about 186).
        double grey = 0; int n = 0;
        for (int y = 2; y < actual.Height / 4 - 2; y++)
            for (int x = 2; x < actual.Width - 2; x++) { grey += actual.Pixels[(y * actual.Width + x) * 4]; n++; }
        Assert.InRange(grey / n, 127.0, 129.0);
    }

    [Theory]
    [InlineData(145u, false, TransferLinear, TextureRole.Color)]      // BC7 UNORM colour – how MSFS 2024 stores albedo
    [InlineData(146u, true, TransferSrgb, TextureRole.Color)]         // BC7 sRGB colour
    [InlineData(145u, false, TransferLinear, TextureRole.Material)]   // BC7 UNORM data texture
    public void Lossless_reduction_keeps_format_colour_space_and_pixels(uint vk, bool srgb, byte transfer, TextureRole role)
    {
        string src = Ktx2("a.ktx2", vk, PixelFormat.BC7, Picture(256), 9, transfer);
        var entry = Entry(src, role);
        Assert.Equal(srgb, entry.Info!.IsSrgb);
        var plan = ConversionPlanner.Plan(entry, new TargetRules(128, 128, 128));
        Assert.Equal(PlannedAction.ReduceLossless, plan.Action);

        string dst = Path.Combine(_tmp.Path, "out", "a.ktx2");
        var result = TextureFile.WriteFromLevel(entry.Info, plan.FirstLevel, dst);
        var (sv, st, sd, sk) = Ktx2Meta(src);
        var (dv, dt, dd, dk) = Ktx2Meta(dst);
        Assert.Equal((sv, st), (dv, dt));
        Assert.Equal(sd, dd);
        Assert.Equal(sk, dk);
        Assert.Equal(srgb, result.IsSrgb);
        // Identical pixels: level 0 of the result is level 1 of the source.
        Assert.Equal(TextureDecoder.DecodeLevelFitted(entry.Info, 1, 4096).Pixels, TextureDecoder.DecodeLevelFitted(result, 0, 4096).Pixels);
    }

    [Theory]
    [InlineData(145u, false, TransferLinear, TextureRole.Color)]
    [InlineData(146u, true, TransferSrgb, TextureRole.Color)]
    [InlineData(145u, false, TransferLinear, TextureRole.Material)]
    public void Recalculated_textures_keep_brightness_and_colour_space(uint vk, bool srgb, byte transfer, TextureRole role)
    {
        var picture = Picture(256);
        string src = Ktx2("r.ktx2", vk, PixelFormat.BC7, picture, 1, transfer);   // no mipmaps → recalculated
        var entry = Entry(src, role);
        var plan = ConversionPlanner.Plan(entry, new TargetRules(128, 128, 128));
        Assert.Equal(PlannedAction.ReduceResample, plan.Action);

        string dst = Path.Combine(_tmp.Path, "r_out.ktx2");
        var result = TextureTranscoder.Write(ConversionPlanner.RequestFor(plan), dst);
        Assert.Equal((PixelFormat.BC7, srgb, 128), (result.Format, result.IsSrgb, result.Width));
        var (sv, st, sd, _) = Ktx2Meta(src);
        var (dv, dt, dd, _) = Ktx2Meta(dst);
        Assert.Equal((sv, st), (dv, dt));
        Assert.Equal(sd, dd);
        var source = TextureDecoder.DecodeLevelFitted(entry.Info!, 0, 4096);
        AssertSameBrightness(source.Downsample(2), TextureDecoder.DecodeLevelFitted(result, 0, 4096));
    }

    /// <summary>
    /// Textures marked as transparent in their .json are averaged plainly, like the add-on makers' and the MSFS tools'
    /// own mip levels (measured on 531 real ones). Weighting by alpha shifted colours by up to 45 of 255.
    /// </summary>
    [Fact]
    public void Transparent_textures_are_recalculated_like_the_makers_own_mip_levels()
    {
        // Pixel checkerboard: opaque dark grey next to bright, almost transparent pixels – every reduced pixel mixes both.
        var picture = new RgbaImage(256, 256);
        for (int y = 0; y < 256; y++)
            for (int x = 0; x < 256; x++)
            {
                int o = (y * 256 + x) * 4;
                bool left = (x + y) % 2 == 0;
                byte v = left ? (byte)60 : (byte)230;
                picture.Pixels[o] = picture.Pixels[o + 1] = picture.Pixels[o + 2] = v;
                picture.Pixels[o + 3] = left ? (byte)255 : (byte)20;
            }
        var bytes = TestTextures.Ktx2(37, 256, 256, 1, PixelFormat.RGBA8);
        string src = TestTextures.WriteTemp(_tmp.Path, "t.ktx2", bytes);
        picture.Pixels.CopyTo(bytes, TextureFile.ReadInfo(src).Levels[0].Offset);
        File.WriteAllBytes(src, bytes);
        var entry = new TextureEntry
        {
            RelativePath = "t.ktx2", FullPath = src, FileLength = bytes.Length, Info = TextureFile.ReadInfo(src),
            Role = TextureRole.Color, Category = TextureCategory.ExteriorColor,
            Sidecar = new TextureSidecar(["FL_BITMAP_TRANSPARENT"], HasTransparency: true),
        };

        var request = TranscodeRequest.For(entry, 2, generateMipmaps: false);
        Assert.False(request.AlphaWeighted);
        var top = Resampler.ReduceFromFile(entry.Info!, 2, request.Mode, request.AlphaWeighted);
        var plain = Resampler.Reduce(picture, 2, request.Mode, alphaWeighted: false);
        Assert.Equal(plain.Pixels, top.Pixels);
        // Alpha weighting would have given the dark grey alone – far from the maker's average.
        Assert.NotEqual(Resampler.Reduce(picture, 2, request.Mode, alphaWeighted: true).Pixels[0], top.Pixels[0]);
    }

    [Theory]
    [InlineData(37u, false, 145u, TransferLinear)]   // R8G8B8A8_UNORM → BC7_UNORM
    [InlineData(43u, true, 146u, TransferSrgb)]      // R8G8B8A8_SRGB  → BC7_SRGB
    public void Compressed_textures_keep_brightness_and_the_sRGB_flag(uint vk, bool srgb, uint expectedVk, byte expectedTransfer)
    {
        var picture = Picture(256);
        string src = Ktx2("c.ktx2", vk, PixelFormat.RGBA8, picture, 1, expectedTransfer);
        var entry = Entry(src, TextureRole.Color);
        Assert.Equal(srgb, entry.Info!.IsSrgb);
        var plan = ConversionPlanner.Plan(entry, new TargetRules(4096, 4096, 4096), new PlanOptions(CompressUncompressed: true));
        Assert.Equal(PlannedAction.Compress, plan.Action);

        string outDir = Path.Combine(_tmp.Path, "compressed");
        string dst = Path.Combine(outDir, plan.Texture.RelativePath);
        var result = TextureTranscoder.Write(ConversionPlanner.RequestFor(plan), dst);
        var (dv, dt, _, _) = Ktx2Meta(dst);
        Assert.Equal((expectedVk, expectedTransfer, srgb), (dv, dt, result.IsSrgb));
        AssertSameBrightness(picture, TextureDecoder.DecodeLevelFitted(result, 0, 4096));
        // The check after the run confirms it, too.
        var check = CompressionCheck.Run([plan], outDir);
        Assert.Equal((1, 0), (check.Checked, check.Problems.Count));
    }

    [Theory]
    [InlineData(28u, false)]   // DXGI R8G8B8A8_UNORM      → BC7_UNORM
    [InlineData(29u, true)]    // DXGI R8G8B8A8_UNORM_SRGB → BC7_UNORM_SRGB
    public void Msfs2020_dds_compression_keeps_brightness_and_the_sRGB_flag(uint dxgi, bool srgb)
    {
        var picture = Picture(256);
        var bytes = TestTextures.DdsDx10(dxgi, 256, 256, 1, PixelFormat.RGBA8);
        picture.Pixels.CopyTo(bytes, 148);
        string src = TestTextures.WriteTemp(_tmp.Path, "d.dds", bytes);
        var entry = Entry(src, TextureRole.Color);
        Assert.Equal(srgb, entry.Info!.IsSrgb);
        var plan = ConversionPlanner.Plan(entry, new TargetRules(4096, 4096, 4096), new PlanOptions(CompressUncompressed: true));
        Assert.Equal(PlannedAction.Compress, plan.Action);

        var result = TextureTranscoder.Write(ConversionPlanner.RequestFor(plan), Path.Combine(_tmp.Path, "d_out.dds"));
        Assert.Equal((PixelFormat.BC7, srgb), (result.Format, result.IsSrgb));
        AssertSameBrightness(picture, TextureDecoder.DecodeLevelFitted(result, 0, 4096));
    }
}
