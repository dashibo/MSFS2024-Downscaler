using System.Buffers.Binary;
using DownScaler24K.Core.Conversion;
using DownScaler24K.Core.Packages;
using DownScaler24K.Core.Textures;

namespace DownScaler24K.Core.Tests;

/// <summary>KTX2 files whose mip levels are packed one by one (Asobo supercompression 65536, e.g. iniBuilds Global 6500).</summary>
public sealed class PackedKtx2Tests : IDisposable
{
    private readonly TempFolder _tmp = new();
    public void Dispose() => _tmp.Dispose();

    private const uint AsoboScheme = 65536;

    /// <summary>A packed BC1 KTX2 like MSFS 2024 writes it: random "packed" bytes per level, 8 bytes of zero global data.</summary>
    private static byte[] Packed(int size, int levels, int seed = 1)
    {
        var rnd = new Random(seed);
        var data = new List<byte[]>();
        for (int i = 0; i < levels; i++)
        {
            int side = Math.Max(1, size >> i);
            long unpacked = PixelFormatInfo.LevelByteSize(PixelFormat.BC1, side, side);
            var bytes = new byte[Math.Max(10, (int)(unpacked / 3))];
            rnd.NextBytes(bytes);
            data.Add(bytes);
        }
        byte[] dfd = new byte[44];
        BinaryPrimitives.WriteUInt32LittleEndian(dfd, 44);
        byte[] kvd = System.Text.Encoding.ASCII.GetBytes("\u0010\0\0\0KTXwriter\0Test\0\0\0");
        byte[] sgd = new byte[8];

        int indexEnd = 80 + 24 * levels;
        int dfdOff = indexEnd, kvdOff = dfdOff + dfd.Length, sgdOff = (kvdOff + kvd.Length + 7) / 8 * 8;
        var offsets = new long[levels];
        long pos = sgdOff + sgd.Length;
        for (int i = levels - 1; i >= 0; i--) { offsets[i] = pos; pos += data[i].Length; }

        var file = new byte[pos];
        new byte[] { 0xAB, 0x4B, 0x54, 0x58, 0x20, 0x32, 0x30, 0xBB, 0x0D, 0x0A, 0x1A, 0x0A }.CopyTo(file, 0);
        void W32(int o, uint v) => BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(o), v);
        void W64(int o, ulong v) => BinaryPrimitives.WriteUInt64LittleEndian(file.AsSpan(o), v);
        W32(12, 133); W32(16, 1); W32(20, (uint)size); W32(24, (uint)size); W32(36, 1); W32(40, (uint)levels); W32(44, AsoboScheme);
        W32(48, (uint)dfdOff); W32(52, (uint)dfd.Length); W32(56, (uint)kvdOff); W32(60, (uint)kvd.Length); W64(64, (ulong)sgdOff); W64(72, (ulong)sgd.Length);
        for (int i = 0; i < levels; i++)
        {
            int side = Math.Max(1, size >> i);
            W64(80 + 24 * i, (ulong)offsets[i]);
            W64(88 + 24 * i, (ulong)data[i].Length);
            W64(96 + 24 * i, (ulong)PixelFormatInfo.LevelByteSize(PixelFormat.BC1, side, side));
            data[i].CopyTo(file, offsets[i]);
        }
        dfd.CopyTo(file, dfdOff); kvd.CopyTo(file, kvdOff); sgd.CopyTo(file, sgdOff);
        return file;
    }

    private string Save(string name, byte[] bytes)
    {
        string path = Path.Combine(_tmp.Path, name);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    [Fact]
    public void Packed_levels_are_read_and_marked()
    {
        var info = TextureFile.ReadInfo(Save("A.PNG.KTX2", Packed(1024, 11)));
        Assert.True(info.IsSupported);
        Assert.True(info.IsPacked);
        Assert.False(info.CanDecode);
        Assert.Equal(11, info.MipCount);
        Assert.Equal(PixelFormatInfo.LevelByteSize(PixelFormat.BC1, 1024, 1024), info.Levels[0].UnpackedLength);
        Assert.True(info.Levels[0].Length < info.Levels[0].UnpackedLength);
    }

    [Fact]
    public void Packed_textures_are_reduced_losslessly_by_taking_the_stored_levels()
    {
        string src = Save("A.PNG.KTX2", Packed(1024, 11));
        var info = TextureFile.ReadInfo(src);
        var entry = new TextureEntry { RelativePath = "A.PNG.KTX2", FullPath = src, FileLength = new FileInfo(src).Length, Info = info, Role = TextureRole.Color, Category = TextureCategory.ExteriorColor };

        var plan = ConversionPlanner.Plan(entry, new TargetRules(512, 512, 512));
        Assert.Equal(PlannedAction.ReduceLossless, plan.Action);
        Assert.Equal(1, plan.FirstLevel);

        string dst = Path.Combine(_tmp.Path, "out", "A.PNG.KTX2");
        var result = TextureFile.WriteFromLevel(info, plan.FirstLevel, dst); // verifies every level byte for byte
        Assert.Equal(512, result.Width);
        Assert.Equal(10, result.MipCount);
        Assert.Equal(AsoboScheme, result.Supercompression);
        Assert.Equal(info.Levels.Skip(1).Select(l => l.UnpackedLength), result.Levels.Select(l => l.UnpackedLength));
        Assert.Equal(plan.NewBytes, new FileInfo(dst).Length, 64.0); // planned size is right (header differences only)

        // The global supercompression data is kept (8 bytes).
        var head = File.ReadAllBytes(dst).AsSpan(0, 80);
        Assert.Equal(8ul, BinaryPrimitives.ReadUInt64LittleEndian(head[72..]));
    }

    [Fact]
    public void A_packed_texture_without_a_fitting_level_is_left_as_it_is()
    {
        string src = Save("B.PNG.KTX2", Packed(2048, 1));
        var info = TextureFile.ReadInfo(src);
        var entry = new TextureEntry { RelativePath = "B.PNG.KTX2", FullPath = src, FileLength = new FileInfo(src).Length, Info = info, Role = TextureRole.Color, Category = TextureCategory.ExteriorColor };
        Assert.Equal(PlannedAction.KeepPacked, ConversionPlanner.Plan(entry, new TargetRules(1024, 1024, 1024), new PlanOptions(GenerateMipmaps: true)).Action);
        Assert.Equal(PlannedAction.KeepAlreadySmall, ConversionPlanner.Plan(entry, new TargetRules(4096, 4096, 4096)).Action);
    }

    [Fact]
    public void Empty_texture_files_are_named_as_such_and_not_counted_as_unreadable()
    {
        string pkg = Path.Combine(_tmp.Path, "pkg");
        Directory.CreateDirectory(Path.Combine(pkg, "texture"));
        File.WriteAllText(Path.Combine(pkg, "manifest.json"), "{}");
        File.WriteAllBytes(Path.Combine(pkg, "texture", "EMPTY_ALBD.PNG.KTX2"), []);
        File.WriteAllBytes(Path.Combine(pkg, "texture", "P_ALBD.PNG.KTX2"), Packed(1024, 11));

        var scan = PackageScanner.Scan(pkg);
        var empty = scan.Textures.Single(t => t.Name.StartsWith("EMPTY"));
        Assert.Contains("Leere Datei", empty.Problem);
        var a = PackageAnalysis.From(scan);
        Assert.Equal(0, a.Unsupported);
        Assert.Equal(1, a.Empty);
        Assert.Equal(1, a.Packed);
    }
}
