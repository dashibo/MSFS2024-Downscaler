namespace DownScaler24K.Core.Textures;

public enum TextureContainer
{
    Dds,
    Ktx2,
}

/// <summary>Position and size of one mip level inside the file. UnpackedLength differs from Length only for packed KTX2 levels.</summary>
public readonly record struct MipLevel(int Index, int Width, int Height, long Offset, long Length, long UnpackedLength = -1);

/// <summary>Everything DownScaler24K needs to know about a texture file, read from its header only.</summary>
public sealed class TextureInfo
{
    public required string Path { get; init; }
    public required TextureContainer Container { get; init; }
    public required PixelFormat Format { get; init; }
    public bool IsSrgb { get; init; }
    public bool IsSigned { get; init; }
    public required int Width { get; init; }
    public required int Height { get; init; }
    public required IReadOnlyList<MipLevel> Levels { get; init; }
    public required long FileLength { get; init; }

    /// <summary>Set when the file can be read but not processed (cube map, array, supercompression …).</summary>
    public string? UnsupportedReason { get; init; }

    /// <summary>KTX2 supercompression scheme (0 = none). Packed levels can be taken over byte for byte but not decoded.</summary>
    public uint Supercompression { get; init; }

    /// <summary>32-bit format without an alpha channel (legacy DDS X8R8G8B8/X8B8G8R8): the fourth byte is undefined and read as opaque.</summary>
    public bool IgnoreAlpha { get; init; }

    public bool IsPacked => Supercompression != 0;

    /// <summary>The pixels can be read (needed to recalculate or compress the texture).</summary>
    public bool CanDecode => IsSupported && !IsPacked;

    /// <summary>True when the extension says one container but the content is another (e.g. DDS data in a .ktx2 file).</summary>
    public bool ExtensionMismatch { get; init; }

    public int MipCount => Levels.Count;
    public bool HasMipmaps => Levels.Count > 1;
    public int MaxSide => Math.Max(Width, Height);
    public bool IsSupported => UnsupportedReason is null;
    public bool IsUncompressed => !PixelFormatInfo.IsBlockCompressed(Format);

    /// <summary>True when the longer side is larger than the target, i.e. the texture should be reduced. Never upscales.</summary>
    public bool NeedsReduction(int targetMaxSide) => targetMaxSide > 0 && MaxSide > targetMaxSide;

    /// <summary>
    /// Index of the first stored mip level whose longer side is at most <paramref name="targetMaxSide"/>.
    /// 0 when the texture is already small enough; null when no stored level fits and the texture
    /// would have to be resampled instead (typically a texture without mipmaps).
    /// </summary>
    public int? FirstLevelForTarget(int targetMaxSide)
    {
        if (!NeedsReduction(targetMaxSide)) return 0;
        for (int i = 1; i < Levels.Count; i++)
            if (Math.Max(Levels[i].Width, Levels[i].Height) <= targetMaxSide)
                return i;
        return null;
    }

    public override string ToString() =>
        $"{Container} {Format}{(IsSrgb ? " sRGB" : "")} {Width}x{Height}, {MipCount} Mip-Stufen";
}

/// <summary>One freshly encoded mip level.</summary>
public sealed record EncodedLevel(int Width, int Height, byte[] Data);

/// <summary>Raised when a file is not a texture DownScaler24K can read.</summary>
public sealed class TextureFormatException(string message) : Exception(message);
