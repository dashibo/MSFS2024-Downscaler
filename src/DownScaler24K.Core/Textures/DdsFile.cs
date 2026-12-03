using System.Buffers.Binary;
using System.Text;

namespace DownScaler24K.Core.Textures;

/// <summary>
/// DirectDraw Surface (.dds) – used by MSFS 2020 packages and, with a .ktx2 extension, by some MSFS 2024 packages.
/// Supports the legacy header (FourCC) and the DX10 extension header.
/// </summary>
public static class DdsFile
{
    public const uint Magic = 0x20534444; // "DDS "
    private const int HeaderLength = 128;          // magic + DDS_HEADER
    private const int Dx10HeaderLength = 148;      // + DDS_HEADER_DXT10

    // DDS_HEADER field offsets (from file start, magic included)
    private const int OffFlags = 8, OffHeight = 12, OffWidth = 16, OffPitch = 20, OffDepth = 24, OffMipCount = 28;
    private const int OffPfFlags = 80, OffFourCC = 84, OffRgbBits = 88, OffRMask = 92, OffGMask = 96, OffBMask = 100, OffAMask = 104;
    private const int OffCaps2 = 112;
    private const int OffDxgi = 128, OffMisc = 136, OffArraySize = 140;

    private const uint DdsdPitch = 0x8, DdsdMipMapCount = 0x20000, DdsdLinearSize = 0x80000, DdsdDepth = 0x800000;
    private const uint DdpfAlphaPixels = 0x1, DdpfFourCC = 0x4, DdpfRgb = 0x40, DdpfLuminance = 0x20000;
    private const uint Caps2Cubemap = 0x200, Caps2Volume = 0x200000;
    private const uint MiscTextureCube = 0x4;

    public static bool HasMagic(ReadOnlySpan<byte> start) =>
        start.Length >= 4 && BinaryPrimitives.ReadUInt32LittleEndian(start) == Magic;

