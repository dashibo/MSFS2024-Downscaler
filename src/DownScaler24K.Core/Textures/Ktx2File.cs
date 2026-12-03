using System.Buffers.Binary;

namespace DownScaler24K.Core.Textures;

/// <summary>
/// Khronos KTX 2.0 (.ktx2) – the compiled texture container of MSFS 2024.
/// Level data is stored smallest-first at the end of the file; the level index lists largest-first.
/// Some packages store every mip level packed on its own (supercompression, e.g. Asobo's scheme 65536). Such levels
/// cannot be decoded here, but they can be taken over byte for byte, so lossless reducing still works.
/// </summary>
public static class Ktx2File
{
    private static ReadOnlySpan<byte> Identifier => [0xAB, 0x4B, 0x54, 0x58, 0x20, 0x32, 0x30, 0xBB, 0x0D, 0x0A, 0x1A, 0x0A];
    private const int FixedHeaderLength = 80;
    private const int LevelEntryLength = 24;

    public static bool HasMagic(ReadOnlySpan<byte> start) => start.Length >= 12 && start[..12].SequenceEqual(Identifier);

    /// <summary>Header fields needed to rewrite the file.</summary>
    private sealed record Header(
        uint VkFormat, uint TypeSize, uint Width, uint Height, uint Depth, uint LayerCount, uint FaceCount, uint LevelCount,
        uint Supercompression, uint DfdOffset, uint DfdLength, uint KvdOffset, uint KvdLength, ulong SgdOffset, ulong SgdLength,
        (ulong Offset, ulong Length, ulong Uncompressed)[] LevelIndex);

    public static TextureInfo Read(string path, Stream stream)
    {
        var hd = ReadHeader(stream);
        var (format, srgb, signed) = FromVkFormat(hd.VkFormat);

        string? unsupported = null;
        if (format == PixelFormat.Unknown) unsupported = $"Unbekanntes KTX2-Format (vkFormat {hd.VkFormat})";
        // Basis Universal shares global data between the levels, so single levels cannot be taken over.
        if (hd.Supercompression == 1) unsupported ??= "KTX2 mit Basis-Universal-Kompression wird nicht unterstützt";
        bool packed = hd.Supercompression != 0;
        if (hd.FaceCount > 1) unsupported ??= "Cube-Map wird nicht unterstützt";
        if (hd.LayerCount > 1) unsupported ??= "Textur-Array wird nicht unterstützt";
        if (hd.Depth > 1) unsupported ??= "Volumen-Textur wird nicht unterstützt";
        if (hd.Width == 0 || hd.Height == 0) throw new TextureFormatException("KTX2-Datei hat eine ungültige Größe.");

        var levels = new List<MipLevel>(hd.LevelIndex.Length);
        for (int i = 0; i < hd.LevelIndex.Length; i++)
        {
            var (off, len, unpacked) = hd.LevelIndex[i];
            if (off + len > (ulong)stream.Length)
                throw new TextureFormatException($"KTX2-Mip-Stufe {i} liegt außerhalb der Datei.");
            int w = MipChain.LevelDimension((int)hd.Width, i), h = MipChain.LevelDimension((int)hd.Height, i);
            // Packed levels: the unpacked size must match the format; the stored size is smaller.
            ulong pixels = packed ? unpacked : len;
            if (unsupported is null && (long)pixels != PixelFormatInfo.LevelByteSize(format, w, h))
                throw new TextureFormatException($"KTX2-Mip-Stufe {i} hat eine unerwartete Größe ({pixels} Bytes).");
            levels.Add(new MipLevel(i, w, h, (long)off, (long)len, packed ? (long)unpacked : (long)len));
        }

        return new TextureInfo
        {
            Path = path,
            Container = TextureContainer.Ktx2,
            Format = format,
            IsSrgb = srgb,
            IsSigned = signed,
            Width = (int)hd.Width,
            Height = (int)hd.Height,
            Levels = levels,
            FileLength = stream.Length,
            UnsupportedReason = unsupported,
            Supercompression = hd.Supercompression,
            ExtensionMismatch = !path.EndsWith(".ktx2", StringComparison.OrdinalIgnoreCase),
        };
    }

