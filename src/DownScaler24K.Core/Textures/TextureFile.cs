namespace DownScaler24K.Core.Textures;

/// <summary>Entry point: reads texture headers and writes reduced copies by taking existing mip levels (lossless).</summary>
public static class TextureFile
{
    /// <summary>File extensions that can hold MSFS textures. The real container is always detected from the content.</summary>
    public static bool IsTextureFileName(string path) =>
        path.EndsWith(".dds", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".ktx2", StringComparison.OrdinalIgnoreCase);

    public static TextureInfo ReadInfo(string path)
    {
        using var stream = OpenRead(path);
        return ReadInfo(path, stream);
    }

    public static TextureInfo ReadInfo(string path, Stream stream)
    {
        Span<byte> magic = stackalloc byte[12];
        stream.Position = 0;
        int n = stream.ReadAtLeast(magic, magic.Length, throwOnEndOfStream: false);
        if (n >= 4 && DdsFile.HasMagic(magic)) return DdsFile.Read(path, stream);
        if (n >= 12 && Ktx2File.HasMagic(magic)) return Ktx2File.Read(path, stream);
        if (stream.Length == 0) throw new TextureFormatException("Leere Datei (0 Byte) – bleibt unverändert.");
        throw new TextureFormatException("Weder DDS noch KTX2.");
    }

    /// <summary>
    /// Writes <paramref name="destinationPath"/> with mip levels <paramref name="firstLevel"/>..end of the source,
    /// in the same container and format. The file is written to a temporary name and only renamed once it is
    /// complete and verified byte for byte, so an aborted run never leaves a half-written texture.
    /// </summary>
    public static TextureInfo WriteFromLevel(TextureInfo info, int firstLevel, string destinationPath, CancellationToken cancel = default)
    {
        if (!info.IsSupported) throw new InvalidOperationException(info.UnsupportedReason);
        string tempPath = destinationPath + ".d24k.tmp";
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(destinationPath))!);
        try
        {
            using (var source = OpenRead(info.Path))
            using (var dest = new FileStream(tempPath, FileMode.Create, FileAccess.ReadWrite, FileShare.None, 1 << 16))
            {
                cancel.ThrowIfCancellationRequested();
                if (info.Container == TextureContainer.Dds)
                    DdsFile.WriteFromLevel(info, source, firstLevel, dest);
                else
                    Ktx2File.WriteFromLevel(info, source, firstLevel, dest);
                dest.Flush(flushToDisk: true);
                cancel.ThrowIfCancellationRequested();

                var result = ReadInfo(destinationPath, dest);
                VerifyLevels(info, source, firstLevel, result, dest);
            }
            File.Move(tempPath, destinationPath, overwrite: true);
            return ReadInfo(destinationPath);
        }
        catch
        {
            TryDelete(tempPath);
            throw;
        }
    }

    /// <summary>Throws when <paramref name="result"/> is not an exact copy of source levels firstLevel..end.</summary>
    public static void VerifyLevels(TextureInfo source, Stream sourceStream, int firstLevel, TextureInfo result, Stream resultStream)
    {
        int expectedCount = source.MipCount - firstLevel;
        var first = source.Levels[firstLevel];
        if (result.Container != source.Container || result.Format != source.Format || result.IsSrgb != source.IsSrgb)
            throw new TextureVerificationException("Format der neuen Datei weicht vom Original ab.");
        if (result.Width != first.Width || result.Height != first.Height)
            throw new TextureVerificationException($"Neue Datei hat {result.Width}×{result.Height} statt {first.Width}×{first.Height}.");
        if (result.MipCount != expectedCount)
            throw new TextureVerificationException($"Neue Datei hat {result.MipCount} statt {expectedCount} Mip-Stufen.");
        for (int i = 0; i < expectedCount; i++)
        {
            var a = source.Levels[firstLevel + i];
            var b = result.Levels[i];
            if (a.Length != b.Length || a.UnpackedLength != b.UnpackedLength || !StreamCopy.RangesEqual(sourceStream, a.Offset, resultStream, b.Offset, a.Length))
                throw new TextureVerificationException($"Mip-Stufe {i} ist nicht identisch mit dem Original.");
        }
    }

    private static FileStream OpenRead(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.SequentialScan);

    private static void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}

/// <summary>Raised when a written texture does not match its source.</summary>
public sealed class TextureVerificationException(string message) : Exception(message);

/// <summary>Work on one texture was stopped because it hung or took far too long.</summary>
public sealed class TextureTimeoutException(string path, string reason)
    : Exception($"Zeitüberschreitung – {reason}, abgebrochen bei {path}")
{
    public string Path { get; } = path;
}