    public static TextureInfo Read(string path, Stream stream)
    {
        Span<byte> h = stackalloc byte[Dx10HeaderLength];
        int got = ReadAtLeast(stream, h);
        if (got < HeaderLength || !HasMagic(h))
            throw new TextureFormatException("Keine gültige DDS-Datei.");

        uint flags = U32(h, OffFlags);
        int height = (int)U32(h, OffHeight), width = (int)U32(h, OffWidth);
        uint mipField = U32(h, OffMipCount);
        int mipCount = (flags & DdsdMipMapCount) != 0 && mipField > 0 ? (int)mipField : 1;
        uint pfFlags = U32(h, OffPfFlags);
        string fourCC = Encoding.ASCII.GetString(h.Slice(OffFourCC, 4));
        bool dx10 = (pfFlags & DdpfFourCC) != 0 && fourCC == "DX10";

        if (dx10 && got < Dx10HeaderLength)
            throw new TextureFormatException("DDS-Datei ist abgeschnitten (DX10-Kopf fehlt).");

        PixelFormat format; bool srgb = false, signed = false;
        string? unsupported = null;
        if (dx10)
            (format, srgb, signed) = FromDxgi(U32(h, OffDxgi));
        else if ((pfFlags & DdpfFourCC) != 0)
            (format, signed) = FromFourCC(fourCC);
        else
            format = FromMasks(pfFlags, U32(h, OffRgbBits), U32(h, OffRMask), U32(h, OffGMask), U32(h, OffBMask), U32(h, OffAMask));

        if (format == PixelFormat.Unknown)
            unsupported = dx10 ? $"Unbekanntes DXGI-Format {U32(h, OffDxgi)}" : $"Unbekanntes DDS-Format „{fourCC.Trim('\0')}“";

        uint caps2 = U32(h, OffCaps2);
        if ((caps2 & Caps2Cubemap) != 0 || (dx10 && (U32(h, OffMisc) & MiscTextureCube) != 0))
            unsupported ??= "Cube-Map wird nicht unterstützt";
        if ((caps2 & Caps2Volume) != 0 || ((flags & DdsdDepth) != 0 && U32(h, OffDepth) > 1))
            unsupported ??= "Volumen-Textur wird nicht unterstützt";
        if (dx10 && U32(h, OffArraySize) > 1)
            unsupported ??= "Textur-Array wird nicht unterstützt";
        if (width <= 0 || height <= 0)
            throw new TextureFormatException("DDS-Datei hat eine ungültige Größe.");
        if (mipCount > MipChain.FullChainLength(width, height))
            throw new TextureFormatException("DDS-Datei meldet mehr Mip-Stufen als möglich.");

        long dataOffset = dx10 ? Dx10HeaderLength : HeaderLength;
        // Some writers store the mip count without setting DDSD_MIPMAPCOUNT: trust it when the file really holds the levels.
        if ((flags & DdsdMipMapCount) == 0 && mipField > 1 && format != PixelFormat.Unknown && mipField <= MipChain.FullChainLength(width, height))
        {
            var all = MipChain.Contiguous(format, width, height, (int)mipField, dataOffset);
            if (stream.Length >= all[^1].Offset + all[^1].Length) mipCount = (int)mipField;
        }
        // Legacy 32-bit RGB without alpha (X8R8G8B8 / X8B8G8R8): the fourth byte carries no alpha.
        bool ignoreAlpha = !dx10 && (pfFlags & DdpfFourCC) == 0 && (format == PixelFormat.RGBA8 || format == PixelFormat.BGRA8)
                           && U32(h, OffAMask) == 0;
        var levels = format == PixelFormat.Unknown
            ? []
            : MipChain.Contiguous(format, width, height, mipCount, dataOffset);

        long expectedEnd = levels.Count > 0 ? levels[^1].Offset + levels[^1].Length : dataOffset;
        if (unsupported is null && stream.Length < expectedEnd)
            throw new TextureFormatException($"DDS-Datei ist kürzer als erwartet ({stream.Length} statt {expectedEnd} Bytes).");

        return new TextureInfo
        {
            Path = path,
            Container = TextureContainer.Dds,
            Format = format,
            IsSrgb = srgb,
            IsSigned = signed,
            Width = width,
            Height = height,
            Levels = levels,
            FileLength = stream.Length,
            UnsupportedReason = unsupported,
            IgnoreAlpha = ignoreAlpha,
            ExtensionMismatch = !path.EndsWith(".dds", StringComparison.OrdinalIgnoreCase),
        };
    }

    /// <summary>Writes a DDS file containing source levels <paramref name="firstLevel"/>..end. Level data is copied byte for byte.</summary>
    public static void WriteFromLevel(TextureInfo info, Stream source, int firstLevel, Stream destination)
    {
        if (info.Container != TextureContainer.Dds) throw new ArgumentException("Keine DDS-Textur.", nameof(info));
        ArgumentOutOfRangeException.ThrowIfNegative(firstLevel);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(firstLevel, info.MipCount);

        long headerLength = info.Levels[0].Offset;
        byte[] header = new byte[headerLength];
        source.Position = 0;
        source.ReadExactly(header);

        var first = info.Levels[firstLevel];
        int remaining = info.MipCount - firstLevel;
        var span = header.AsSpan();
        uint flags = U32(span, OffFlags);

        BinaryPrimitives.WriteUInt32LittleEndian(span[OffHeight..], (uint)first.Height);
        BinaryPrimitives.WriteUInt32LittleEndian(span[OffWidth..], (uint)first.Width);
        if (info.HasMipmaps)
            BinaryPrimitives.WriteUInt32LittleEndian(span[OffMipCount..], (uint)remaining);
        if (PixelFormatInfo.IsBlockCompressed(info.Format))
        {
            flags = (flags | DdsdLinearSize) & ~DdsdPitch;
            BinaryPrimitives.WriteUInt32LittleEndian(span[OffPitch..], (uint)first.Length);
        }
        else
        {
            flags = (flags | DdsdPitch) & ~DdsdLinearSize;
            BinaryPrimitives.WriteUInt32LittleEndian(span[OffPitch..], (uint)(first.Width * PixelFormatInfo.BytesPerBlockOrPixel(info.Format)));
        }
        BinaryPrimitives.WriteUInt32LittleEndian(span[OffFlags..], flags);

        destination.Write(header);
        var last = info.Levels[^1];
        StreamCopy.CopyRange(source, first.Offset, last.Offset + last.Length - first.Offset, destination);
    }

