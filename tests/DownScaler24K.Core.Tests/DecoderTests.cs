using System.Buffers.Binary;
using DownScaler24K.Core.Imaging;
using DownScaler24K.Core.Textures;
using Xunit.Abstractions;

namespace DownScaler24K.Core.Tests;

public sealed class DecoderTests(ITestOutputHelper output) : IDisposable
{
    private readonly TempFolder _tmp = new();
    public void Dispose() => _tmp.Dispose();

    /// <summary>DDS whose first level is filled with one repeated block.</summary>
    private string DdsWithBlock(string fourCC, PixelFormat format, int size, byte[] block)
    {
        var bytes = TestTextures.DdsLegacy(fourCC, size, size, 1, format);
        for (int o = 128; o < bytes.Length; o += block.Length) block.CopyTo(bytes, o);
        return TestTextures.WriteTemp(_tmp.Path, Guid.NewGuid() + ".dds", bytes);
    }

    [Fact]
    public void Decodes_bc1_colours()
    {
        // c0 = pure red (565), c1 = pure blue, all indices 0 → red; c0 > c1 means opaque 4-colour mode.
        byte[] block = [0x00, 0xF8, 0x1F, 0x00, 0, 0, 0, 0];
        var img = TextureDecoder.DecodeRegion(TextureFile.ReadInfo(DdsWithBlock("DXT1", PixelFormat.BC1, 16, block)), 0, 0, 0, 16, 16);

        Assert.Equal((16, 16), (img.Width, img.Height));
        Assert.Equal([255, 0, 0, 255], img.Pixels[..4]);
    }

    [Fact]
    public void Decodes_signed_bc5_normal_maps_with_reconstructed_z()
    {
        // Both channels: endpoints 0/0 → normal (0, 0, 1) → (128, 128, 255).
        byte[] block = new byte[16];
        var img = TextureDecoder.DecodeRegion(TextureFile.ReadInfo(DdsWithBlock("BC5S", PixelFormat.BC5, 8, block)), 0, 0, 0, 8, 8);
        Assert.InRange(img.Pixels[0], 127, 128);
        Assert.InRange(img.Pixels[1], 127, 128);
        Assert.Equal(255, img.Pixels[2]);

        // Unsigned BC4: endpoint 0 = 255, all indices 0 → white.
        byte[] bc4 = [255, 0, 0, 0, 0, 0, 0, 0];
        var grey = TextureDecoder.DecodeRegion(TextureFile.ReadInfo(DdsWithBlock("BC4U", PixelFormat.BC4, 8, bc4)), 0, 0, 0, 8, 8);
        Assert.Equal([255, 255, 255, 255], grey.Pixels[..4]);
    }

    [Fact]
    public void Decodes_uncompressed_regions_exactly()
    {
        string path = TestTextures.WriteTemp(_tmp.Path, "a.ktx2", TestTextures.Ktx2(37, 64, 32, 1, PixelFormat.RGBA8));
        var info = TextureFile.ReadInfo(path);
        var all = File.ReadAllBytes(path);
        var region = TextureDecoder.DecodeRegion(info, 0, 10, 5, 7, 3);

        Assert.Equal((7, 3), (region.Width, region.Height));
        long src = info.Levels[0].Offset + (5L * 64 + 10) * 4;
        Assert.Equal(all.AsSpan((int)src, 7 * 4).ToArray(), region.Pixels[..(7 * 4)]);
    }

    [Fact]
    public void Region_and_fitted_decode_agree_with_full_decode()
    {
        string path = TestTextures.WriteTemp(_tmp.Path, "a.dds", TestTextures.DdsDx10(98, 64, 64, 7, PixelFormat.BC7));
        var info = TextureFile.ReadInfo(path);
        var full = TextureDecoder.DecodeRegion(info, 0, 0, 0, 64, 64);

        var part = TextureDecoder.DecodeRegion(info, 0, 13, 9, 20, 30);
        Assert.Equal(full.Crop(13, 9, 20, 30).Pixels, part.Pixels);

        var fitted = TextureDecoder.DecodeLevelFitted(info, 0, 16);
        Assert.Equal((16, 16), (fitted.Width, fitted.Height));
        Assert.Equal(full.Downsample(4).Pixels, fitted.Pixels);
    }

    [Fact]
    public void Stored_mip_levels_match_the_downsampled_top_level_in_example_textures()
    {
        string? examples = Examples();
        if (examples is null) { output.WriteLine("Ordner Beispiele nicht gefunden – übersprungen."); return; }

        // One 8K texture per container/format with mipmaps.
        var picks = Directory.EnumerateFiles(examples, "*", SearchOption.AllDirectories)
            .Where(TextureFile.IsTextureFileName)
            .Where(p => !p.Contains(@"\converted_", StringComparison.OrdinalIgnoreCase))
            .Select(TextureFile.ReadInfo)
            .Where(i => i.HasMipmaps && i.MaxSide >= 4096 && TextureDecoder.CanDecode(i.Format))
            .GroupBy(i => (i.Container, i.Format))
            .Select(g => g.First())
            .ToList();
        Assert.NotEmpty(picks);

        foreach (var info in picks)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var fromTop = TextureDecoder.DecodeLevelFitted(info, 0, 256);
            long topMs = sw.ElapsedMilliseconds;
            int level = info.FirstLevelForTarget(256)!.Value;
            var stored = TextureDecoder.DecodeRegion(info, level, 0, 0, 256, 256);
            double diff = MeanAbsDiff(fromTop, stored);

            sw.Restart();
            var crop = TextureDecoder.DecodeRegion(info, 0, info.Width / 2, info.Height / 2, 640, 640);
            output.WriteLine($"{info.Container} {info.Format} {info.Width}²: Gesamtbild auf 256 in {topMs} ms, 640er-Ausschnitt in {sw.ElapsedMilliseconds} ms, Abweichung zur gespeicherten Stufe {diff:0.0}/255 – {Path.GetFileName(info.Path)}");

            Assert.Equal((640, 640), (crop.Width, crop.Height));
            Assert.True(diff < 12, $"Mip-Stufe weicht zu stark ab ({diff:0.0}) – {info.Path}");
        }
    }

    private static double MeanAbsDiff(RgbaImage a, RgbaImage b)
    {
        Assert.Equal((a.Width, a.Height), (b.Width, b.Height));
        long sum = 0;
        for (int i = 0; i < a.Pixels.Length; i += 4)
            for (int c = 0; c < 3; c++) sum += Math.Abs(a.Pixels[i + c] - b.Pixels[i + c]);
        return sum / (a.Pixels.Length / 4.0 * 3);
    }

    private static string? Examples()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (Directory.Exists(Path.Combine(dir.FullName, "Beispiele"))) return Path.Combine(dir.FullName, "Beispiele");
        return null;
    }
}