    /// <summary>Writes a KTX2 file containing source levels <paramref name="firstLevel"/>..end. DFD and key/value data are kept.</summary>
    public static void WriteFromLevel(TextureInfo info, Stream source, int firstLevel, Stream destination)
    {
        if (info.Container != TextureContainer.Ktx2) throw new ArgumentException("Keine KTX2-Textur.", nameof(info));
        if (!info.IsSupported) throw new InvalidOperationException(info.UnsupportedReason);
        ArgumentOutOfRangeException.ThrowIfNegative(firstLevel);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(firstLevel, info.MipCount);

        var hd = ReadHeader(source);
        byte[] dfd = ReadBlock(source, hd.DfdOffset, hd.DfdLength);
        byte[] kvd = ReadBlock(source, hd.KvdOffset, hd.KvdLength);
        byte[] sgd = hd.SgdLength > 1 << 20 ? throw new TextureFormatException("KTX2-Kompressionsdaten sind zu groß.") : ReadBlock(source, (uint)hd.SgdOffset, (uint)hd.SgdLength);
        var first = info.Levels[firstLevel];
        var levels = info.Levels.Skip(firstLevel)
            .Select(l => (l.Length, l.UnpackedLength, (Action<Stream>)(d => StreamCopy.CopyRange(source, l.Offset, l.Length, d))))
            .ToList();
        // Packed levels are byte streams: the spec asks for no alignment (1) between them.
        int alignment = info.IsPacked ? 1 : Lcm(PixelFormatInfo.BytesPerBlockOrPixel(info.Format), 4);
        WriteLayout(destination, hd.VkFormat, hd.TypeSize, first.Width, hd.Height == 0 ? 0 : first.Height, hd, dfd, kvd,
            alignment, levels, hd.Supercompression, sgd);
    }

    /// <summary>
    /// Writes a KTX2 with freshly encoded levels. Key/value data is kept. When the pixel format changes
    /// (an uncompressed texture is compressed) vkFormat and the data format descriptor are replaced.
    /// </summary>
    public static void WriteNew(TextureInfo info, Stream source, PixelFormat format, bool srgb, bool signed,
        IReadOnlyList<EncodedLevel> levels, Stream destination)
    {
        if (!info.IsSupported) throw new InvalidOperationException(info.UnsupportedReason);
        if (info.IsPacked) throw new InvalidOperationException("Gepackte KTX2-Stufen können nicht neu berechnet werden.");
        var hd = ReadHeader(source);
        byte[] kvd = ReadBlock(source, hd.KvdOffset, hd.KvdLength);
        uint vk = hd.VkFormat;
        uint typeSize = hd.TypeSize;
        byte[] dfd;
        if (format == info.Format)
            dfd = ReadBlock(source, hd.DfdOffset, hd.DfdLength);
        else
        {
            vk = ToVkFormat(format, srgb, signed);
            typeSize = 1;
            dfd = Ktx2Dfd.ForBlockFormat(format, srgb, signed);
        }
        var list = levels.Select(l => ((long)l.Data.Length, (long)l.Data.Length, (Action<Stream>)(d => d.Write(l.Data)))).ToList();
        WriteLayout(destination, vk, typeSize, levels[0].Width, levels[0].Height, hd, dfd, kvd,
            Lcm(PixelFormatInfo.BytesPerBlockOrPixel(format), 4), list, 0, []);
    }

    private static uint ToVkFormat(PixelFormat f, bool srgb, bool signed) => f switch
    {
        PixelFormat.BC1 => srgb ? 134u : 133u,
        PixelFormat.BC2 => srgb ? 136u : 135u,
        PixelFormat.BC3 => srgb ? 138u : 137u,
        PixelFormat.BC4 => signed ? 140u : 139u,
        PixelFormat.BC5 => signed ? 142u : 141u,
        PixelFormat.BC7 => srgb ? 146u : 145u,
        _ => throw new NotSupportedException($"Kein vkFormat für {f}."),
    };

