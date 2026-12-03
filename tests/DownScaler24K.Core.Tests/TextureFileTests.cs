using System.Buffers.Binary;
using DownScaler24K.Core.Textures;

namespace DownScaler24K.Core.Tests;

public sealed class TextureFileTests : IDisposable
{
    private readonly TempFolder _tmp = new();
    public void Dispose() => _tmp.Dispose();

    [Fact]
    public void Reads_legacy_DXT5_dds_with_full_mip_chain()
    {
        string path = TestTextures.WriteTemp(_tmp.Path, "a.dds", TestTextures.DdsLegacy("DXT5", 256, 256, 9, PixelFormat.BC3));
        var info = TextureFile.ReadInfo(path);

        Assert.Equal(TextureContainer.Dds, info.Container);
        Assert.Equal(PixelFormat.BC3, info.Format);
        Assert.Equal(9, info.MipCount);
        Assert.Equal(128, info.Levels[0].Offset);
        Assert.Equal(256 * 256, info.Levels[0].Length);
        Assert.Equal(16, info.Levels[^1].Length); // 1×1 still occupies one 4×4 block
        Assert.Equal(info.FileLength, info.Levels[^1].Offset + info.Levels[^1].Length);
        Assert.True(info.IsSupported);
        Assert.False(info.ExtensionMismatch);
    }

    [Fact]
    public void Reads_dds_without_mipmap_flag_as_single_level()
    {
        string path = TestTextures.WriteTemp(_tmp.Path, "a.dds", TestTextures.DdsLegacy("DXT1", 512, 512, 1, PixelFormat.BC1));
        var info = TextureFile.ReadInfo(path);

        Assert.Equal(PixelFormat.BC1, info.Format);
        Assert.False(info.HasMipmaps);
        Assert.Null(info.FirstLevelForTarget(256));   // must be resampled, no stored level fits
        Assert.Equal(0, info.FirstLevelForTarget(512)); // already small enough
    }

    [Theory]
    [InlineData(98u, false)]
    [InlineData(99u, true)]
    public void Reads_dx10_bc7_and_srgb_flag(uint dxgi, bool srgb)
    {
        string path = TestTextures.WriteTemp(_tmp.Path, "a.dds", TestTextures.DdsDx10(dxgi, 512, 256, 10, PixelFormat.BC7));
        var info = TextureFile.ReadInfo(path);

        Assert.Equal(PixelFormat.BC7, info.Format);
        Assert.Equal(srgb, info.IsSrgb);
        Assert.Equal(148, info.Levels[0].Offset);
        Assert.Equal((512, 256), (info.Width, info.Height));
        Assert.Equal((1, 1), (info.Levels[^1].Width, info.Levels[^1].Height));
    }

    [Fact]
    public void Detects_dds_content_inside_ktx2_extension()
    {
        string path = TestTextures.WriteTemp(_tmp.Path, "X.PNG.ktx2", TestTextures.DdsDx10(98, 64, 64, 7, PixelFormat.BC7));
        var info = TextureFile.ReadInfo(path);

        Assert.Equal(TextureContainer.Dds, info.Container);
        Assert.True(info.ExtensionMismatch);
    }

    [Fact]
    public void Reads_ktx2_level_index_and_formats()
    {
        string path = TestTextures.WriteTemp(_tmp.Path, "a.ktx2", TestTextures.Ktx2(146, 1024, 1024, 11, PixelFormat.BC7));
        var info = TextureFile.ReadInfo(path);

        Assert.Equal(TextureContainer.Ktx2, info.Container);
        Assert.Equal(PixelFormat.BC7, info.Format);
        Assert.True(info.IsSrgb);
        Assert.Equal(11, info.MipCount);
        Assert.Equal(1024 * 1024, info.Levels[0].Length);
        Assert.True(info.Levels[0].Offset > info.Levels[1].Offset); // smallest level is stored first
    }

    [Fact]
    public void Marks_basis_universal_ktx2_as_unsupported()
    {
        string path = TestTextures.WriteTemp(_tmp.Path, "a.ktx2", TestTextures.Ktx2(145, 64, 64, 1, PixelFormat.BC7, supercompression: 1)); // other packed KTX2: PackedKtx2Tests
        var info = TextureFile.ReadInfo(path);

        Assert.False(info.IsSupported);
        Assert.Contains("Basis", info.UnsupportedReason);
    }

    [Fact]
    public void Marks_cube_maps_and_arrays_as_unsupported()
    {
        string cube = TestTextures.WriteTemp(_tmp.Path, "c.dds", TestTextures.DdsDx10(98, 64, 64, 1, PixelFormat.BC7, caps2: 0x200));
        string array = TestTextures.WriteTemp(_tmp.Path, "r.dds", TestTextures.DdsDx10(98, 64, 64, 1, PixelFormat.BC7, arraySize: 4));

        Assert.False(TextureFile.ReadInfo(cube).IsSupported);
        Assert.False(TextureFile.ReadInfo(array).IsSupported);
    }

    [Fact]
    public void Rejects_files_that_are_no_texture_or_truncated()
    {
        string png = TestTextures.WriteTemp(_tmp.Path, "a.dds", [0x89, 0x50, 0x4E, 0x47, 0, 0, 0, 0, 0, 0, 0, 0]);
        var full = TestTextures.DdsLegacy("DXT5", 256, 256, 9, PixelFormat.BC3);
        string cut = TestTextures.WriteTemp(_tmp.Path, "b.dds", full[..(full.Length / 2)]);

        Assert.Throws<TextureFormatException>(() => TextureFile.ReadInfo(png));
        Assert.Throws<TextureFormatException>(() => TextureFile.ReadInfo(cut));
    }

