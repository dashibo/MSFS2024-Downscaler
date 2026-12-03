using BCnEncoder.Encoder;
using BCnEncoder.Shared;
using DownScaler24K.Core.Textures;
using PixelFormat = DownScaler24K.Core.Textures.PixelFormat;

namespace DownScaler24K.Core.Imaging;

/// <summary>Compresses RGBA images into the block formats MSFS uses.</summary>
public static class TextureEncoder
{
    public static bool CanEncode(PixelFormat f) => f is PixelFormat.BC1 or PixelFormat.BC2 or PixelFormat.BC3 or PixelFormat.BC4
        or PixelFormat.BC5 or PixelFormat.BC7 or PixelFormat.RGBA8 or PixelFormat.BGRA8 or PixelFormat.R8 or PixelFormat.RG8;

    /// <param name="signed">Only for BC4/BC5: values are stored as -1..1 (MSFS 2020 "BC5S" normal maps).</param>
    /// <param name="progress">Share done (0–1) while a BC1/2/3/7 level is encoded (these can take a minute for 4K).</param>
    public static byte[] Encode(RgbaImage img, PixelFormat format, bool signed, bool hasAlpha, CancellationToken cancel = default, Action<double>? progress = null)
    {
        cancel.ThrowIfCancellationRequested();
        return format switch
        {
            PixelFormat.BC4 => EncodeBc4Bc5(img, twoChannels: false, signed),
            PixelFormat.BC5 => EncodeBc4Bc5(img, twoChannels: true, signed),
            PixelFormat.RGBA8 => (byte[])img.Pixels.Clone(),
            PixelFormat.BGRA8 => img.ToBgra(),
            PixelFormat.R8 => Channels(img, 1),
            PixelFormat.RG8 => Channels(img, 2),
            _ => WithLibrary(img, format switch
            {
                PixelFormat.BC1 => hasAlpha ? CompressionFormat.Bc1WithAlpha : CompressionFormat.Bc1,
                PixelFormat.BC2 => CompressionFormat.Bc2,
                PixelFormat.BC3 => CompressionFormat.Bc3,
                PixelFormat.BC7 => CompressionFormat.Bc7,
                _ => throw new NotSupportedException($"Kodieren nach {format} wird nicht unterstützt."),
            }, cancel, progress),
        };
    }

    /// <summary>The first one or two channels of every pixel (R8, RG8).</summary>
    private static byte[] Channels(RgbaImage img, int count)
    {
        var data = new byte[img.Width * img.Height * count];
        for (int p = 0, d = 0; p < img.Pixels.Length; p += 4)
            for (int c = 0; c < count; c++) data[d++] = img.Pixels[p + c];
        return data;
    }

    private static byte[] WithLibrary(RgbaImage img, CompressionFormat format, CancellationToken cancel, Action<double>? progress)
    {
        var encoder = new BcEncoder(format);
        encoder.OutputOptions.GenerateMipMaps = false;
        encoder.OutputOptions.Quality = CompressionQuality.Balanced;
        encoder.Options.IsParallel = true;
        if (progress is not null) encoder.Options.Progress = new DirectProgress(progress);
        // BCnEncoder pads to whole blocks itself; the result is exactly one level. The async call stops on cancel.
        var levels = encoder.EncodeToRawBytesAsync(img.Pixels, img.Width, img.Height, BCnEncoder.Encoder.PixelFormat.Rgba32, cancel).GetAwaiter().GetResult();
        cancel.ThrowIfCancellationRequested();
        return levels[0];
    }

    /// <summary>
    /// Passes the encoder's progress on at once (Progress&lt;T&gt; would queue it to another thread), but only in steps
    /// of 0.1 % – the encoder reports every single block, over a million times for a 4K texture.
    /// </summary>
    private sealed class DirectProgress(Action<double> report) : IProgress<ProgressElement>
    {
        private int _last = -1;

        public void Report(ProgressElement value)
        {
            int permille = (int)(value.Percentage * 1000);
            int last = Volatile.Read(ref _last);
            if (permille > last && Interlocked.CompareExchange(ref _last, permille, last) == last) report(permille / 1000.0);
        }
    }

    /// <summary>BC4/BC5 encoder (unsigned and signed). For BC5 the source is a normal map in R/G.</summary>
    private static byte[] EncodeBc4Bc5(RgbaImage img, bool twoChannels, bool signed)
    {
        int bw = Math.Max(1, (img.Width + 3) / 4), bh = Math.Max(1, (img.Height + 3) / 4);
        int blockBytes = twoChannels ? 16 : 8;
        var output = new byte[bw * bh * blockBytes];
        Parallel.For(0, bh, by =>
        {
            Span<float> values = stackalloc float[16];
            for (int bx = 0; bx < bw; bx++)
            {
                int o = (by * bw + bx) * blockBytes;
                for (int ch = 0; ch < (twoChannels ? 2 : 1); ch++)
                {
                    for (int i = 0; i < 16; i++)
                    {
                        int x = Math.Min(bx * 4 + i % 4, img.Width - 1), y = Math.Min(by * 4 + i / 4, img.Height - 1);
                        byte v = img.Pixels[(y * img.Width + x) * 4 + ch];
                        values[i] = signed ? v / 127.5f - 1f : v / 255f;
                    }
                    EncodeAlphaBlock(values, signed, output.AsSpan(o + ch * 8, 8));
                }
            }
        });
        return output;
    }

    /// <summary>One BC4 block using the 8-value mode (endpoint0 &gt; endpoint1), with nearest-index selection.</summary>
    private static void EncodeAlphaBlock(ReadOnlySpan<float> v, bool signed, Span<byte> block)
    {
        float min = float.MaxValue, max = float.MinValue;
        foreach (float f in v) { min = MathF.Min(min, f); max = MathF.Max(max, f); }
        int e0, e1;
        if (signed)
        {
            e0 = Math.Clamp((int)MathF.Round(max * 127), -127, 127);
            e1 = Math.Clamp((int)MathF.Round(min * 127), -127, 127);
        }
        else
        {
            e0 = Math.Clamp((int)MathF.Round(max * 255), 0, 255);
            e1 = Math.Clamp((int)MathF.Round(min * 255), 0, 255);
        }
        if (e0 == e1)
        {
            // Flat block: any index works; keep e0 > e1 when possible so the decoder uses the 8-value mode.
            if (e0 > (signed ? -127 : 0)) e1 = e0 - 1; else e0 = e1 + 1;
        }
        float scale = signed ? 127f : 255f;
        float f0 = e0 / scale, f1 = e1 / scale;
        Span<float> pal = stackalloc float[8];
        pal[0] = f0; pal[1] = f1;
        for (int i = 1; i < 7; i++) pal[i + 1] = ((7 - i) * f0 + i * f1) / 7f;

        block[0] = signed ? (byte)(sbyte)e0 : (byte)e0;
        block[1] = signed ? (byte)(sbyte)e1 : (byte)e1;
        ulong bits = 0;
        for (int i = 0; i < 16; i++)
        {
            int best = 0; float bestErr = float.MaxValue;
            for (int k = 0; k < 8; k++)
            {
                float err = MathF.Abs(pal[k] - v[i]);
                if (err < bestErr) { bestErr = err; best = k; }
            }
            bits |= (ulong)best << (3 * i);
        }
        for (int i = 0; i < 6; i++) block[2 + i] = (byte)(bits >> (8 * i));
    }
}