    /// <summary>Header, level index, DFD, KVD, supercompression data, then level data smallest-first, each level aligned.</summary>
    private static void WriteLayout(Stream destination, uint vkFormat, uint typeSize, int width, int height, Header hd,
        byte[] dfd, byte[] kvd, int alignment, IReadOnlyList<(long Length, long Unpacked, Action<Stream> Write)> levels,
        uint supercompression, byte[] sgd)
    {
        int count = levels.Count;
        long pos = FixedHeaderLength + (long)LevelEntryLength * count;
        long dfdOffset = Align(pos, 4); pos = dfdOffset + dfd.Length;
        long kvdOffset = 0;
        if (kvd.Length > 0) { kvdOffset = Align(pos, 4); pos = kvdOffset + kvd.Length; }
        long sgdOffset = 0;
        if (sgd.Length > 0) { sgdOffset = Align(pos, 8); pos = sgdOffset + sgd.Length; }
        var newOffsets = new long[count];
        for (int i = count - 1; i >= 0; i--)
        {
            pos = Align(pos, alignment);
            newOffsets[i] = pos;
            pos += levels[i].Length;
        }

        Span<byte> head = stackalloc byte[FixedHeaderLength];
        head.Clear();
        Identifier.CopyTo(head);
        W32(head, 12, vkFormat);
        W32(head, 16, typeSize);
        W32(head, 20, (uint)width);
        W32(head, 24, (uint)height);
        W32(head, 28, hd.Depth);
        W32(head, 32, hd.LayerCount);
        W32(head, 36, hd.FaceCount);
        // levelCount 0 means "one level stored, the simulator generates the mipmaps when loading": keep that meaning.
        W32(head, 40, hd.LevelCount == 0 && count == 1 ? 0u : (uint)count);
        W32(head, 44, supercompression);
        W32(head, 48, (uint)dfdOffset);
        W32(head, 52, (uint)dfd.Length);
        W32(head, 56, (uint)kvdOffset);
        W32(head, 60, (uint)kvd.Length);
        BinaryPrimitives.WriteUInt64LittleEndian(head[64..], (ulong)sgdOffset);
        BinaryPrimitives.WriteUInt64LittleEndian(head[72..], (ulong)sgd.Length);
        destination.Write(head);

        Span<byte> entry = stackalloc byte[LevelEntryLength];
        for (int i = 0; i < count; i++)
        {
            long len = levels[i].Length;
            BinaryPrimitives.WriteUInt64LittleEndian(entry, (ulong)newOffsets[i]);
            BinaryPrimitives.WriteUInt64LittleEndian(entry[8..], (ulong)len);
            BinaryPrimitives.WriteUInt64LittleEndian(entry[16..], (ulong)levels[i].Unpacked);
            destination.Write(entry);
        }

        long written = FixedHeaderLength + (long)LevelEntryLength * count;
        written = PadTo(destination, written, dfdOffset);
        destination.Write(dfd); written += dfd.Length;
        if (kvd.Length > 0)
        {
            written = PadTo(destination, written, kvdOffset);
            destination.Write(kvd); written += kvd.Length;
        }
        if (sgd.Length > 0)
        {
            written = PadTo(destination, written, sgdOffset);
            destination.Write(sgd); written += sgd.Length;
        }
        for (int i = count - 1; i >= 0; i--)
        {
            written = PadTo(destination, written, newOffsets[i]);
            levels[i].Write(destination);
            written += levels[i].Length;
        }
    }