    [Theory]
    [InlineData(4096, 0)]
    [InlineData(2048, 1)]
    [InlineData(1500, 2)]
    [InlineData(512, 3)]
    public void Picks_first_level_that_fits_the_target(int target, int expected)
    {
        string path = TestTextures.WriteTemp(_tmp.Path, "a.dds", TestTextures.DdsLegacy("DXT1", 4096, 2048, 13, PixelFormat.BC1));
        Assert.Equal(expected, TextureFile.ReadInfo(path).FirstLevelForTarget(target));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(8)]
    public void Writes_dds_from_level_byte_for_byte(int firstLevel)
    {
        string src = TestTextures.WriteTemp(_tmp.Path, "src.dds", TestTextures.DdsLegacy("DXT5", 256, 256, 9, PixelFormat.BC3));
        var info = TextureFile.ReadInfo(src);
        string dst = Path.Combine(_tmp.Path, "out", "dst.dds");

        var result = TextureFile.WriteFromLevel(info, firstLevel, dst);

        Assert.Equal(256 >> firstLevel, result.Width);
        Assert.Equal(9 - firstLevel, result.MipCount);
        Assert.Equal(info.Levels[firstLevel].Length, BinaryPrimitives.ReadUInt32LittleEndian(File.ReadAllBytes(dst).AsSpan(20)));
        AssertLevelsEqual(src, info, firstLevel, dst, result);
        Assert.False(File.Exists(dst + ".d24k.tmp"));
    }

    [Fact]
    public void Writes_dx10_non_square_dds_from_level()
    {
        string src = TestTextures.WriteTemp(_tmp.Path, "src.dds", TestTextures.DdsDx10(99, 1024, 256, 11, PixelFormat.BC7));
        var info = TextureFile.ReadInfo(src);
        string dst = Path.Combine(_tmp.Path, "dst.dds");

        var result = TextureFile.WriteFromLevel(info, 2, dst);

        Assert.Equal((256, 64), (result.Width, result.Height));
        Assert.True(result.IsSrgb);
        Assert.Equal(148, result.Levels[0].Offset);
        AssertLevelsEqual(src, info, 2, dst, result);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public void Writes_ktx2_from_level_keeping_metadata_and_alignment(int firstLevel)
    {
        var kvd = TestTextures.KeyValue("KTXwriter", "MSFS 2024 Package Tool");
        string src = TestTextures.WriteTemp(_tmp.Path, "src.ktx2", TestTextures.Ktx2(145, 512, 512, 10, PixelFormat.BC7, kvd));
        var info = TextureFile.ReadInfo(src);
        string dst = Path.Combine(_tmp.Path, "dst.ktx2");

        var result = TextureFile.WriteFromLevel(info, firstLevel, dst);

        Assert.Equal(512 >> firstLevel, result.Width);
        Assert.Equal(10 - firstLevel, result.MipCount);
        Assert.All(result.Levels, l => Assert.Equal(0, l.Offset % 16));
        var bytes = File.ReadAllBytes(dst);
        uint kvdOff = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(56));
        uint kvdLen = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(60));
        Assert.Equal(kvd, bytes.AsSpan((int)kvdOff, (int)kvdLen).ToArray());
        AssertLevelsEqual(src, info, firstLevel, dst, result);
    }

    [Fact]
    public void Writes_uncompressed_ktx2_with_four_byte_alignment()
    {
        string src = TestTextures.WriteTemp(_tmp.Path, "src.ktx2", TestTextures.Ktx2(43, 128, 64, 8, PixelFormat.RGBA8));
        var info = TextureFile.ReadInfo(src);
        Assert.True(info.IsUncompressed);

        var result = TextureFile.WriteFromLevel(info, 1, Path.Combine(_tmp.Path, "dst.ktx2"));

        Assert.Equal((64, 32), (result.Width, result.Height));
        Assert.Equal(64 * 32 * 4, result.Levels[0].Length);
    }

    [Fact]
    public void Leaves_existing_destination_untouched_when_verification_cannot_start()
    {
        string src = TestTextures.WriteTemp(_tmp.Path, "src.ktx2", TestTextures.Ktx2(145, 64, 64, 1, PixelFormat.BC7, supercompression: 1));
        string dst = TestTextures.WriteTemp(_tmp.Path, "dst.ktx2", [1, 2, 3]);

        Assert.Throws<InvalidOperationException>(() => TextureFile.WriteFromLevel(TextureFile.ReadInfo(src), 0, dst));
        Assert.Equal([1, 2, 3], File.ReadAllBytes(dst));
    }

    private static void AssertLevelsEqual(string src, TextureInfo srcInfo, int firstLevel, string dst, TextureInfo dstInfo)
    {
        var a = File.ReadAllBytes(src);
        var b = File.ReadAllBytes(dst);
        for (int i = 0; i < dstInfo.MipCount; i++)
        {
            var la = srcInfo.Levels[firstLevel + i];
            var lb = dstInfo.Levels[i];
            Assert.Equal(la.Length, lb.Length);
            Assert.True(a.AsSpan((int)la.Offset, (int)la.Length).SequenceEqual(b.AsSpan((int)lb.Offset, (int)lb.Length)), $"Level {i} differs");
        }
    }
}
