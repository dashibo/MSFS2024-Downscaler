using BCnEncoder.Decoder;
using BCnEncoder.Shared;
using DownScaler24K.Core.Textures;

namespace DownScaler24K.Core.Imaging;

/// <summary>
/// Decodes parts of a texture into RGBA for the preview. Only the blocks that are needed are read from disk,
/// so a 1:1 view of an 8K texture costs a few hundred KB instead of the whole file.
/// </summary>
public static class TextureDecoder
{
    /// <summary>Formats the preview can show.</summary>
    public static bool CanDecode(PixelFormat f) => f is PixelFormat.BC1 or PixelFormat.BC2 or PixelFormat.BC3 or PixelFormat.BC4
        or PixelFormat.BC5 or PixelFormat.BC7 or PixelFormat.RGBA8 or PixelFormat.BGRA8 or PixelFormat.R8 or PixelFormat.RG8;

    /// <summary>Decodes the rectangle (x, y, w, h) of one mip level.</summary>
    public static RgbaImage DecodeRegion(TextureInfo info, int level, int x, int y, int w, int h)
    {
        var lvl = info.Levels[level];
        x = Math.Clamp(x, 0, lvl.Width - 1); y = Math.Clamp(y, 0, lvl.Height - 1);
        w = Math.Clamp(w, 1, lvl.Width - x); h = Math.Clamp(h, 1, lvl.Height - y);

        using var fs = new FileStream(info.Path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16);
        if (!PixelFormatInfo.IsBlockCompressed(info.Format))
            return ReadUncompressed(fs, info, lvl, x, y, w, h);

        int bx0 = x / 4, by0 = y / 4, bx1 = (x + w + 3) / 4, by1 = (y + h + 3) / 4;
        var decoded = DecodeBlocks(fs, info, lvl, bx0, by0, bx1 - bx0, by1 - by0);
        return decoded.Crop(x - bx0 * 4, y - by0 * 4, w, h);
    }

    /// <summary>
    /// Decodes a whole level reduced by a power-of-two box filter so that the longer side is at most
    /// <paramref name="maxSide"/>. Works in strips, so even an 8K texture never needs the full image in memory.
    /// </summary>
    public static RgbaImage DecodeLevelFitted(TextureInfo info, int level, int maxSide)
    {
        var lvl = info.Levels[level];
        int factor = 1;
        while (Math.Max(lvl.Width, lvl.Height) / factor > maxSide && factor < 1024) factor *= 2;
        if (factor == 1) return DecodeRegion(info, level, 0, 0, lvl.Width, lvl.Height);

        int outW = Math.Max(1, lvl.Width / factor), outH = Math.Max(1, lvl.Height / factor);
        var result = new RgbaImage(outW, outH);
        int stripRows = Math.Max(factor, 256 / factor * factor); // rows per strip, multiple of the factor
        using var fs = new FileStream(info.Path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16);
        int usedRows = Math.Min(outH * factor, lvl.Height);   // a level lower than the factor has fewer rows than outH × factor
        for (int y0 = 0; y0 < usedRows; y0 += stripRows)
        {
            int rows = Math.Min(stripRows, usedRows - y0);
            RgbaImage strip = PixelFormatInfo.IsBlockCompressed(info.Format)
                ? DecodeBlocks(fs, info, lvl, 0, y0 / 4, (lvl.Width + 3) / 4, (rows + 3) / 4).Crop(0, 0, lvl.Width, rows)
                : ReadUncompressed(fs, info, lvl, 0, y0, lvl.Width, rows);
            var small = strip.Downsample(factor);
            int dstRow = y0 / factor;
            for (int r = 0; r < small.Height && dstRow + r < outH; r++)
                Buffer.BlockCopy(small.Pixels, r * small.Stride, result.Pixels, (dstRow + r) * result.Stride, Math.Min(small.Stride, result.Stride));
        }
        return result;
    }

