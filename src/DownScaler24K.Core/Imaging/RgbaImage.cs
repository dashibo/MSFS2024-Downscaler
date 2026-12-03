namespace DownScaler24K.Core.Imaging;

/// <summary>Simple 8-bit RGBA image (row-major, 4 bytes per pixel).</summary>
public sealed class RgbaImage(int width, int height, byte[]? pixels = null)
{
    public int Width { get; } = width;
    public int Height { get; } = height;
    public byte[] Pixels { get; } = pixels ?? new byte[width * height * 4];

    public int Stride => Width * 4;

    /// <summary>Copies a rectangle (clamped to the image).</summary>
    public RgbaImage Crop(int x, int y, int w, int h)
    {
        x = Math.Clamp(x, 0, Width); y = Math.Clamp(y, 0, Height);
        w = Math.Clamp(w, 0, Width - x); h = Math.Clamp(h, 0, Height - y);
        var r = new RgbaImage(Math.Max(1, w), Math.Max(1, h));
        for (int row = 0; row < h; row++)
            Buffer.BlockCopy(Pixels, ((y + row) * Width + x) * 4, r.Pixels, row * r.Stride, w * 4);
        return r;
    }

    /// <summary>Box filter by an integer factor (averages factor×factor pixels). Used for previews.</summary>
    public RgbaImage Downsample(int factor)
    {
        if (factor <= 1) return this;
        int w = Math.Max(1, Width / factor), h = Math.Max(1, Height / factor);
        var r = new RgbaImage(w, h);
        // A side shorter than the factor (e.g. 512×1) is averaged as a whole instead of read past its end.
        int fx = Math.Min(factor, Width), fy = Math.Min(factor, Height);
        int n = fx * fy;
        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            int sr = 0, sg = 0, sb = 0, sa = 0;
            for (int dy = 0; dy < fy; dy++)
            {
                int row = ((y * fy + dy) * Width + x * fx) * 4;
                for (int dx = 0; dx < fx; dx++, row += 4)
                {
                    sr += Pixels[row]; sg += Pixels[row + 1]; sb += Pixels[row + 2]; sa += Pixels[row + 3];
                }
            }
            int o = (y * w + x) * 4;
            r.Pixels[o] = (byte)(sr / n); r.Pixels[o + 1] = (byte)(sg / n); r.Pixels[o + 2] = (byte)(sb / n); r.Pixels[o + 3] = (byte)(sa / n);
        }
        return r;
    }

    /// <summary>Bilinear resize (like a GPU sampling an enlarged texture); used to compare before/after pixel by pixel.</summary>
    public RgbaImage ResizeBilinear(int w, int h)
    {
        if (w == Width && h == Height) return this;
        var r = new RgbaImage(w, h);
        double sx = (double)Width / w, sy = (double)Height / h;
        for (int y = 0; y < h; y++)
        {
            double fy = Math.Max(0, (y + 0.5) * sy - 0.5);
            int y0 = Math.Min((int)fy, Height - 1), y1 = Math.Min(y0 + 1, Height - 1);
            double ty = fy - y0;
            for (int x = 0; x < w; x++)
            {
                double fx = Math.Max(0, (x + 0.5) * sx - 0.5);
                int x0 = Math.Min((int)fx, Width - 1), x1 = Math.Min(x0 + 1, Width - 1);
                double tx = fx - x0;
                int o = (y * w + x) * 4;
                for (int c = 0; c < 4; c++)
                {
                    double top = Pixels[(y0 * Width + x0) * 4 + c] * (1 - tx) + Pixels[(y0 * Width + x1) * 4 + c] * tx;
                    double bottom = Pixels[(y1 * Width + x0) * 4 + c] * (1 - tx) + Pixels[(y1 * Width + x1) * 4 + c] * tx;
                    r.Pixels[o + c] = (byte)Math.Clamp((int)Math.Round(top * (1 - ty) + bottom * ty), 0, 255);
                }
            }
        }
        return r;
    }

    /// <summary>
    /// Heat map of the difference to <paramref name="other"/> (same size): black = identical, yellow/red = lost detail.
    /// Differences are amplified so that small losses become visible.
    /// </summary>
    public RgbaImage DifferenceTo(RgbaImage other, int amplify = 6)
    {
        var r = new RgbaImage(Width, Height);
        for (int i = 0; i < Pixels.Length; i += 4)
        {
            int d = (Math.Abs(Pixels[i] - other.Pixels[i]) + Math.Abs(Pixels[i + 1] - other.Pixels[i + 1]) + Math.Abs(Pixels[i + 2] - other.Pixels[i + 2])) / 3;
            int v = Math.Min(255, d * amplify);
            r.Pixels[i] = (byte)v;                                   // red grows first …
            r.Pixels[i + 1] = (byte)Math.Max(0, (v - 128) * 2);      // … then turns yellow for large differences
            r.Pixels[i + 2] = 0;
            r.Pixels[i + 3] = 255;
        }
        return r;
    }

    /// <summary>Centre (0..1) of the area with the most fine detail – a good place to compare before and after.</summary>
    public (double X, double Y) MostDetailedSpot(int grid = 12)
    {
        double best = -1; (double, double) spot = (0.5, 0.5);
        int cw = Math.Max(2, Width / grid), ch = Math.Max(2, Height / grid);
        for (int gy = 0; gy + ch <= Height; gy += ch)
            for (int gx = 0; gx + cw <= Width; gx += cw)
            {
                double energy = 0;
                for (int y = gy; y < gy + ch - 1; y++)
                    for (int x = gx; x < gx + cw - 1; x++)
                    {
                        int o = (y * Width + x) * 4, right = o + 4, down = o + Stride;
                        for (int c = 0; c < 3; c++)
                            energy += Math.Abs(Pixels[o + c] - Pixels[right + c]) + Math.Abs(Pixels[o + c] - Pixels[down + c]);
                    }
                if (energy > best) { best = energy; spot = ((gx + cw / 2.0) / Width, (gy + ch / 2.0) / Height); }
            }
        return spot;
    }

    /// <summary>Shows one channel as grey (0=R, 1=G, 2=B, 3=A), fully opaque.</summary>
    public RgbaImage Channel(int channel)
    {
        var r = new RgbaImage(Width, Height);
        for (int i = 0; i < Pixels.Length; i += 4)
        {
            byte v = Pixels[i + channel];
            r.Pixels[i] = r.Pixels[i + 1] = r.Pixels[i + 2] = v;
            r.Pixels[i + 3] = 255;
        }
        return r;
    }

    /// <summary>Converts RGBA to BGRA in place order for WPF's Bgra32 (returns a new buffer).</summary>
    public byte[] ToBgra()
    {
        var b = new byte[Pixels.Length];
        for (int i = 0; i < Pixels.Length; i += 4)
        {
            b[i] = Pixels[i + 2]; b[i + 1] = Pixels[i + 1]; b[i + 2] = Pixels[i]; b[i + 3] = Pixels[i + 3];
        }
        return b;
    }
}