    /// <summary>
    /// Writes a DDS with freshly encoded levels. If the format stays the same the original header is reused
    /// (legacy or DX10); otherwise a DX10 header for the new format is written.
    /// </summary>
    public static void WriteNew(TextureInfo info, Stream source, PixelFormat format, bool srgb, bool signed,
        IReadOnlyList<EncodedLevel> levels, Stream destination)
    {
        byte[] header;
        if (format == info.Format)
        {
            header = new byte[info.Levels[0].Offset];
            source.Position = 0;
            source.ReadExactly(header);
        }
        else
        {
            header = new byte[Dx10HeaderLength];
            var s = header.AsSpan();
            BinaryPrimitives.WriteUInt32LittleEndian(s, Magic);
            BinaryPrimitives.WriteUInt32LittleEndian(s[4..], 124);
            BinaryPrimitives.WriteUInt32LittleEndian(s[76..], 32);
            BinaryPrimitives.WriteUInt32LittleEndian(s[OffPfFlags..], DdpfFourCC);
            Encoding.ASCII.GetBytes("DX10").CopyTo(s[OffFourCC..]);
            BinaryPrimitives.WriteUInt32LittleEndian(s[OffDxgi..], ToDxgi(format, srgb, signed));
            BinaryPrimitives.WriteUInt32LittleEndian(s[132..], 3); // D3D10_RESOURCE_DIMENSION_TEXTURE2D
            BinaryPrimitives.WriteUInt32LittleEndian(s[OffArraySize..], 1);
        }

        var h = header.AsSpan();
        var top = levels[0];
        const uint required = 0x1 | 0x2 | 0x4 | 0x1000; // CAPS | HEIGHT | WIDTH | PIXELFORMAT
        uint flags = U32(h, OffFlags) | required;
        flags = levels.Count > 1 ? flags | DdsdMipMapCount : flags & ~DdsdMipMapCount;
        if (PixelFormatInfo.IsBlockCompressed(format))
        {
            flags = (flags | DdsdLinearSize) & ~DdsdPitch;
            BinaryPrimitives.WriteUInt32LittleEndian(h[OffPitch..], (uint)top.Data.Length);
        }
        else
        {
            flags = (flags | DdsdPitch) & ~DdsdLinearSize;
            BinaryPrimitives.WriteUInt32LittleEndian(h[OffPitch..], (uint)(top.Width * PixelFormatInfo.BytesPerBlockOrPixel(format)));
        }
        BinaryPrimitives.WriteUInt32LittleEndian(h[OffFlags..], flags);
        BinaryPrimitives.WriteUInt32LittleEndian(h[OffHeight..], (uint)top.Height);
        BinaryPrimitives.WriteUInt32LittleEndian(h[OffWidth..], (uint)top.Width);
        BinaryPrimitives.WriteUInt32LittleEndian(h[OffMipCount..], levels.Count > 1 ? (uint)levels.Count : 0);
        const uint capsTexture = 0x1000, capsComplex = 0x8, capsMipmap = 0x400000;
        uint caps = U32(h, 108) | capsTexture;
        caps = levels.Count > 1 ? caps | capsComplex | capsMipmap : caps & ~(capsComplex | capsMipmap);
        BinaryPrimitives.WriteUInt32LittleEndian(h[108..], caps);

        destination.Write(header);
        foreach (var l in levels) destination.Write(l.Data);
    }

