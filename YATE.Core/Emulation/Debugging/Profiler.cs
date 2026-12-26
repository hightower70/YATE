#nullable enable

namespace YATE.Core.Emulation.Debugging;

/// <summary>What the places in a profile are sorted by.</summary>
public enum ProfileOrder
{
    /// <summary>The time spent in the place itself.</summary>
    Self,

    /// <summary>The time with everything it has called.</summary>
    Total
}

/// <summary>The time spent in one routine, line or instruction.</summary>
/// <param name="Name">The symbol, the line or the address.</param>
/// <param name="Location">Its first instruction that was executed.</param>
/// <param name="TStates">Its own time, without what it has called.</param>
/// <param name="Percent">Its own time, of the whole measured time.</param>
public sealed record ProfileEntry(string Name, TvcAddress Location, ulong TStates, ulong Instructions, double Percent)
{
    /// <summary>The time with everything it has called, but without interrupts. A routine that calls itself counts once.</summary>
    public ulong TotalTStates { get; init; }

    public double TotalPercent { get; init; }

    /// <summary>How often it began: the calls of a routine, or how often the first instruction of a line was executed.</summary>
    public ulong Count { get; init; }

    /// <summary>The time of the calls that have returned, with what they called; null if none has.</summary>
    public ProfileCallTimes? Calls { get; init; }
}

/// <summary>T-states from the first instruction of a routine to its return, without the interrupts in between.</summary>
public sealed record ProfileCallTimes(ulong Shortest, ulong Average, ulong Longest);

/// <summary>The calls between a routine and another one.</summary>
/// <param name="Name">The other routine, or <see cref="ProfileReport.InterruptName"/>.</param>
/// <param name="TStates">The time of these calls, with everything they called.</param>
public sealed record ProfileCall(string Name, TvcAddress? Location, ulong Count, ulong TStates, double Percent);

/// <summary>One instruction for the profiler. The stacks are those before the interrupt that may have followed it.</summary>
/// <param name="Start">The clock before it.</param>
/// <param name="AfterCall">The address behind it, if it is a call.</param>
/// <param name="Returns">It is a return, or a jump through a register, which can be one.</param>
/// <param name="Next">The address it went to.</param>
/// <param name="Interrupt">The first instruction of the interrupt routine, if an interrupt followed.</param>
internal readonly record struct ProfiledInstruction(
    TvcAddress Location, ushort Address, ulong Start, ulong TStates, ushort StackBefore, ushort StackAfter,
    ushort? AfterCall, bool Returns, bool Waits, ushort Next, TvcAddress Target, TvcAddress? Interrupt);

/// <summary>
/// Counts how long the CPU spends at every address, and in every call. The time includes the waits for the video memory, if
/// they are switched on, and an interrupt's acceptance counts for the instruction before it.
/// <para>
/// The Z80 has no list of its calls, so the profiler keeps one: a call begins with CALL or RST, and ends with a return that
/// leaves the stack where it was before the call or above. That holds for the ROM's calls, which skip the data behind them.
/// The time belongs to the way that led to an instruction (<see cref="Node"/>), so <see cref="ProfileReport"/> can add it up
/// for any routine or line and whatever that has called.
/// </para>
/// </summary>
public sealed class Profiler
{
    /// <summary>A way through the calls: who called whom from where. All calls that came the same way share it.</summary>
    internal sealed class Node
    {
        private Dictionary<(int Caller, int Target), Node>? _children;

        public Node(TvcAddress? caller, TvcAddress? target)
        {
            Caller = caller;
            Target = target;
        }

        /// <summary>The call instruction; null for an interrupt.</summary>
        public TvcAddress? Caller { get; }

        public TvcAddress? Target { get; }
        public Dictionary<int, (ulong TStates, ulong Instructions)> Times { get; } = new();
        public IEnumerable<Node> Children => _children is null ? [] : _children.Values;
        public ulong Calls { get; set; }
        public ulong Returns { get; private set; }
        public ulong ReturnedTStates { get; private set; }
        public ulong Shortest { get; private set; } = ulong.MaxValue;
        public ulong Longest { get; private set; }

