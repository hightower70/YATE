#nullable enable

namespace YATE.Core.Emulation.Debugging;

/// <summary>
/// What a <see cref="Profiler"/> has measured, added up for routines, lines or instructions. It is a picture of the moment
/// it was made. The total of a place is the time while it was active: its own, and that of the calls made from it.
/// </summary>
public sealed class ProfileReport
{
    /// <summary>The caller of the interrupt routines.</summary>
    public const string InterruptName = "(interrupt)";

    private const int NoGroup = -1;

    private sealed class Group(string name)
    {
        public string Name { get; } = name;
        public int First { get; set; } = int.MaxValue;
        public ulong FirstCount { get; set; }
        public ulong TStates { get; set; }
        public ulong Instructions { get; set; }
        public ulong TotalTStates { get; set; }
        public ulong Calls { get; set; }
        public ulong Returns { get; set; }
        public ulong ReturnedTStates { get; set; }
        public ulong Shortest { get; set; } = ulong.MaxValue;
        public ulong Longest { get; set; }
    }

    private readonly Func<TvcAddress, string?>? _getGroup;
    private readonly bool _isRoutine;
    private readonly ulong _allTStates;
    private readonly List<Group> _groups = new();
    private readonly Dictionary<string, int> _byName = new(StringComparer.Ordinal);
    private readonly Dictionary<int, int> _byAddress = new();
    private readonly Dictionary<(int Caller, int Target), (ulong Count, ulong TStates)> _calls = new();
    private readonly Dictionary<int, ulong> _counts = new();
    private readonly HashSet<int> _active = new();
    private readonly List<Profiler.Node> _innerCalls = new();
    private readonly HashSet<int> _entries = new();

    /// <param name="getGroup">The name of what an address belongs to; null leaves it alone.</param>
    /// <param name="isRoutine">The groups are routines, so a call belongs to the one it goes to; else only to the caller.</param>
    public ProfileReport(Profiler profiler, Func<TvcAddress, string?>? getGroup, bool isRoutine)
    {
        _getGroup = getGroup;
        _isRoutine = isRoutine;
        _allTStates = profiler.TotalTStates;
        foreach (Profiler.Node root in new[] { profiler.Root, profiler.Interrupts })
        {
            Sum(root);
            Visit(root);
        }

        // A call of a routine to itself is one if others call the same address; else it goes to a label inside of it
        foreach (Profiler.Node node in _innerCalls.Where(node => _entries.Contains(Profiler.GetKey(node.Target!.Value))))
        {
            AddCalls(_groups[GetGroup(node.Target!.Value)], node);
        }

        foreach ((int address, ulong count) in _counts)
        {
            Group group = _groups[_byAddress[address]];
            if (address < group.First)
            {
                group.First = address;
                group.FirstCount = count;
            }
        }
    }

    public IReadOnlyList<ProfileEntry> GetEntries(int maxCount, ProfileOrder order = ProfileOrder.Self) => _groups
        .Where(group => group.Instructions > 0)
        .OrderByDescending(group => order == ProfileOrder.Total ? group.TotalTStates : group.TStates)
        .ThenByDescending(group => group.TStates)
        .Take(maxCount)
        .Select(group => new ProfileEntry(group.Name, Profiler.GetLocation(group.First), group.TStates, group.Instructions, Percent(group.TStates))
        {
            TotalTStates = group.TotalTStates,
            TotalPercent = Percent(group.TotalTStates),
            Count = _isRoutine ? group.Calls : group.FirstCount,
            Calls = _isRoutine && group.Returns > 0
                ? new ProfileCallTimes(group.Shortest, group.ReturnedTStates / group.Returns, group.Longest)
                : null
        })
        .ToList();

    /// <summary>Who has called a routine, the slowest first.</summary>
    public IReadOnlyList<ProfileCall> GetCallers(string name) => GetCalls(name, isCaller: false);

