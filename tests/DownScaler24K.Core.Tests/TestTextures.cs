using System.Buffers.Binary;
using System.Text;
using DownScaler24K.Core.Textures;

namespace DownScaler24K.Core.Tests;

/// <summary>Builds small synthetic DDS and KTX2 files whose mip levels carry recognisable byte patterns.</summary>
internal static class TestTextures
{
    public static byte[] LevelPattern(int level, long length)
    {
        var data = new byte[length];
        uint x = (uint)(level * 7919 + 17);
        for (long i = 0; i < length; i++)
        {
            x = x * 1664525 + 1013904223;
            data[i] = (byte)(x >> 24);
        }
        return data;
    }

    public static byte[] DdsLegacy(string fourCC, int width, int height, int mips, PixelFormat format)
    {
        var header = new byte[128];
        var h = header.AsSpan();
        BinaryPrimitives.WriteUInt32LittleEndian(h, DdsFile.Magic);
        BinaryPrimitives.WriteUInt32LittleEndian(h[4..], 124);
        uint flags = 0x1 | 0x2 | 0x4 | 0x1000 | 0x80000 | (mips > 1 ? 0x20000u : 0u);
        BinaryPrimitives.WriteUInt32LittleEndian(h[8..], flags);
        BinaryPrimitives.WriteUInt32LittleEndian(h[12..], (uint)height);
        BinaryPrimitives.WriteUInt32LittleEndian(h[16..], (uint)width);
        BinaryPrimitives.WriteUInt32LittleEndian(h[20..], (uint)PixelFormatInfo.LevelByteSize(format, width, height));
        BinaryPrimitives.WriteUInt32LittleEndian(h[28..], mips > 1 ? (uint)mips : 0);
        BinaryPrimitives.WriteUInt32LittleEndian(h[76..], 32);
        BinaryPrimitives.WriteUInt32LittleEndian(h[80..], 0x4);
        Encoding.ASCII.GetBytes(fourCC).CopyTo(h[84..]);
        BinaryPrimitives.WriteUInt32LittleEndian(h[108..], 0x1000 | (mips > 1 ? 0x400008u : 0u));
        return Concat(header, Levels(format, width, height, mips));
    }

    public static byte[] DdsDx10(uint dxgi, int width, int height, int mips, PixelFormat format, uint caps2 = 0, uint arraySize = 1)
    {
        var bytes = DdsLegacy("DX10", width, height, mips, format);
        var header = new byte[148];
        bytes.AsSpan(0, 128).CopyTo(header);
        var h = header.AsSpan();
        BinaryPrimitives.WriteUInt32LittleEndian(h[112..], caps2);
        BinaryPrimitives.WriteUInt32LittleEndian(h[128..], dxgi);
        BinaryPrimitives.WriteUInt32LittleEndian(h[132..], 3); // TEXTURE2D
        BinaryPrimitives.WriteUInt32LittleEndian(h[140..], arraySize);
        return Concat(header, Levels(format, width, height, mips));
    }

