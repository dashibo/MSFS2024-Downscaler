using DownScaler24K.Core.Textures;

namespace DownScaler24K.Core.Imaging;

/// <summary>How pixel values are averaged when a texture is made smaller.</summary>
public enum SampleMode
{
    /// <summary>Colour stored in sRGB: averaged in linear light, then converted back.</summary>
    Srgb,
    /// <summary>Data (roughness, metal, AO, masks): averaged as stored.</summary>
    Linear,
    /// <summary>Tangent-space normal in R/G: averaged as vectors and renormalised; B holds the reconstructed Z.</summary>
    Normal,
    /// <summary>
    /// MSFS 2024 "COMP" texture (R = ambient occlusion, G = roughness, B = metal): the simulator's texture compiler
    /// averages the occlusion channel in linear light like a colour, and roughness and metal as stored. Measured on
    /// 25 COMP textures with maker mipmaps: red is off by 2–6 of 255 this way, by 8–44 when averaged as stored.
    /// </summary>
    OcclusionRoughMetal,
}

/// <summary>
/// Power-of-two box filtering with correct colour handling. Large textures are processed in strips, so an 8K
/// source never has to be held in memory as floating point.
/// </summary>
public static class Resampler
{
    private static readonly float[] SrgbToLinearLut = Enumerable.Range(0, 256).Select(i => SrgbToLinear(i / 255f)).ToArray();

    /// <summary>Reads mip level 0 and reduces it by <paramref name="factor"/> (a power of two).</summary>
    public static RgbaImage ReduceFromFile(TextureInfo info, int factor, SampleMode mode, bool alphaWeighted, CancellationToken cancel = default)
    {
        var lvl = info.Levels[0];
        int outW = Math.Max(1, lvl.Width / factor), outH = Math.Max(1, lvl.Height / factor);
        var result = new RgbaImage(outW, outH);
        int stripRows = Math.Max(factor, Lcm(4, factor) * Math.Max(1, 256 / Lcm(4, factor)));
        for (int y0 = 0; y0 < outH * factor; y0 += stripRows)
        {
            cancel.ThrowIfCancellationRequested();
            int rows = Math.Min(stripRows, outH * factor - y0);
            var strip = TextureDecoder.DecodeRegion(info, 0, 0, y0, lvl.Width, rows);
            var small = Reduce(strip, factor, mode, alphaWeighted);
            for (int r = 0; r < small.Height && y0 / factor + r < outH; r++)
                Buffer.BlockCopy(small.Pixels, r * small.Stride, result.Pixels, (y0 / factor + r) * result.Stride, Math.Min(small.Stride, result.Stride));
        }
        return result;
    }

