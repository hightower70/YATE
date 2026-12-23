#nullable enable

using System.Globalization;

namespace YATE.Core.Emulation.Debugging;

/// <summary>An IN or OUT of the program.</summary>
/// <param name="TStates">When the byte was on the bus; for repeats the first time.</param>
/// <param name="PC">The instruction, and in <paramref name="Location"/> with its bank.</param>
/// <param name="Address">The high byte is what B or A happened to hold.</param>
/// <param name="VideoRegister">The register of the 6845 that was selected.</param>
/// <param name="Line">As <see cref="PortableTvcVideo.RasterLine"/>.</param>
/// <param name="Character">Of the raster line, 0 to 99; the picture starts at 0.</param>
/// <param name="Count">The same instruction did the same again, with no other port in between.</param>
public readonly record struct PortAccess(
    ulong TStates, TvcAddress Location, ushort PC, bool IsWrite, ushort Address, byte Value, byte VideoRegister, int Line, int Character, int Count = 1)
{
    public byte Port => (byte)Address;

    /// <summary>What the port is for, in a few words.</summary>
    public string Description => TvcPortNames.Describe(this);
}

/// <summary>The newest accesses to the ports.</summary>
public sealed class PortLog
{
    public const int Capacity = 100_000;

    private PortAccess[] _accesses = [];
    private long _count;
    private long _first;
    private ulong? _backAt;

    /// <summary>The number of entries that are kept.</summary>
    public int Count => (int)(_count - _first);

    /// <summary>Changes with every new access.</summary>
    public long Version { get; private set; }

    public void Clear()
    {
        _first = _count = 0;
        _backAt = null;
        Version++;
    }

    /// <summary>The newest entries that match, oldest first.</summary>
    public IReadOnlyList<PortAccess> GetNewest(int maxCount, PortFilter? filter = null)
    {
        var found = new List<PortAccess>();
        for (long i = _count - 1; i >= _first && found.Count < maxCount; i--)
        {
            PortAccess access = _accesses[i % Capacity];
            if (filter is null || filter.Matches(access))
            {
                found.Add(access);
            }
        }

        found.Reverse();

        return found;
    }

    internal void Add(PortAccess access)
    {
        if (_accesses.Length == 0)
        {
            _accesses = new PortAccess[Capacity];
        }

        ForgetFuture();
        Version++;
        if (_count > _first)
        {
            ref PortAccess last = ref _accesses[(_count - 1) % Capacity];
            if (last.PC == access.PC && last.Address == access.Address && last.IsWrite == access.IsWrite && last.Value == access.Value &&
                last.Location == access.Location && last.VideoRegister == access.VideoRegister)
            {
                last = last with { Count = last.Count + 1 };
                return;
            }
        }

        _accesses[_count++ % Capacity] = access;
        _first = Math.Max(_first, _count - Capacity);
    }

    /// <summary>The machine went back in time. What came later stays in the log until the machine runs on from there.</summary>
    internal void GoTo(ulong tStates) => _backAt = tStates;

    private void ForgetFuture()
    {
        while (_backAt is { } now && _count > _first && _accesses[(_count - 1) % Capacity].TStates >= now)
        {
            _count--;
        }

        _backAt = null;
    }
}

/// <summary>Chooses accesses: <c>60-63 70</c> means these ports, <c>!58</c> all but this one, and nothing means all.</summary>
public sealed class PortFilter
{
    private readonly bool[] _ports = new bool[PortableTvcPorts.PortCount];
    private readonly bool? _isWrite;

    /// <param name="ports">Hexadecimal numbers and ranges. A port that answers at several numbers is meant with all of them.</param>
    /// <param name="isWrite">Null for reads and writes.</param>
    /// <exception cref="FormatException">The text has a mistake.</exception>
    public PortFilter(string? ports = null, bool? isWrite = null)
    {
        _isWrite = isWrite;
        string[] parts = (ports ?? string.Empty).Split([' ', ',', ';'], StringSplitOptions.RemoveEmptyEntries);
        Array.Fill(_ports, Array.TrueForAll(parts, part => part[0] == '!'));
        foreach (string part in parts.OrderBy(part => part[0] == '!'))
        {
            bool isExcluded = part[0] == '!';
            string[] ends = part.TrimStart('!').Split('-');
            int first = ParsePort(ends[0], part);
            int last = ends.Length switch
            {
                1 => first,
                2 => ParsePort(ends[1], part),
                _ => -1
            };
            if (last < first)
            {
                throw new FormatException($"'{part}' is not a range of ports.");
            }

            for (int port = first; port <= last; port++)
            {
                _ports[PortableTvcPorts.Decode((ushort)port)] = !isExcluded;
            }
        }
    }

    public bool Matches(PortAccess access) =>
        (_isWrite is null || _isWrite == access.IsWrite) && _ports[PortableTvcPorts.Decode(access.Address)];

    private static int ParsePort(string text, string part) =>
        byte.TryParse(text.TrimEnd('h', 'H'), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out byte port)
            ? port
            : throw new FormatException($"'{part}' is not a port, such as 60 or 60-63.");
}

/// <summary>An interrupt the CPU took.</summary>
/// <param name="TStates">When its handler started.</param>
/// <param name="ReturnAddress">Where the program goes on after it.</param>
/// <param name="Line">As <see cref="PortableTvcVideo.RasterLine"/>.</param>
/// <param name="Character">Of the raster line, 0 to 99.</param>
/// <param name="Sources">What requested it; more than one if they waited together.</param>
public readonly record struct InterruptEntry(ulong TStates, ushort ReturnAddress, int Line, int Character, TvcInterruptSources Sources)
{
    /// <summary>For example "cursor" or "sound and card in slot 1".</summary>
    public string SourceText
    {
        get
        {
            var names = new List<string>();
            if (Sources.HasFlag(TvcInterruptSources.Cursor))
            {
                names.Add("cursor");
            }

            if (Sources.HasFlag(TvcInterruptSources.Sound))
            {
                names.Add("sound");
            }

            for (int slot = 0, bits = (int)Sources / (int)TvcInterruptSources.Slot0; bits != 0; slot++, bits >>= 1)
            {
                if ((bits & 1) != 0)
                {
                    names.Add($"card in slot {slot}");
                }
            }

            return string.Join(" and ", names);
        }
    }
}

/// <summary>The newest interrupts, noted while the ports are logged.</summary>
public sealed class InterruptLog
{
    public const int Capacity = 4096;

    private readonly InterruptEntry[] _entries = new InterruptEntry[Capacity];
    private long _count;

    public void Clear() => _count = 0;

    /// <summary>Those from a time on, oldest first.</summary>
    public IReadOnlyList<InterruptEntry> GetSince(ulong tStates)
    {
        var found = new List<InterruptEntry>();
        for (long i = _count - 1; i >= Math.Max(0, _count - Capacity) && _entries[i % Capacity].TStates >= tStates; i--)
        {
            found.Add(_entries[i % Capacity]);
        }

        found.Reverse();

        return found;
    }

    internal void Add(InterruptEntry entry)
    {
        // After going back in time the later ones are not true any more.
        while (_count > Math.Max(0, _count - Capacity) && _count > 0 && _entries[(_count - 1) % Capacity].TStates >= entry.TStates)
        {
            _count--;
        }

        _entries[_count++ % Capacity] = entry;
    }
}