    private static RgbaImage DecodeBlocks(FileStream fs, TextureInfo info, MipLevel lvl, int bx, int by, int bw, int bh)
    {
        int blocksWide = Math.Max(1, (lvl.Width + 3) / 4);
        int blocksHigh = Math.Max(1, (lvl.Height + 3) / 4);
        bh = Math.Min(bh, blocksHigh - by);
        bw = Math.Min(bw, blocksWide - bx);
        int bpb = PixelFormatInfo.BytesPerBlockOrPixel(info.Format);
        var raw = new byte[bw * bh * bpb];
        for (int row = 0; row < bh; row++)
        {
            fs.Position = lvl.Offset + ((long)(by + row) * blocksWide + bx) * bpb;
            fs.ReadExactly(raw, row * bw * bpb, bw * bpb);
        }

        return DecodeBlockData(raw, bw, bh, info.Format, info.IsSigned);
    }

    /// <summary>Decodes raw block data covering bw×bh blocks (used for files and for compression previews).</summary>
    public static RgbaImage DecodeBlockData(byte[] raw, int bw, int bh, PixelFormat format, bool signed)
    {
        int pw = bw * 4, ph = bh * 4;
        return format switch
        {
            PixelFormat.BC4 => DecodeBc4Bc5(raw, bw, bh, twoChannels: false, signed),
            PixelFormat.BC5 => DecodeBc4Bc5(raw, bw, bh, twoChannels: true, signed),
            _ => FromLibrary(raw, pw, ph, format switch
            {
                PixelFormat.BC1 => CompressionFormat.Bc1WithAlpha,
                PixelFormat.BC2 => CompressionFormat.Bc2,
                PixelFormat.BC3 => CompressionFormat.Bc3,
                PixelFormat.BC7 => CompressionFormat.Bc7,
                _ => throw new NotSupportedException($"Vorschau für {format} nicht verfügbar."),
            }),
        };
    }

    private static RgbaImage FromLibrary(byte[] raw, int pw, int ph, CompressionFormat format)
    {
        var colors = new BcDecoder().DecodeRaw(raw, pw, ph, format);
        var img = new RgbaImage(pw, ph);
        for (int i = 0; i < colors.Length; i++)
        {
            var c = colors[i];
            int o = i * 4;
            img.Pixels[o] = c.r; img.Pixels[o + 1] = c.g; img.Pixels[o + 2] = c.b; img.Pixels[o + 3] = c.a;
        }
        return img;
    }

    /// <summary>
    /// BC4/BC5 including the signed variants used by MSFS 2020 normal maps (BC5S). For BC5 the third
    /// component of the normal is reconstructed so the preview looks like a normal map.
    /// </summary>
    private static RgbaImage DecodeBc4Bc5(byte[] raw, int bw, int bh, bool twoChannels, bool signed)
    {
        var img = new RgbaImage(bw * 4, bh * 4);
        int blockBytes = twoChannels ? 16 : 8;
        Span<float> red = stackalloc float[16], green = stackalloc float[16];
        for (int b = 0; b < bw * bh; b++)
        {
            int o = b * blockBytes;
            DecodeAlphaBlock(raw.AsSpan(o, 8), signed, red);
            if (twoChannels) DecodeAlphaBlock(raw.AsSpan(o + 8, 8), signed, green);
            int px = b % bw * 4, py = b / bw * 4;
            for (int i = 0; i < 16; i++)
            {
                int d = ((py + i / 4) * img.Width + px + i % 4) * 4;
                if (twoChannels)
                {
                    float nx = signed ? red[i] : red[i] * 2 - 1, ny = signed ? green[i] : green[i] * 2 - 1;
                    float nz = MathF.Sqrt(MathF.Max(0, 1 - nx * nx - ny * ny));
                    img.Pixels[d] = ToByte(nx * 0.5f + 0.5f);
                    img.Pixels[d + 1] = ToByte(ny * 0.5f + 0.5f);
                    img.Pixels[d + 2] = ToByte(nz * 0.5f + 0.5f);
                }
                else
                {
                    byte v = ToByte(signed ? red[i] * 0.5f + 0.5f : red[i]);
                    img.Pixels[d] = img.Pixels[d + 1] = img.Pixels[d + 2] = v;
                }
                img.Pixels[d + 3] = 255;
            }
        }
        return img;
    }

