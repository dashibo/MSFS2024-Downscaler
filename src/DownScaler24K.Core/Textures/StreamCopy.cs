using System.Buffers;

namespace DownScaler24K.Core.Textures;

internal static class StreamCopy
{
    private const int BufferSize = 1 << 20;

    public static void CopyRange(Stream source, long offset, long length, Stream destination)
    {
        source.Position = offset;
        byte[] buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
        try
        {
            long left = length;
            while (left > 0)
            {
                int n = source.Read(buffer, 0, (int)Math.Min(buffer.Length, left));
                if (n == 0) throw new EndOfStreamException("Quelldatei endet zu früh.");
                destination.Write(buffer, 0, n);
                left -= n;
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    /// <summary>True when both byte ranges are identical.</summary>
    public static bool RangesEqual(Stream a, long offsetA, Stream b, long offsetB, long length)
    {
        a.Position = offsetA;
        b.Position = offsetB;
        byte[] bufA = ArrayPool<byte>.Shared.Rent(BufferSize), bufB = ArrayPool<byte>.Shared.Rent(BufferSize);
        try
        {
            long left = length;
            while (left > 0)
            {
                int want = (int)Math.Min(BufferSize, left);
                a.ReadExactly(bufA, 0, want);
                b.ReadExactly(bufB, 0, want);
                if (!bufA.AsSpan(0, want).SequenceEqual(bufB.AsSpan(0, want))) return false;
                left -= want;
            }
            return true;
        }
        catch (EndOfStreamException)
        {
            return false;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(bufA);
            ArrayPool<byte>.Shared.Return(bufB);
        }
    }

    public static void WriteZeros(Stream s, int count)
    {
        for (int i = 0; i < count; i++) s.WriteByte(0);
    }
}