        /// <summary>The time of the node and all below it, set by <see cref="ProfileReport"/>.</summary>
        public ulong TotalTStates { get; set; }

        public Node? FindChild(int caller, int target) => _children?.GetValueOrDefault((caller, target));

        public Node AddChild(int caller, int target, TvcAddress? callerAddress, TvcAddress targetAddress)
        {
            var child = new Node(callerAddress, targetAddress);
            (_children ??= new())[(caller, target)] = child;

            return child;
        }

        public void AddReturn(ulong tStates)
        {
            Returns++;
            ReturnedTStates += tStates;
            Shortest = Math.Min(Shortest, tStates);
            Longest = Math.Max(Longest, tStates);
        }
    }

    /// <param name="Stack">The stack before the call.</param>
    /// <param name="Return">Where the call returns to, if the routine does not change that.</param>
    private readonly record struct Frame(Node Node, ushort Stack, ushort Return, ulong Start, ulong InterruptTime, bool IsInterrupt);

    private const int BankCount = (int)TvcBank.Card0 + 4;
    private const int NoCaller = -1;
    private const int MaxDepth = 500;

    private readonly ulong[]?[] _tStates = new ulong[BankCount][];
    private readonly List<Frame> _frames = new();
    private ulong _now;
    private ulong _interruptTime; // of the interrupts that have finished

    public ulong TotalTStates { get; private set; }
    public ulong TotalInstructions { get; private set; }

    /// <summary>The time in HALT, when the program waited for an interrupt.</summary>
    public ulong WaitingTStates { get; private set; }

    /// <summary>
    /// There were more ways through the calls than the profiler keeps, so calls made deeper count for their callers. The
    /// times of the routines themselves are still right.
    /// </summary>
    public bool IsCallTreeFull => WayCount >= MaxWays;

    /// <summary>How many ways through the calls there were.</summary>
    public int WayCount { get; private set; }

    /// <summary>How many ways through the calls are kept.</summary>
    public int MaxWays { get; set; } = 20_000;

    /// <summary>The code that was running when the measuring began, and all it has called.</summary>
    internal Node Root { get; private set; } = new(null, null);

    /// <summary>The interrupt routines. They are no part of the code they have interrupted.</summary>
    internal Node Interrupts { get; private set; } = new(null, null);

    public void Clear()
    {
        Array.Clear(_tStates);
        TotalTStates = 0;
        TotalInstructions = 0;
        WaitingTStates = 0;
        Root = new Node(null, null);
        Interrupts = new Node(null, null);
        WayCount = 0;
        ForgetCalls();
    }

    internal static int GetKey(TvcAddress location) => (int)location.Bank!.Value << 14 | location.Address & (PortableTvcMemory.PageLength - 1);

    internal static TvcAddress GetLocation(int key) => new((ushort)(key & (PortableTvcMemory.PageLength - 1)), (TvcBank)(key >> 14));

    internal void Add(in ProfiledInstruction instruction)
    {
        if (instruction.Start != _now)
        {
            ForgetCalls(); // the machine ran without the profiler, went back or was reset
        }

        _now = instruction.Start + instruction.TStates;
        int key = GetKey(instruction.Location);
        AddTime(key, instruction.TStates);
        if (instruction.Waits)
        {
            WaitingTStates += instruction.TStates;
        }

        if (instruction.AfterCall is { } afterCall && instruction.StackAfter == (ushort)(instruction.StackBefore - 2))
        {
            Call(key, instruction.Location, instruction.Target, instruction.StackBefore, afterCall);
        }
        else if (instruction.Returns && !(instruction.StackAfter == instruction.StackBefore && instruction.Next == (ushort)(instruction.Address + 1)))
        {
            Return(instruction.StackAfter, instruction.Next);
        }

        if (instruction.Interrupt is { } handler)
        {
            Push(Interrupts, NoCaller, null, handler, instruction.StackAfter, instruction.Next, isInterrupt: true);
        }
    }

    /// <summary>The time spent at one address, whichever page of a cartridge or card was there.</summary>
    public ulong GetTStates(TvcAddress location) =>
        location.Bank is { } bank ? _tStates[(int)bank]?[location.Address & (PortableTvcMemory.PageLength - 1)] ?? 0 : 0;