    /// <summary>What a routine, or a line, has called.</summary>
    public IReadOnlyList<ProfileCall> GetCallees(string name) => GetCalls(name, isCaller: true);

    private List<ProfileCall> GetCalls(string name, bool isCaller)
    {
        if (!_byName.TryGetValue(name, out int group))
        {
            return [];
        }

        return _calls
            .Where(call => (isCaller ? call.Key.Caller : call.Key.Target) == group)
            .OrderByDescending(call => call.Value.TStates)
            .Select(call =>
            {
                int other = isCaller ? call.Key.Target : call.Key.Caller;

                return new ProfileCall(
                    other == NoGroup ? InterruptName : _groups[other].Name,
                    other == NoGroup || _groups[other].First == int.MaxValue ? null : Profiler.GetLocation(_groups[other].First),
                    call.Value.Count, call.Value.TStates, Percent(call.Value.TStates));
            })
            .ToList();
    }

    private double Percent(ulong tStates) => _allTStates == 0 ? 0 : 100.0 * tStates / _allTStates;

    /// <summary>The time of a node and all below it, which it also stores in each.</summary>
    internal static ulong Sum(Profiler.Node node)
    {
        ulong sum = 0;
        foreach ((ulong tStates, _) in node.Times.Values)
        {
            sum += tStates;
        }

        foreach (Profiler.Node child in node.Children)
        {
            sum += Sum(child);
        }

        return node.TotalTStates = sum;
    }

    /// <summary>Adds the times of a node to all groups that are active in it, each only once.</summary>
    private void Visit(Profiler.Node node)
    {
        foreach ((int address, (ulong tStates, ulong instructions)) in node.Times)
        {
            int index = GetGroup(address);
            Group group = _groups[index];
            group.TStates += tStates;
            group.Instructions += instructions;
            if (!_active.Contains(index))
            {
                group.TotalTStates += tStates;
            }

            _counts[address] = _counts.GetValueOrDefault(address) + instructions;
        }

        foreach (Profiler.Node child in node.Children)
        {
            int caller = child.Caller is { } from ? GetGroup(from) : NoGroup;
            int target = GetGroup(child.Target!.Value);
            bool isNew = !_active.Contains(target);
            (ulong count, ulong tStates) = _calls.GetValueOrDefault((caller, target));
            _calls[(caller, target)] = (count + child.Calls, tStates + (isNew ? child.TotalTStates : 0));
            if (caller == target)
            {
                _innerCalls.Add(child);
            }
            else
            {
                _entries.Add(Profiler.GetKey(child.Target.Value));
                AddCalls(_groups[target], child);
            }

            bool callerAdded = caller != NoGroup && Activate(caller, child);
            bool targetAdded = _isRoutine && Activate(target, child);
            Visit(child);
            if (callerAdded)
            {
                _active.Remove(caller);
            }

            if (targetAdded)
            {
                _active.Remove(target);
            }
        }
    }

    private bool Activate(int group, Profiler.Node call)
    {
        if (!_active.Add(group))
        {
            return false;
        }

        _groups[group].TotalTStates += call.TotalTStates;

        return true;
    }

    private static void AddCalls(Group group, Profiler.Node node)
    {
        group.Calls += node.Calls;
        group.Returns += node.Returns;
        group.ReturnedTStates += node.ReturnedTStates;
        group.Shortest = Math.Min(group.Shortest, node.Shortest);
        group.Longest = Math.Max(group.Longest, node.Longest);
    }

    private int GetGroup(TvcAddress location) => GetGroup(Profiler.GetKey(location));

    private int GetGroup(int address)
    {
        if (_byAddress.TryGetValue(address, out int index))
        {
            return index;
        }

        TvcAddress location = Profiler.GetLocation(address);
        string name = _getGroup?.Invoke(location) ?? location.ToString();
        if (!_byName.TryGetValue(name, out index))
        {
            index = _groups.Count;
            _groups.Add(new Group(name));
            _byName.Add(name, index);
        }

        _byAddress.Add(address, index);

        return index;
    }
}
