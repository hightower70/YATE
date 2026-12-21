using System.IO;
using YATE.AvaloniaExpansion;

namespace YATE.Expansion.TVC256k;

/// <summary>
/// An open file of a drive that is in memory. A file that is being written gets into the drive when it is closed.
/// </summary>
internal sealed class Tvc256kMemoryStream : MemoryStream
{
    private bool _isClosed;

    /// <summary>Opens a file for reading.</summary>
    public Tvc256kMemoryStream(byte[] content)
        : base(content, writable: false)
    {
    }

    /// <summary>Creates a file.</summary>
    /// <param name="drive">Null if the disk image it belongs to is not mounted any more.</param>
    public Tvc256kMemoryStream(IExpansionFileSystem? drive, string path)
    {
        Drive = drive;
        FilePath = path;
    }

    public IExpansionFileSystem? Drive { get; }
    public string FilePath { get; } = "";

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_isClosed)
        {
            _isClosed = true;
            Drive?.WriteAllBytes(FilePath, ToArray());
        }

        base.Dispose(disposing);
    }
}