    private static uint ToDxgi(PixelFormat f, bool srgb, bool signed) => f switch
    {
        PixelFormat.BC1 => srgb ? 72u : 71u,
        PixelFormat.BC2 => srgb ? 75u : 74u,
        PixelFormat.BC3 => srgb ? 78u : 77u,
        PixelFormat.BC4 => signed ? 81u : 80u,
        PixelFormat.BC5 => signed ? 84u : 83u,
        PixelFormat.BC7 => srgb ? 99u : 98u,
        PixelFormat.RGBA8 => srgb ? 29u : 28u,
        PixelFormat.BGRA8 => srgb ? 91u : 87u,
        _ => throw new NotSupportedException($"Kein DXGI-Format für {f}."),
    };

    private static (PixelFormat, bool srgb, bool signed) FromDxgi(uint dxgi) => dxgi switch
    {
        70 or 71 => (PixelFormat.BC1, false, false),
        72 => (PixelFormat.BC1, true, false),
        73 or 74 => (PixelFormat.BC2, false, false),
        75 => (PixelFormat.BC2, true, false),
        76 or 77 => (PixelFormat.BC3, false, false),
        78 => (PixelFormat.BC3, true, false),
        79 or 80 => (PixelFormat.BC4, false, false),
        81 => (PixelFormat.BC4, false, true),
        82 or 83 => (PixelFormat.BC5, false, false),
        84 => (PixelFormat.BC5, false, true),
        94 or 95 => (PixelFormat.BC6H, false, false),
        96 => (PixelFormat.BC6H, false, true),
        97 or 98 => (PixelFormat.BC7, false, false),
        99 => (PixelFormat.BC7, true, false),
        27 or 28 => (PixelFormat.RGBA8, false, false),
        29 => (PixelFormat.RGBA8, true, false),
        87 or 90 => (PixelFormat.BGRA8, false, false),
        91 => (PixelFormat.BGRA8, true, false),
        61 => (PixelFormat.R8, false, false),
        49 => (PixelFormat.RG8, false, false),
        10 => (PixelFormat.RGBA16F, false, false),
        2 => (PixelFormat.RGBA32F, false, false),
        _ => (PixelFormat.Unknown, false, false),
    };

    private static (PixelFormat, bool signed) FromFourCC(string fourCC) => fourCC switch
    {
        "DXT1" => (PixelFormat.BC1, false),
        "DXT2" or "DXT3" => (PixelFormat.BC2, false),
        "DXT4" or "DXT5" => (PixelFormat.BC3, false),
        "ATI1" or "BC4U" => (PixelFormat.BC4, false),
        "BC4S" => (PixelFormat.BC4, true),
        "ATI2" or "BC5U" => (PixelFormat.BC5, false),
        "BC5S" => (PixelFormat.BC5, true),
        _ => fourCC.Length == 4 && fourCC[0] == 'q' && fourCC[1..] == "\0\0\0" ? (PixelFormat.RGBA16F, false) // D3DFMT_A16B16G16R16F = 113
            : (PixelFormat.Unknown, false),
    };

    private static PixelFormat FromMasks(uint pfFlags, uint bits, uint r, uint g, uint b, uint a)
    {
        if ((pfFlags & DdpfRgb) != 0 && bits == 32)
        {
            if (r == 0x000000FF && g == 0x0000FF00 && b == 0x00FF0000) return PixelFormat.RGBA8;
            if (r == 0x00FF0000 && g == 0x0000FF00 && b == 0x000000FF) return PixelFormat.BGRA8;
        }
        if ((pfFlags & DdpfLuminance) != 0 && bits == 8 && (pfFlags & DdpfAlphaPixels) == 0) return PixelFormat.R8;
        return PixelFormat.Unknown;
    }

    private static uint U32(ReadOnlySpan<byte> s, int offset) => BinaryPrimitives.ReadUInt32LittleEndian(s[offset..]);

    private static int ReadAtLeast(Stream s, Span<byte> buffer)
    {
        s.Position = 0;
        int total = 0;
        while (total < buffer.Length)
        {
            int n = s.Read(buffer[total..]);
            if (n == 0) break;
            total += n;
        }
        return total;
    }
}
