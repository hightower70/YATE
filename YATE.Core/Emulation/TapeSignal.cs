#nullable enable

using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace YATE.Core.Emulation;

/// <summary>
/// What is on a tape: how long the signal stays low, then high, then low again, in T-states. It begins low.
/// </summary>
public sealed class TapeSignal
{
    private readonly uint[] _runs;

    public TapeSignal(string name, IEnumerable<uint> runs)
    {
        Name = name;
        _runs = runs.ToArray();
        foreach (uint run in _runs)
        {
            Length += run;
        }

        Fingerprint = BitConverter.ToUInt64(SHA256.HashData(MemoryMarshal.AsBytes<uint>(_runs)));
    }

    public string Name { get; }
    public IReadOnlyList<uint> Runs => _runs;

    /// <summary>In T-states.</summary>
    public ulong Length { get; }
    public TimeSpan Duration => TimeSpan.FromSeconds((double)Length / PortableTvcCore.CpuClock);

    /// <summary>Tells one tape from another.</summary>
    internal ulong Fingerprint { get; }

    internal uint this[int run] => _runs[run];
    internal int RunCount => _runs.Length;
}
