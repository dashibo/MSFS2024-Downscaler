namespace DownScaler24K.Core.Textures;

/// <summary>Pixel formats DownScaler24K understands. Colour space (sRGB) and signedness are tracked separately.</summary>
public enum PixelFormat
{
    Unknown = 0,
    BC1, BC2, BC3, BC4, BC5, BC6H, BC7,
    R8, RG8, RGBA8, BGRA8, RGBA16F, RGBA32F,
}

public static class PixelFormatInfo
{
    public static bool IsBlockCompressed(PixelFormat f) => f is >= PixelFormat.BC1 and <= PixelFormat.BC7;

    /// <summary>Bytes per 4×4 block for BC formats, bytes per pixel otherwise.</summary>
    public static int BytesPerBlockOrPixel(PixelFormat f) => f switch
    {
        PixelFormat.BC1 or PixelFormat.BC4 => 8,
        PixelFormat.BC2 or PixelFormat.BC3 or PixelFormat.BC5 or PixelFormat.BC6H or PixelFormat.BC7 => 16,
        PixelFormat.R8 => 1,
        PixelFormat.RG8 => 2,
        PixelFormat.RGBA8 or PixelFormat.BGRA8 => 4,
        PixelFormat.RGBA16F => 8,
        PixelFormat.RGBA32F => 16,
        _ => 0,
    };

    /// <summary>Byte size of one mip level (single 2D image).</summary>
    public static long LevelByteSize(PixelFormat f, int width, int height)
    {
        int bytes = BytesPerBlockOrPixel(f);
        if (IsBlockCompressed(f))
            return (long)Math.Max(1, (width + 3) / 4) * Math.Max(1, (height + 3) / 4) * bytes;
        return (long)width * height * bytes;
    }

    public static string DisplayName(PixelFormat f) => f switch
    {
        PixelFormat.RGBA8 => "RGBA8 (unkomprimiert)",
        PixelFormat.BGRA8 => "BGRA8 (unkomprimiert)",
        PixelFormat.R8 => "R8 (unkomprimiert)",
        PixelFormat.RG8 => "RG8 (unkomprimiert)",
        PixelFormat.RGBA16F => "RGBA16F (unkomprimiert)",
        PixelFormat.RGBA32F => "RGBA32F (unkomprimiert)",
        _ => f.ToString(),
    };
}
