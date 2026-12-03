using System.Buffers.Binary;

namespace DownScaler24K.Core.Textures;

/// <summary>
/// Khronos Data Format Descriptor (basic block) for block-compressed formats, as required in every KTX2 file.
/// Only needed when DownScaler24K changes the format of a texture (uncompressed → BC).
/// </summary>
internal static class Ktx2Dfd
{
    // KHR_DF_MODEL_* colour models for BC formats.
    private const byte ModelBc1A = 128, ModelBc2 = 129, ModelBc3 = 130, ModelBc4 = 131, ModelBc5 = 132, ModelBc7 = 134;
    private const byte PrimariesBt709 = 1, TransferLinear = 1, TransferSrgb = 2;
    private const byte ChannelRed = 0, ChannelGreen = 1, ChannelColor = 0, ChannelAlpha = 15;
    private const byte QualifierSigned = 0x40, QualifierLinear = 0x10;

    public static byte[] ForBlockFormat(PixelFormat format, bool srgb, bool signed)
    {
        // (channel, bit offset, bit length) per sample
        (byte Model, int BlockBytes, (byte Channel, int Offset, int Length, bool LinearAlpha)[] Samples) d = format switch
        {
            PixelFormat.BC1 => (ModelBc1A, 8, [(ChannelColor, 0, 64, false)]),
            PixelFormat.BC2 => (ModelBc2, 16, [(ChannelAlpha, 0, 64, true), (ChannelColor, 64, 64, false)]),
            PixelFormat.BC3 => (ModelBc3, 16, [(ChannelAlpha, 0, 64, true), (ChannelColor, 64, 64, false)]),
            PixelFormat.BC4 => (ModelBc4, 8, [(ChannelRed, 0, 64, false)]),
            PixelFormat.BC5 => (ModelBc5, 16, [(ChannelRed, 0, 64, false), (ChannelGreen, 64, 64, false)]),
            PixelFormat.BC7 => (ModelBc7, 16, [(ChannelColor, 0, 128, false)]),
            _ => throw new NotSupportedException($"Keine Formatbeschreibung für {format}."),
        };

        int blockSize = 24 + 16 * d.Samples.Length;
        var dfd = new byte[4 + blockSize];
        var s = dfd.AsSpan();
        BinaryPrimitives.WriteUInt32LittleEndian(s, (uint)dfd.Length);              // dfdTotalSize
        BinaryPrimitives.WriteUInt32LittleEndian(s[4..], 0);                         // vendorId 0 (Khronos), descriptorType 0 (basic)
        BinaryPrimitives.WriteUInt32LittleEndian(s[8..], 2u | ((uint)blockSize << 16)); // versionNumber 2, descriptorBlockSize
        s[12] = d.Model;
        s[13] = PrimariesBt709;
        s[14] = srgb ? TransferSrgb : TransferLinear;
        s[15] = 0;                                                                   // straight alpha
        s[16] = 3; s[17] = 3; s[18] = 0; s[19] = 0;                                  // texel block 4×4×1×1 (value − 1)
        s[20] = (byte)d.BlockBytes;                                                  // bytesPlane0
        for (int i = 0; i < d.Samples.Length; i++)
        {
            var (channel, offset, length, linearAlpha) = d.Samples[i];
            var o = s[(28 + 16 * i)..];
            BinaryPrimitives.WriteUInt16LittleEndian(o, (ushort)offset);
            o[2] = (byte)(length - 1);
            o[3] = (byte)(channel | (signed ? QualifierSigned : 0) | (linearAlpha && srgb ? QualifierLinear : 0));
            // samplePosition 0..3 stay 0
            BinaryPrimitives.WriteUInt32LittleEndian(o[8..], signed ? 0x80000000u : 0u);  // sampleLower
            BinaryPrimitives.WriteUInt32LittleEndian(o[12..], signed ? 0x7FFFFFFFu : 0xFFFFFFFFu); // sampleUpper
        }
        return dfd;
    }
}
