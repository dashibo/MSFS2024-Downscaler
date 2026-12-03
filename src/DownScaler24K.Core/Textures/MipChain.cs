namespace DownScaler24K.Core.Textures;

internal static class MipChain
{
    public static int LevelDimension(int size, int level) => Math.Max(1, size >> level);

    /// <summary>Builds contiguous level entries (DDS layout: largest level first, packed back to back).</summary>
    public static List<MipLevel> Contiguous(PixelFormat format, int width, int height, int count, long dataOffset)
    {
        var levels = new List<MipLevel>(count);
        long offset = dataOffset;
        for (int i = 0; i < count; i++)
        {
            int w = LevelDimension(width, i), h = LevelDimension(height, i);
            long len = PixelFormatInfo.LevelByteSize(format, w, h);
            levels.Add(new MipLevel(i, w, h, offset, len));
            offset += len;
        }
        return levels;
    }

    /// <summary>Number of levels in a full chain down to 1×1.</summary>
    public static int FullChainLength(int width, int height)
    {
        int n = 1, s = Math.Max(width, height);
        while (s > 1) { s >>= 1; n++; }
        return n;
    }
}
