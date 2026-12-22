using YATE.AvaloniaExpansion;
using YATE.Core.Emulation;
using YATE.Core.Emulation.Files;

namespace YATE.Expansion.SDDual;

public enum SdCardMode
{
    Empty,
    ImageFile,
    Folder
}

/// <summary>What is in a socket.</summary>
public sealed record SdSocketSettings(SdCardMode Mode, string Path, bool IsProtected)
{
    public static readonly SdSocketSettings Empty = new(SdCardMode.Empty, string.Empty, false);
}

/// <summary>The contents of a memory card on the host.</summary>
internal interface ISdCardMedia : IDisposable
{
    long Size { get; }

    /// <summary>The host does not let us write.</summary>
    bool IsReadOnly { get; }

    /// <summary>What to tell the user, or nothing.</summary>
    string Problem { get; }

    /// <summary>Reads within a block.</summary>
    bool Read(long offset, Span<byte> data);

    /// <summary>Writes a whole block.</summary>
    bool Write(long offset, ReadOnlySpan<byte> data);

    /// <summary>Called a few times a second. True if the card has other contents now.</summary>
    bool Poll();
}

/// <summary>An image file, which is changed in place.</summary>
internal sealed class SdImageFile : ISdCardMedia
{
    private const long MinSize = 64 * 1024;

    private readonly Stream _stream;

    private SdImageFile(Stream stream, bool isReadOnly)
    {
        _stream = stream;
        IsReadOnly = isReadOnly;
        Size = stream.Length / SdCard.BlockSize * SdCard.BlockSize;
    }

    public long Size { get; }
    public bool IsReadOnly { get; }
    public string Problem => string.Empty;

    /// <returns>Null if the file cannot be read or is too small to be a card.</returns>
    public static SdImageFile? Open(string path, IExpansionFileSystem files) =>
        !files.FileExists(path) ? null : Open(path, files, FileAccess.ReadWrite) ?? Open(path, files, FileAccess.Read);

    private static SdImageFile? Open(string path, IExpansionFileSystem files, FileAccess access)
    {
        try
        {
            Stream stream = files.OpenFile(path, FileMode.Open, access, FileShare.Read);
            if (stream.Length >= MinSize)
            {
                return new SdImageFile(stream, isReadOnly: access == FileAccess.Read);
            }

            stream.Dispose();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }

        return null;
    }

    public bool Read(long offset, Span<byte> data)
    {
        try
        {
            _stream.Position = offset;
            _stream.ReadExactly(data);

            return true;
        }
        catch (IOException)
        {
            return false;
        }
    }

    public bool Write(long offset, ReadOnlySpan<byte> data)
    {
        try
        {
            _stream.Position = offset;
            _stream.Write(data);

            return true;
        }
        catch (IOException)
        {
            return false;
        }
    }

    public bool Poll()
    {
        try
        {
            _stream.Flush();
        }
        catch (IOException)
        {
            // it is tried again
        }

        return false;
    }

    public void Dispose() => _stream.Dispose();
}

/// <summary>A folder, which the TVC sees as a FAT16 card.</summary>
internal sealed class SdFolder(string folder, long minimumSize = 0) : ISdCardMedia
{
    private readonly VirtualFolderFat16Volume _volume = new(folder, minimumSize);

    public long Size => _volume.Size;
    public bool IsReadOnly => false;

    public string Problem => _volume.Error.Length > 0 ? _volume.Error
        : _volume.MissingFiles > 0 ? $"{_volume.MissingFiles} files do not fit" : string.Empty;

    public bool Read(long offset, Span<byte> data)
    {
        Span<byte> sector = stackalloc byte[SdCard.BlockSize];
        _volume.KeepQuiet();
        if (!_volume.ReadSector((int)(offset / SdCard.BlockSize), sector))
        {
            return false;
        }

        sector.Slice((int)(offset % SdCard.BlockSize), data.Length).CopyTo(data);

        return true;
    }

    public bool Write(long offset, ReadOnlySpan<byte> data)
    {
        _volume.WriteSector((int)(offset / SdCard.BlockSize), data);

        return true;
    }

    public bool Poll() => _volume.Poll();

    public void Dispose() => _volume.Dispose();
}

/// <summary>
/// A memory card as the TVC sees it. When the machine goes through its past, it gets the blocks it has read then, and
/// writes nothing. Going back does not undo what was written, as with a real card.
/// </summary>
internal sealed class RecordedSdMedia(ISdCardMedia media, bool isProtected) : IDisposable
{
    /// <summary>Set it while the cartridge is installed.</summary>
    public PortableTvcHostInput? HostInput { get; set; }

    public long Size { get; } = media.Size;
    public bool IsHighCapacity => Size > SdCard.MaxStandardSize;

    /// <summary>The user does not let the TVC write.</summary>
    public bool IsProtected { get; set; } = isProtected;

    public bool IsWritable => !media.IsReadOnly;
    public bool IsReadOnly => IsProtected || media.IsReadOnly;
    public string Problem => media.Problem;

    /// <returns>Null if the host cannot read it.</returns>
    public byte[]? Read(long offset, int length)
    {
        byte[] block = HostInput?.Read(Ask) ?? Ask();

        return block.Length == 0 ? null : block;

        byte[] Ask()
        {
            byte[] data = new byte[length];

            return media.Read(offset, data) ? data : [];
        }
    }

    public bool Write(long offset, byte[] block)
    {
        return (HostInput?.Read(Ask, 1) ?? Ask()) != 0;

        byte Ask() => (byte)(media.Write(offset, block) ? 1 : 0);
    }

    public bool Poll()
    {
        return (HostInput?.Read(Ask, 0) ?? Ask()) != 0;

        byte Ask() => (byte)(media.Poll() ? 1 : 0);
    }

    /// <summary>Copies the card as it is now, past the machine's recorded input.</summary>
    public void SaveImage(Stream target) => SdCardImage.Copy(media, target);

    public void Dispose() => media.Dispose();
}

/// <summary>Image files of whole cards.</summary>
internal static class SdCardImage
{
    /// <summary>A new card has one FAT16 partition, as large as FreeTVC's.</summary>
    public const long NewSize = 64L * 1024 * 1024;

    public static void Copy(ISdCardMedia media, Stream target)
    {
        target.SetLength(media.Size);
        byte[] block = new byte[SdCard.BlockSize];
        for (long offset = 0; offset < media.Size; offset += block.Length)
        {
            if (!media.Read(offset, block))
            {
                throw new IOException(media.Problem.Length > 0 ? media.Problem : "The card cannot be read.");
            }

            if (block.AsSpan().ContainsAnyExcept((byte)0))
            {
                target.Position = offset;
                target.Write(block);
            }
        }
    }

    public static void CreateEmpty(Stream target)
    {
        DirectoryInfo folder = Directory.CreateTempSubdirectory("yate-sd-");
        try
        {
            using var media = new SdFolder(folder.FullName, NewSize);
            Copy(media, target);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }
}