    /// <summary>The slowest instructions, or groups of them, first.</summary>
    /// <param name="getGroup">The name of what an address belongs to; null leaves it alone.</param>
    public IReadOnlyList<ProfileEntry> GetEntries(int maxCount, Func<TvcAddress, string?>? getGroup = null, ProfileOrder order = ProfileOrder.Self) =>
        new ProfileReport(this, getGroup, isRoutine: getGroup is not null).GetEntries(maxCount, order);

    /// <summary>The time in the interrupt routines and all they have called.</summary>
    public ulong GetInterruptTStates() => ProfileReport.Sum(Interrupts);

    private Node Current => _frames.Count == 0 ? Root : _frames[^1].Node;

    private void AddTime(int key, ulong tStates)
    {
        ref ulong[]? times = ref _tStates[key >> 14];
        times ??= new ulong[PortableTvcMemory.PageLength];
        times[key & (PortableTvcMemory.PageLength - 1)] += tStates;
        ref (ulong TStates, ulong Instructions) time =
            ref System.Runtime.InteropServices.CollectionsMarshal.GetValueRefOrAddDefault(Current.Times, key, out _);
        time.TStates += tStates;
        time.Instructions++;
        TotalTStates += tStates;
        TotalInstructions++;
    }

    private void Call(int key, TvcAddress caller, TvcAddress target, ushort stack, ushort afterCall)
    {
        // A program that sets the stack back and starts again, rather than returning, comes to the same call at the same place
        for (int i = _frames.Count - 1; i >= 0 && !_frames[i].IsInterrupt && _frames[i].Stack <= stack; i--)
        {
            if (_frames[i].Stack == stack && _frames[i].Return == afterCall && _frames[i].Node.Caller == caller)
            {
                _frames.RemoveRange(i, _frames.Count - i);
                break;
            }
        }

        Push(Current, key, caller, target, stack, afterCall, isInterrupt: false);
    }

    private void Push(Node parent, int callerKey, TvcAddress? caller, TvcAddress target, ushort stack, ushort returnAddress, bool isInterrupt)
    {
        if (_frames.Count == MaxDepth)
        {
            _frames.RemoveAt(0);
        }

        int targetKey = GetKey(target);
        Node? node = parent.FindChild(callerKey, targetKey);
        if (node is null)
        {
            if (IsCallTreeFull)
            {
                node = parent;
            }
            else
            {
                node = parent.AddChild(callerKey, targetKey, caller, target);
                WayCount++;
            }
        }

        if (!ReferenceEquals(node, parent))
        {
            node.Calls++;
        }

        _frames.Add(new Frame(node, stack, returnAddress, _now, _interruptTime, isInterrupt));
    }

    private void Return(ushort stack, ushort address)
    {
        if (_frames.Count == 0 || _frames[^1].Stack > stack)
        {
            return; // a jump, made with a pushed address
        }

        // Usually the newest call. A routine can also take return addresses off the stack, to return for its caller; or to use
        // them, while it calls others from the stack as it was before its own call.
        int last = _frames.Count - 1;
        int found = last;
        while (found >= 0 && _frames[found].Stack <= stack && _frames[found].Return != address)
        {
            found--;
        }

        if (found < 0 || _frames[found].Stack > stack)
        {
            found = last;
            while (found > 0 && _frames[found - 1].Stack < stack && _frames[found].Stack < stack)
            {
                found--;
            }
        }

        for (int i = last; i >= found; i--)
        {
            End(_frames[i], i == found);
        }

        _frames.RemoveRange(found, last - found + 1);
    }

    /// <param name="returned">False if a routine below has returned for it.</param>
    private void End(Frame frame, bool returned)
    {
        ulong elapsed = _now - frame.Start;
        ulong own = elapsed - (_interruptTime - frame.InterruptTime);
        if (returned)
        {
            frame.Node.AddReturn(own);
        }

        if (frame.IsInterrupt)
        {
            _interruptTime += own; // those that came in between are in it already
        }
    }

    private void ForgetCalls()
    {
        _frames.Clear();
        _interruptTime = 0;
    }
}