    /// <summary>KTX2 with levels stored smallest-first, a DFD stub and key/value data, like MSFS 2024 output.</summary>
    public static byte[] Ktx2(uint vkFormat, int width, int height, int mips, PixelFormat format, byte[]? kvd = null, uint supercompression = 0)
    {
        kvd ??= KeyValue("KTXwriter", "test");
        byte[] dfd = new byte[44];
        BinaryPrimitives.WriteUInt32LittleEndian(dfd, 44);
        int levelCount = mips;
        int align = PixelFormatInfo.BytesPerBlockOrPixel(format) % 4 == 0 ? PixelFormatInfo.BytesPerBlockOrPixel(format) : 4;

        long pos = 80 + 24L * levelCount;
        long dfdOff = pos; pos += dfd.Length;
        long kvdOff = Align(pos, 4); pos = kvdOff + kvd.Length;
        var lens = new long[levelCount];
        var offs = new long[levelCount];
        for (int i = 0; i < levelCount; i++)
            lens[i] = PixelFormatInfo.LevelByteSize(format, Math.Max(1, width >> i), Math.Max(1, height >> i));
        for (int i = levelCount - 1; i >= 0; i--) { pos = Align(pos, align); offs[i] = pos; pos += lens[i]; }

        var file = new byte[pos];
        var s = file.AsSpan();
        new byte[] { 0xAB, 0x4B, 0x54, 0x58, 0x20, 0x32, 0x30, 0xBB, 0x0D, 0x0A, 0x1A, 0x0A }.CopyTo(s);
        BinaryPrimitives.WriteUInt32LittleEndian(s[12..], vkFormat);
        BinaryPrimitives.WriteUInt32LittleEndian(s[16..], 1);
        BinaryPrimitives.WriteUInt32LittleEndian(s[20..], (uint)width);
        BinaryPrimitives.WriteUInt32LittleEndian(s[24..], (uint)height);
        BinaryPrimitives.WriteUInt32LittleEndian(s[36..], 1);
        BinaryPrimitives.WriteUInt32LittleEndian(s[40..], (uint)levelCount);
        BinaryPrimitives.WriteUInt32LittleEndian(s[44..], supercompression);
        BinaryPrimitives.WriteUInt32LittleEndian(s[48..], (uint)dfdOff);
        BinaryPrimitives.WriteUInt32LittleEndian(s[52..], (uint)dfd.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(s[56..], (uint)kvdOff);
        BinaryPrimitives.WriteUInt32LittleEndian(s[60..], (uint)kvd.Length);
        for (int i = 0; i < levelCount; i++)
        {
            var e = s.Slice(80 + 24 * i, 24);
            BinaryPrimitives.WriteUInt64LittleEndian(e, (ulong)offs[i]);
            BinaryPrimitives.WriteUInt64LittleEndian(e[8..], (ulong)lens[i]);
            BinaryPrimitives.WriteUInt64LittleEndian(e[16..], (ulong)lens[i]);
            LevelPattern(i, lens[i]).CopyTo(s[(int)offs[i]..]);
        }
        dfd.CopyTo(s[(int)dfdOff..]);
        kvd.CopyTo(s[(int)kvdOff..]);
        return file;
    }

    /// <summary>Smooth test picture: colour gradients, a hard edge and a soft alpha ramp.</summary>
    public static DownScaler24K.Core.Imaging.RgbaImage Gradient(int w, int h, bool alpha = false)
    {
        var img = new DownScaler24K.Core.Imaging.RgbaImage(w, h);
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int o = (y * w + x) * 4;
                img.Pixels[o] = (byte)(x * 255 / Math.Max(1, w - 1));
                img.Pixels[o + 1] = (byte)(y * 255 / Math.Max(1, h - 1));
                img.Pixels[o + 2] = (byte)(x < w / 2 ? 40 : 220);
                img.Pixels[o + 3] = alpha ? (byte)(255 - x * 255 / Math.Max(1, w - 1)) : (byte)255;
            }
        return img;
    }

    /// <summary>Single-level DDS (legacy header) whose content is the encoded image.</summary>
    public static byte[] DdsFromImage(string fourCC, PixelFormat format, DownScaler24K.Core.Imaging.RgbaImage img, bool signed = false)
    {
        var bytes = DdsLegacy(fourCC, img.Width, img.Height, 1, format);
        var data = DownScaler24K.Core.Imaging.TextureEncoder.Encode(img, format, signed, hasAlpha: false);
        data.CopyTo(bytes, 128);
        return bytes;
    }

    public static byte[] KeyValue(string key, string value)
    {
        var kv = Encoding.UTF8.GetBytes(key + "\0" + value + "\0");
        var block = new byte[Align(4 + kv.Length, 4)];
        BinaryPrimitives.WriteUInt32LittleEndian(block, (uint)kv.Length);
        kv.CopyTo(block, 4);
        return block;
    }

    public static string WriteTemp(string dir, string name, byte[] content)
    {
        string path = Path.Combine(dir, name);
        File.WriteAllBytes(path, content);
        return path;
    }

    private static byte[] Levels(PixelFormat format, int width, int height, int mips)
    {
        using var ms = new MemoryStream();
        for (int i = 0; i < Math.Max(1, mips); i++)
            ms.Write(LevelPattern(i, PixelFormatInfo.LevelByteSize(format, Math.Max(1, width >> i), Math.Max(1, height >> i))));
        return ms.ToArray();
    }

    private static byte[] Concat(byte[] a, byte[] b)
    {
        var r = new byte[a.Length + b.Length];
        a.CopyTo(r, 0);
        b.CopyTo(r, a.Length);
        return r;
    }

    private static long Align(long v, int a) => (v + a - 1) / a * a;
    private static int Align(int v, int a) => (v + a - 1) / a * a;
}

/// <summary>Creates and removes a private temp folder for each test class.</summary>
public sealed class TempFolder : IDisposable
{
    public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "DownScaler24K.Tests", Guid.NewGuid().ToString("N"));

    public TempFolder() => Directory.CreateDirectory(Path);

    public void Dispose()
    {
        try { Directory.Delete(Path, recursive: true); }
        catch (IOException) { }
    }
}
