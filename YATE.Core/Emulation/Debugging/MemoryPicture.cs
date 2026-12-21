#nullable enable

namespace YATE.Core.Emulation.Debugging;

/// <summary>
/// Any memory drawn as the TVC would show it if it were video memory: pages that are not on the screen, or the graphics
/// of a program. A byte is eight dots wide in every graphics mode.
/// </summary>
public sealed class MemoryPicture
{
    public const int DotsPerByte = 8;
    public const int ScreenBytesPerLine = 64;
    public const int MaxBytesPerLine = 128;
    public const int MaxLines = 1024;

    private readonly MemoryView _view;
    private readonly int _firstOffset;
    private readonly byte[] _bytes;

    private MemoryPicture(MemoryView view, int firstOffset, int bytesPerLine, int lines, int mode)
    {
        _view = view;
        _firstOffset = firstOffset;
        _bytes = new byte[bytesPerLine * lines];
        BytesPerLine = bytesPerLine;
        Lines = lines;
        Mode = mode;
        Pixels = new int[_bytes.Length * DotsPerByte];
    }

    public int BytesPerLine { get; }
    public int Lines { get; }

    /// <summary>As in port 06h: 0 has 2 colours, 1 has 4 and 2 has 16.</summary>
    public int Mode { get; }

    /// <summary>Rows from the top, 0xAARRGGBB.</summary>
    public int[] Pixels { get; }

    public int Width => BytesPerLine * DotsPerByte;

    /// <param name="address">
    /// The upper left byte, an address of <paramref name="view"/>. After the end of the view its start follows.
    /// </param>
    /// <param name="lines">Fewer are drawn if the view would be repeated.</param>
    /// <param name="mode">Null takes the current one.</param>
    /// <param name="inGrey">Clear greys instead of the palette, which may belong to another picture. Not for 16 colours.</param>
    public static MemoryPicture Take(
        PortableTvcCore core, MemoryView view, ushort address, int bytesPerLine = ScreenBytesPerLine, int lines = MaxLines, int? mode = null,
        bool inGrey = false)
    {
        bytesPerLine = Math.Clamp(bytesPerLine, 1, MaxBytesPerLine);
        lines = Math.Clamp(lines, 1, Math.Min(MaxLines, (view.Length + bytesPerLine - 1) / bytesPerLine));
        int firstOffset = view.Contains(address) ? address - view.BaseAddress : 0;
        var picture = new MemoryPicture(view, firstOffset, bytesPerLine, lines, Math.Min(mode ?? core.Video.GraphicsModePort & 3, 2));
        for (int i = 0; i < picture._bytes.Length; i++)
        {
            picture._bytes[i] = view.Peek(picture.GetAddress(i));
        }

        core.Video.DrawBytes(picture._bytes, picture.Mode, inGrey, picture.Pixels);

        return picture;
    }

    /// <summary>The memory address of a byte of the picture, counted from the upper left.</summary>
    public ushort GetAddress(int index) => (ushort)(_view.BaseAddress + (_firstOffset + index) % _view.Length);

    public byte GetByte(int index) => _bytes[index];

    /// <summary>Whether both show the same, so the first need not be drawn again.</summary>
    public bool LooksLike(MemoryPicture other) => BytesPerLine == other.BytesPerLine && Pixels.AsSpan().SequenceEqual(other.Pixels);
}