    /// <summary>One BC4 block: two endpoints and 16 three-bit indices. Values are 0..1 (unsigned) or -1..1 (signed).</summary>
    private static void DecodeAlphaBlock(ReadOnlySpan<byte> block, bool signed, Span<float> output)
    {
        float e0, e1;
        if (signed)
        {
            e0 = Math.Max(-1f, (sbyte)block[0] / 127f);
            e1 = Math.Max(-1f, (sbyte)block[1] / 127f);
        }
        else
        {
            e0 = block[0] / 255f;
            e1 = block[1] / 255f;
        }
        Span<float> pal = stackalloc float[8];
        pal[0] = e0; pal[1] = e1;
        bool sixStep = signed ? (sbyte)block[0] > (sbyte)block[1] : block[0] > block[1];
        if (sixStep)
            for (int i = 1; i < 7; i++) pal[i + 1] = ((7 - i) * e0 + i * e1) / 7f;
        else
        {
            for (int i = 1; i < 5; i++) pal[i + 1] = ((5 - i) * e0 + i * e1) / 5f;
            pal[6] = signed ? -1f : 0f;
            pal[7] = 1f;
        }
        ulong bits = 0;
        for (int i = 0; i < 6; i++) bits |= (ulong)block[2 + i] << (8 * i);
        for (int i = 0; i < 16; i++) output[i] = pal[(int)((bits >> (3 * i)) & 7)];
    }

    private static RgbaImage ReadUncompressed(FileStream fs, TextureInfo info, MipLevel lvl, int x, int y, int w, int h)
    {
        int bpp = PixelFormatInfo.BytesPerBlockOrPixel(info.Format);
        if (info.Format is not (PixelFormat.RGBA8 or PixelFormat.BGRA8 or PixelFormat.R8 or PixelFormat.RG8))
            throw new NotSupportedException($"Vorschau für {info.Format} nicht verfügbar.");
        var img = new RgbaImage(w, h);
        var row = new byte[w * bpp];
        for (int r = 0; r < h; r++)
        {
            fs.Position = lvl.Offset + ((long)(y + r) * lvl.Width + x) * bpp;
            fs.ReadExactly(row);
            for (int i = 0; i < w; i++)
            {
                int s = i * bpp, d = (r * w + i) * 4;
                switch (info.Format)
                {
                    case PixelFormat.RGBA8: img.Pixels[d] = row[s]; img.Pixels[d + 1] = row[s + 1]; img.Pixels[d + 2] = row[s + 2]; img.Pixels[d + 3] = row[s + 3]; break;
                    case PixelFormat.BGRA8: img.Pixels[d] = row[s + 2]; img.Pixels[d + 1] = row[s + 1]; img.Pixels[d + 2] = row[s]; img.Pixels[d + 3] = row[s + 3]; break;
                    case PixelFormat.R8: img.Pixels[d] = img.Pixels[d + 1] = img.Pixels[d + 2] = row[s]; img.Pixels[d + 3] = 255; break;
                    case PixelFormat.RG8: img.Pixels[d] = row[s]; img.Pixels[d + 1] = row[s + 1]; img.Pixels[d + 3] = 255; break;
                }
                if (info.IgnoreAlpha) img.Pixels[d + 3] = 255;   // X8R8G8B8 and the like: the fourth byte is undefined
            }
        }
        return img;
    }

    private static byte ToByte(float v) => (byte)Math.Clamp((int)MathF.Round(v * 255f), 0, 255);
}
