#nullable enable

namespace YATE.Core.Emulation.Debugging;

/// <summary>The time spent in one routine, line or instruction.</summary>
/// <param name="Name">The symbol or the address.</param>
/// <param name="Location">Its first instruction that was executed.</param>
/// <param name="Percent">Of the whole measured time.</param>
public sealed record ProfileEntry(string Name, TvcAddress Location, ulong TStates, ulong Instructions, double Percent);

/// <summary>
/// Counts how long the CPU spends at every address. The time includes the waits for the video memory, if they are switched
/// on, and an interrupt's acceptance counts for the instruction before it.
/// </summary>
public sealed class Profiler
{
    private const int BankCount = (int)TvcBank.Card0 + 4;

    private readonly ulong[]?[] _tStates = new ulong[BankCount][];
    private readonly uint[]?[] _instructions = new uint[BankCount][];

    public ulong TotalTStates { get; private set; }
    public ulong TotalInstructions { get; private set; }

    public void Clear()
    {
        Array.Clear(_tStates);
        Array.Clear(_instructions);
        TotalTStates = 0;
        TotalInstructions = 0;
    }

    internal void Add(TvcAddress location, ulong tStates)
    {
        int bank = (int)location.Bank!.Value;
        ulong[] times = _tStates[bank] ??= new ulong[PortableTvcMemory.PageLength];
        uint[] counts = _instructions[bank] ??= new uint[PortableTvcMemory.PageLength];
        times[location.Address] += tStates;
        counts[location.Address]++;
        TotalTStates += tStates;
        TotalInstructions++;
    }

    /// <summary>The time spent at one address, whichever page of a cartridge or card was there.</summary>
    public ulong GetTStates(TvcAddress location) =>
        location.Bank is { } bank ? _tStates[(int)bank]?[location.Address & (PortableTvcMemory.PageLength - 1)] ?? 0 : 0;

    /// <summary>The slowest instructions, or groups of them, first.</summary>
    /// <param name="getGroup">The name of what an address belongs to; null leaves it alone.</param>
    public IReadOnlyList<ProfileEntry> GetEntries(int maxCount, Func<TvcAddress, string?>? getGroup = null)
    {
        var groups = new Dictionary<string, (TvcAddress First, ulong TStates, ulong Instructions)>();
        for (int bank = 0; bank < BankCount; bank++)
        {
            if (_tStates[bank] is not { } times)
            {
                continue;
            }

            for (int address = 0; address < times.Length; address++)
            {
                uint count = _instructions[bank]![address];
                if (count == 0)
                {
                    continue;
                }

                var location = new TvcAddress((ushort)address, (TvcBank)bank);
                string name = getGroup?.Invoke(location) ?? location.ToString();
                groups.TryGetValue(name, out var group);
                groups[name] = (group.Instructions == 0 ? location : group.First, group.TStates + times[address], group.Instructions + count);
            }
        }

        return groups
            .OrderByDescending(group => group.Value.TStates)
            .Take(maxCount)
            .Select(group => new ProfileEntry(
                group.Key, group.Value.First, group.Value.TStates, group.Value.Instructions, 100.0 * group.Value.TStates / TotalTStates))
            .ToList();
    }
}
