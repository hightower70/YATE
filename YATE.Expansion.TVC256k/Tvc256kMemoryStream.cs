using System.IO;
using YATE.AvaloniaExpansion;

namespace YATE.Expansion.TVC256k;

/// <summary>
/// An open file of a drive that is in memory. A file that is being written gets into the drive when it is closed or flushed.
/// </summary>
internal sealed class Tvc256kMemoryStream : MemoryStream
{
    private readonly IExpansionFileSystem? _drive;
    private bool _isClosed;

    /// <summary>Opens a file for reading.</summary>
    public Tvc256kMemoryStream(byte[] content)
        : base(content, writable: false)
    {
    }

    /// <summary>Opens a file for writing.</summary>
    /// <param name="content">What it contains now.</param>
    public Tvc256kMemoryStream(IExpansionFileSystem drive, string path, ReadOnlySpan<byte> content)
    {
        _drive = drive;
        FilePath = path;
        Write(content);
        Position = 0;
    }

    public string FilePath { get; } = "";

    public override void Flush() => _drive?.WriteAllBytes(FilePath, ToArray());

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_isClosed)
        {
            _isClosed = true;
            Flush();
        }

        base.Dispose(disposing);
    }
}