    private static Header ReadHeader(Stream s)
    {
        Span<byte> h = stackalloc byte[FixedHeaderLength];
        s.Position = 0;
        try { s.ReadExactly(h); }
        catch (EndOfStreamException) { throw new TextureFormatException("KTX2-Datei ist abgeschnitten."); }
        if (!HasMagic(h)) throw new TextureFormatException("Keine gültige KTX2-Datei.");

        uint levelCount = R32(h, 40);
        int entries = (int)Math.Max(1u, levelCount);
        if (entries > 32) throw new TextureFormatException("KTX2-Datei meldet zu viele Mip-Stufen.");
        byte[] index = new byte[entries * LevelEntryLength];
        try { s.ReadExactly(index); }
        catch (EndOfStreamException) { throw new TextureFormatException("KTX2-Datei ist abgeschnitten (Mip-Index)."); }

        var levels = new (ulong, ulong, ulong)[entries];
        for (int i = 0; i < entries; i++)
        {
            var e = index.AsSpan(i * LevelEntryLength, LevelEntryLength);
            levels[i] = (BinaryPrimitives.ReadUInt64LittleEndian(e), BinaryPrimitives.ReadUInt64LittleEndian(e[8..]), BinaryPrimitives.ReadUInt64LittleEndian(e[16..]));
        }

        return new Header(
            R32(h, 12), R32(h, 16), R32(h, 20), R32(h, 24), R32(h, 28), R32(h, 32), R32(h, 36), levelCount, R32(h, 44),
            R32(h, 48), R32(h, 52), R32(h, 56), R32(h, 60),
            BinaryPrimitives.ReadUInt64LittleEndian(h[64..]), BinaryPrimitives.ReadUInt64LittleEndian(h[72..]),
            levels);
    }

    private static byte[] ReadBlock(Stream s, uint offset, uint length)
    {
        if (length == 0) return [];
        if (offset + (long)length > s.Length) throw new TextureFormatException("KTX2-Datenblock liegt außerhalb der Datei.");
        byte[] block = new byte[length];
        s.Position = offset;
        s.ReadExactly(block);
        return block;
    }

    private static (PixelFormat, bool srgb, bool signed) FromVkFormat(uint vk) => vk switch
    {
        131 or 133 => (PixelFormat.BC1, false, false),
        132 or 134 => (PixelFormat.BC1, true, false),
        135 => (PixelFormat.BC2, false, false),
        136 => (PixelFormat.BC2, true, false),
        137 => (PixelFormat.BC3, false, false),
        138 => (PixelFormat.BC3, true, false),
        139 => (PixelFormat.BC4, false, false),
        140 => (PixelFormat.BC4, false, true),
        141 => (PixelFormat.BC5, false, false),
        142 => (PixelFormat.BC5, false, true),
        143 => (PixelFormat.BC6H, false, false),
        144 => (PixelFormat.BC6H, false, true),
        145 => (PixelFormat.BC7, false, false),
        146 => (PixelFormat.BC7, true, false),
        37 => (PixelFormat.RGBA8, false, false),
        43 => (PixelFormat.RGBA8, true, false),
        44 => (PixelFormat.BGRA8, false, false),
        50 => (PixelFormat.BGRA8, true, false),
        9 => (PixelFormat.R8, false, false),
        15 => (PixelFormat.R8, true, false),
        16 => (PixelFormat.RG8, false, false),
        97 => (PixelFormat.RGBA16F, false, false),
        109 => (PixelFormat.RGBA32F, false, false),
        _ => (PixelFormat.Unknown, false, false),
    };

    private static long PadTo(Stream s, long written, long target)
    {
        if (target < written) throw new InvalidOperationException("KTX2-Layout ist fehlerhaft.");
        StreamCopy.WriteZeros(s, (int)(target - written));
        return target;
    }

    private static long Align(long value, int alignment) => (value + alignment - 1) / alignment * alignment;
    private static int Lcm(int a, int b) => a / Gcd(a, b) * b;
    private static int Gcd(int a, int b) { while (b != 0) (a, b) = (b, a % b); return a; }
    private static uint R32(ReadOnlySpan<byte> s, int o) => BinaryPrimitives.ReadUInt32LittleEndian(s[o..]);
    private static void W32(Span<byte> s, int o, uint v) => BinaryPrimitives.WriteUInt32LittleEndian(s[o..], v);
}
