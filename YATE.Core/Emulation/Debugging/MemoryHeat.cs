#nullable enable

namespace YATE.Core.Emulation.Debugging;

public enum MemoryAccessKind : byte
{
    None,
    Execute,
    Read,
    Write
}

/// <summary>
/// The frame in which each byte of each bank was last executed, read and written. The bytes of an instruction count as
/// executed. A card's bank is kept as one, whatever page it shows. It costs 3 MB, and the machine runs instruction by
/// instruction while it is on.
/// </summary>
public sealed class MemoryHeat
{
    /// <summary>A byte cools down in this many frames.</summary>
    public const int FadeFrames = 50;

    private const int BankLength = 0x4000;
    private static readonly int s_bankCount = Enum.GetValues<TvcBank>().Length;

    // The frame + 1, so that 0 is never.
    private readonly uint[] _execute = new uint[s_bankCount * BankLength];
    private readonly uint[] _read = new uint[s_bankCount * BankLength];
    private readonly uint[] _write = new uint[s_bankCount * BankLength];

    public void Clear()
    {
        Array.Clear(_execute);
        Array.Clear(_read);
        Array.Clear(_write);
    }

    internal void Note(TvcAddress place, MemoryAccessKind kind, uint frame)
    {
        int index = Index(place);
        uint stamp = frame + 1;
        switch (kind)
        {
            case MemoryAccessKind.Execute:
                _execute[index] = stamp;
                break;
            case MemoryAccessKind.Read:
                _read[index] = stamp;
                break;
            case MemoryAccessKind.Write:
                _write[index] = stamp;
                break;
        }
    }

    /// <summary>The latest access to a byte and how many frames ago it was; in the same frame a write wins, then execution.</summary>
    public (MemoryAccessKind Kind, uint Age) Get(TvcAddress place, uint frame)
    {
        int index = Index(place);
        (MemoryAccessKind kind, uint stamp) = (MemoryAccessKind.None, 0u);
        if (_read[index] != 0)
        {
            (kind, stamp) = (MemoryAccessKind.Read, _read[index]);
        }

        if (_execute[index] != 0 && _execute[index] >= stamp)
        {
            (kind, stamp) = (MemoryAccessKind.Execute, _execute[index]);
        }

        if (_write[index] != 0 && _write[index] >= stamp)
        {
            (kind, stamp) = (MemoryAccessKind.Write, _write[index]);
        }

        return kind == MemoryAccessKind.None ? (kind, uint.MaxValue) : (kind, frame + 1 - Math.Min(stamp, frame + 1));
    }

    private static int Index(TvcAddress place) => (int)(place.Bank ?? TvcBank.Sys) * BankLength + (place.Address & (BankLength - 1));
}