    /// <summary>Reduces an image by an integer factor using the colour rules of <paramref name="mode"/>.</summary>
    public static RgbaImage Reduce(RgbaImage src, int factor, SampleMode mode, bool alphaWeighted)
    {
        if (factor <= 1) return src;
        int w = Math.Max(1, src.Width / factor), h = Math.Max(1, src.Height / factor);
        var dst = new RgbaImage(w, h);
        int fx = Math.Min(factor, src.Width), fy = Math.Min(factor, src.Height);
        var p = src.Pixels;
        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            double r = 0, g = 0, b = 0, a = 0, weight = 0;
            for (int dy = 0; dy < fy; dy++)
            {
                int o = ((y * fy + dy) * src.Width + x * fx) * 4;
                for (int dx = 0; dx < fx; dx++, o += 4)
                {
                    double al = p[o + 3] / 255.0;
                    double wgt = alphaWeighted ? al : 1;
                    switch (mode)
                    {
                        case SampleMode.Srgb:
                            r += SrgbToLinearLut[p[o]] * wgt; g += SrgbToLinearLut[p[o + 1]] * wgt; b += SrgbToLinearLut[p[o + 2]] * wgt; break;
                        case SampleMode.Normal:
                            r += p[o] / 127.5 - 1; g += p[o + 1] / 127.5 - 1; break;
                        case SampleMode.OcclusionRoughMetal:
                            r += SrgbToLinearLut[p[o]] * wgt; g += p[o + 1] / 255.0 * wgt; b += p[o + 2] / 255.0 * wgt; break;
                        default:
                            r += p[o] / 255.0 * wgt; g += p[o + 1] / 255.0 * wgt; b += p[o + 2] / 255.0 * wgt; break;
                    }
                    a += al;
                    weight += wgt;
                }
            }
            int n = fx * fy, d = (y * w + x) * 4;
            if (mode == SampleMode.Normal)
            {
                double nx = r / n, ny = g / n, nz = Math.Sqrt(Math.Max(0, 1 - nx * nx - ny * ny));
                double len = Math.Sqrt(nx * nx + ny * ny + nz * nz);
                if (len > 1e-6) { nx /= len; ny /= len; nz /= len; } else { nx = 0; ny = 0; nz = 1; }
                dst.Pixels[d] = UnitToByte(nx * 0.5 + 0.5);
                dst.Pixels[d + 1] = UnitToByte(ny * 0.5 + 0.5);
                dst.Pixels[d + 2] = UnitToByte(nz * 0.5 + 0.5);
                dst.Pixels[d + 3] = 255;
                continue;
            }
            if (weight <= 0) weight = 1; // fully transparent area: colour does not matter
            double cr = r / weight, cg = g / weight, cb = b / weight;
            if (mode == SampleMode.Srgb) { cr = LinearToSrgb((float)cr); cg = LinearToSrgb((float)cg); cb = LinearToSrgb((float)cb); }
            else if (mode == SampleMode.OcclusionRoughMetal) cr = LinearToSrgb((float)cr);
            dst.Pixels[d] = UnitToByte(cr);
            dst.Pixels[d + 1] = UnitToByte(cg);
            dst.Pixels[d + 2] = UnitToByte(cb);
            dst.Pixels[d + 3] = UnitToByte(a / n);
        }
        return dst;
    }

    /// <summary>Full mip chain below <paramref name="top"/> (top itself not included), down to 1×1.</summary>
    public static List<RgbaImage> MipChain(RgbaImage top, SampleMode mode, bool alphaWeighted)
    {
        var chain = new List<RgbaImage>();
        var cur = top;
        while (cur.Width > 1 || cur.Height > 1)
        {
            cur = ReduceTwo(cur, mode, alphaWeighted);
            chain.Add(cur);
        }
        return chain;
    }

    /// <summary>Halves each side that is larger than 1 (non-square chains end at 1×1 like MSFS expects).</summary>
    private static RgbaImage ReduceTwo(RgbaImage src, SampleMode mode, bool alphaWeighted)
    {
        if (src.Width > 1 && src.Height > 1) return Reduce(src, 2, mode, alphaWeighted);
        // One side already 1: average pairs along the other side.
        var padded = src.Width == 1 ? Transpose(src) : src;
        var row = new RgbaImage(padded.Width, 2);
        Buffer.BlockCopy(padded.Pixels, 0, row.Pixels, 0, padded.Stride);
        Buffer.BlockCopy(padded.Pixels, 0, row.Pixels, padded.Stride, padded.Stride);
        var reduced = Reduce(row, 2, mode, alphaWeighted);
        return src.Width == 1 ? Transpose(reduced) : reduced;
    }

    private static RgbaImage Transpose(RgbaImage img)
    {
        var t = new RgbaImage(img.Height, img.Width);
        for (int y = 0; y < img.Height; y++)
            for (int x = 0; x < img.Width; x++)
                Buffer.BlockCopy(img.Pixels, (y * img.Width + x) * 4, t.Pixels, (x * t.Width + y) * 4, 4);
        return t;
    }

    public static float SrgbToLinear(float c) => c <= 0.04045f ? c / 12.92f : MathF.Pow((c + 0.055f) / 1.055f, 2.4f);
    public static float LinearToSrgb(float c) => c <= 0.0031308f ? c * 12.92f : 1.055f * MathF.Pow(c, 1 / 2.4f) - 0.055f;

    private static byte UnitToByte(double v) => (byte)Math.Clamp((int)Math.Round(v * 255), 0, 255);
    private static int Lcm(int a, int b) { int x = a, y = b; while (y != 0) (x, y) = (y, x % y); return a / x * b; }
}
