#nullable enable

using YATE.Core.Emulation.States;
using YATE.Emulator.Z80CPU;
using Watch = YATE.Core.Emulation.Debugging.AccessMonitor.Watch;

namespace YATE.Core.Emulation.Debugging;

/// <summary>
/// Breakpoints, stepping, trace and names for one machine. It moves the machine only through
/// <see cref="PortableTvcCore"/>'s own step, so a debugged program behaves exactly as a running one.
/// </summary>
public sealed class TvcDebugger
{
    /// <summary>A step from one source line to another, made of steps of single instructions.</summary>
    private sealed record LineStep(StepKind Kind, Func<ushort, object?> GetLine, object From);

    private enum GoalKind
    {
        None,

        /// <summary>PC is at <see cref="_goalAddress"/>.</summary>
        Address,

        /// <summary>A return leaves the stack at <see cref="_goalStack"/> or above.</summary>
        Return,

        /// <summary>A repeating instruction at <see cref="_goalAddress"/> has moved on.</summary>
        Leave
    }

    private const int LogCapacity = 1000;
    private const int MaxRasterLine = 319;
    private const byte HaltOpcode = 0x76;

    private readonly PortableTvcCore _core;
    private readonly AccessMonitor _monitor;
    private readonly DebugContext _context;
    private readonly List<Breakpoint> _breakpoints = new();
    private readonly Queue<string> _log = new();
    private TraceEntry[] _trace = [];
    private long _traceCount;
    private int _nextId = 1;
    private bool _breaksOnInterrupt;
    private bool _breaksOnLine;
    private int _lastLine;
    private ushort _instructionAddress;
    private GoalKind _goal;
    private TvcAddress _goalAddress;
    private int _goalStack;

    // Calls and interrupts since the goal was set whose return would look like the one waited for, because the routine has
    // taken its return address off the stack: the stack before each. The newest is last.
    private readonly List<int> _innerCalls = new();
    private ushort? _goalReturn;
    private StepKind? _nextStep;
    private ushort _stepStack;
    private LineStep? _lineStep;
    private bool _isReplaying;

    public TvcDebugger(PortableTvcCore core)
    {
        _core = core;
        _monitor = new AccessMonitor(core.Cpu);
        _context = new DebugContext(core);
        Disassembler = new TvcDisassembler(core.Memory, Symbols);
    }

    public SymbolTable Symbols { get; } = new();
    public TvcDisassembler Disassembler { get; }
    public IReadOnlyList<Breakpoint> Breakpoints => _breakpoints;

    /// <summary>The newest messages of the log-only breakpoints.</summary>
    public IReadOnlyCollection<string> Log => _log;

    /// <summary>When false there is nothing to watch, and the machine can run without the debugger at full speed.</summary>
    public bool IsActive => Heat is not null || IsProfiling || IsLoggingPorts || _trace.Length > 0 || _goal != GoalKind.None || _nextStep is not null || _breakpoints.Exists(b => b.Enabled);

    /// <summary>Where the time goes. It keeps its numbers when <see cref="IsProfiling"/> is switched off.</summary>
    public Profiler Profiler { get; } = new();

    /// <summary>The time of the lines of a BASIC program, measured together with <see cref="Profiler"/>.</summary>
    public BasicProfiler BasicProfiler { get; } = new();

    /// <summary>Forgets what the profilers have measured; they go on if they are switched on.</summary>
    public void ClearProfile()
    {
        Profiler.Clear();
        BasicProfiler.Clear();
    }

    /// <summary>Count the time of every instruction in <see cref="Profiler"/>. Going back does not count.</summary>
    public bool IsProfiling { get; set; }

    /// <summary>The accesses to the ports. It keeps them when <see cref="IsLoggingPorts"/> is switched off.</summary>
    public PortLog PortLog { get; } = new();

    /// <summary>The interrupts taken, noted while <see cref="IsLoggingPorts"/>.</summary>
    public InterruptLog InterruptLog { get; } = new();

    /// <summary>Note every IN and OUT in <see cref="PortLog"/>.</summary>
    public bool IsLoggingPorts
    {
        get => _monitor.PortLogger is not null;
        set => _monitor.PortLogger = value ? LogPort : null;
    }

    /// <summary>When each byte was last executed, read and written, while it is set; null, the default, switches it off.</summary>
    public MemoryHeat? Heat
    {
        get => _monitor.Heat;
        set
        {
            _monitor.Heat = value;
            _monitor.HeatCore = value is null ? null : _core;
        }
    }

    /// <summary>How many executed instructions to remember. 0, the default, switches the trace off.</summary>
    public int TraceCapacity
    {
        get => _trace.Length;
        set
        {
            _trace = new TraceEntry[Math.Max(0, value)];
            _traceCount = 0;
        }
    }

    /// <summary>The newest instructions, oldest first.</summary>
    public IReadOnlyList<TraceEntry> GetTrace(int maxCount = int.MaxValue)
    {
        var result = new TraceEntry[Math.Min(Math.Min(_traceCount, _trace.Length), Math.Max(0, maxCount))];
        for (int i = 0; i < result.Length; i++)
        {
            result[i] = _trace[(_traceCount - result.Length + i) % _trace.Length];
        }

        return result;
    }

    /// <summary>Gives a breakpoint an id and enables it.</summary>
    /// <exception cref="FormatException">The condition or the log message has a mistake.</exception>
    /// <exception cref="ArgumentException">The address range, port or line does not exist.</exception>
    public Breakpoint Add(Breakpoint breakpoint)
    {
        int space = breakpoint.Address.Bank is null ? 0x10000 : PortableTvcMemory.PageLength;
        if (breakpoint.Length < 1 || breakpoint.Length > space - breakpoint.Address.Address)
        {
            throw new ArgumentException($"The range of '{breakpoint}' is outside the address space.");
        }

        int maxNumber = breakpoint.Kind == BreakpointKind.RasterLine ? MaxRasterLine : 0xff;
        if (breakpoint.Number < 0 || breakpoint.Number > maxNumber)
        {
            throw new ArgumentException($"The number of '{breakpoint}' must be 0 to {maxNumber}.");
        }

        breakpoint.Compile(Symbols);
        breakpoint.Id = _nextId++;
        breakpoint.Enabled = true;
        breakpoint.HitCount = 0;
        _breakpoints.Add(breakpoint);
        UpdateWatches();

        return breakpoint;
    }

    public Breakpoint AddExecute(TvcAddress address, string? condition = null) =>
        Add(new Breakpoint { Kind = BreakpointKind.Execute, Address = address, Condition = condition });

    public bool Remove(int id)
    {
        bool removed = _breakpoints.RemoveAll(b => b.Id == id) > 0;
        UpdateWatches();

        return removed;
    }

    public void RemoveAll()
    {
        _breakpoints.Clear();
        UpdateWatches();
    }

    public bool SetEnabled(int id, bool enabled)
    {
        if (_breakpoints.Find(b => b.Id == id) is not { } breakpoint)
        {
            return false;
        }

        breakpoint.Enabled = enabled;
        UpdateWatches();

        return true;
    }

    public void ClearLog() => _log.Clear();

    /// <summary>How many lines have been written to <see cref="Log"/> so far, the ones it has dropped too.</summary>
    public long LogLinesWritten { get; private set; }

    /// <summary>Gives a breakpoint another condition, or none.</summary>
    /// <exception cref="FormatException">The condition has a mistake; the old one stays.</exception>
    public bool SetCondition(int id, string? condition)
    {
        if (_breakpoints.Find(b => b.Id == id) is not { } breakpoint)
        {
            return false;
        }

        breakpoint.SetCondition(condition, Symbols);

        return true;
    }

    /// <summary>The breakpoint passes over its next <paramref name="count"/> hits, as VICE's and FreeTVC's ignore.</summary>
    public bool SetIgnores(int id, int count)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        if (_breakpoints.Find(b => b.Id == id) is not { } breakpoint)
        {
            return false;
        }

        breakpoint.SetIgnores(count);

        return true;
    }

    /// <summary>A symbol, a CPU address or a banked address: <c>INFUNC</c>, <c>0B23</c>, <c>U0:0B23</c>.</summary>
    public bool TryParseAddress(string text, out TvcAddress address)
    {
        if (Symbols.Find(text.Trim()) is { } symbol)
        {
            address = symbol.Location;
            return true;
        }

        return TvcAddress.TryParse(text, out address);
    }

    /// <summary>
    /// Executes one instruction. If an interrupt follows it at once, the next instruction is the first of the handler.
    /// </summary>
    public DebugStop StepInto(out bool frameCompleted)
    {
        CancelGoal();
        Attach();
        try
        {
            return ExecuteInto(out frameCompleted);
        }
        finally
        {
            _monitor.Detach();
        }
    }

    /// <summary>
    /// Executes one instruction; a call, a repeating instruction, HALT or an interrupt is run to its end. A call ends
    /// when it returns, wherever that is, because the ROM's calls skip the data that follows them. Returns null when it
    /// needs more time: then keep calling <see cref="RunFrame"/>.
    /// </summary>
    public DebugStop? StepOver(out bool frameCompleted)
    {
        CancelGoal();
        Attach();
        try
        {
            return ExecuteOver(out frameCompleted);
        }
        finally
        {
            _monitor.Detach();
        }
    }

    /// <summary>
    /// Lets <see cref="RunFrame"/> make a step. With <paramref name="getLine"/> the step goes on while the instructions
    /// belong to the source line it started in; a step into a call without source, such as a ROM call, runs through it.
    /// </summary>
    /// <param name="getLine">The source line of an address, compared with Equals, or null if it has none.</param>
    public void StartStep(StepKind kind, Func<ushort, object?>? getLine = null)
    {
        CancelGoal();
        if (kind == StepKind.Out)
        {
            StartStepOut();
            return;
        }

        _nextStep = kind;
        if (getLine?.Invoke(_core.Cpu.Registers.PC) is { } from)
        {
            _lineStep = new LineStep(kind, getLine, from);
        }
    }

    private DebugStop ExecuteInto(out bool frameCompleted) =>
        Execute(out frameCompleted) ?? CreateStop(DebugStopReason.StepCompleted);

    private DebugStop? ExecuteOver(out bool frameCompleted)
    {
        Z80Registers registers = _core.Cpu.Registers;
        ushort pc = registers.PC;
        ushort stack = registers.SP;
        ulong interrupts = _core.Diagnostics.TotalAcceptedInterrupts;
        bool call = IsCall(pc);
        bool repeats = IsRepeating(pc);
        ushort next = AfterCall(pc);
        if (Execute(out frameCompleted) is { } stop)
        {
            return stop;
        }

        bool interrupted = _core.Diagnostics.TotalAcceptedInterrupts != interrupts;
        if (repeats && (interrupted || registers.PC == pc))
        {
            _goal = GoalKind.Leave;
            _goalAddress = new TvcAddress(pc);
            _goalStack = stack;
        }
        else if (call && registers.SP != stack)
        {
            StartReturn(stack, next);
        }
        else if (interrupted)
        {
            StartReturn(registers.SP + 2);
        }

        return _goal == GoalKind.None ? CreateStop(DebugStopReason.StepCompleted) : null;
    }

    /// <summary>Lets <see cref="RunFrame"/> stop when the current routine has returned.</summary>
    public void StartStepOut()
    {
        CancelGoal();
        StartReturn(_core.Cpu.Registers.SP + 1);
    }

    /// <param name="stack">The routine has returned when a return leaves the stack here or above.</param>
    /// <param name="address">Where the routine returns to, if it does not skip data that follows the call.</param>
    private void StartReturn(int stack, ushort? address = null)
    {
        _goal = GoalKind.Return;
        _goalStack = stack;
        _goalReturn = address;
        _innerCalls.Clear();
    }

    /// <summary>Lets <see cref="RunFrame"/> stop before the instruction at an address.</summary>
    public void StartRunTo(TvcAddress address)
    {
        CancelGoal();
        _goal = GoalKind.Address;
        _goalAddress = address;
    }

    /// <summary>Forgets a step or run-to that is still in progress.</summary>
    public void CancelGoal()
    {
        _goal = GoalKind.None;
        _nextStep = null;
        _lineStep = null;
    }

    /// <summary>
    /// Runs at least one instruction, until the frame is complete, a stop, or the time limit. Returns null if only the
    /// frame is complete. A step or run-to in progress continues with the next call.
    /// </summary>
    public DebugStop? RunFrame(out bool frameCompleted, ulong maxTStates = ulong.MaxValue)
    {
        ulong start = _core.TotalTStates;
        Attach();
        try
        {
            while (true)
            {
                if (ExecuteTowardsGoal(out frameCompleted) is { } stop)
                {
                    return stop;
                }

                if (_core.TotalTStates - start >= maxTStates)
                {
                    return CreateStop(DebugStopReason.LimitReached);
                }

                if (frameCompleted)
                {
                    return null;
                }
            }
        }
        finally
        {
            _monitor.Detach();
        }
    }

    /// <summary>
    /// Goes back to before the last instruction, or, if the CPU is in a source line, to where the line before began, which is
    /// where a step forward would have stopped.
    /// </summary>
    /// <param name="over">Go back over a call or an interrupt that has returned, not into it.</param>
    /// <param name="getLine">The source line of an address as for <see cref="StartStep"/>. Calls without source are always gone over.</param>
    internal DebugStop StepBack(MachineHistory history, bool over, Func<ushort, object?>? getLine)
    {
        CancelGoal();
        if (!history.TryFindPreviousInstruction(out HistoryPlace last))
        {
            return CreateStop(DebugStopReason.HistoryStart);
        }

        object? from = getLine?.Invoke(_core.Cpu.Registers.PC);
        if (over || from is not null)
        {
            Func<ushort, bool>? keepsCall = over ? null : address => getLine!(address) is not null;
            int segments = 2; // at least half a second
            int first;
            do
            {
                first = Math.Max(0, last.Segment - segments + 1);
                IReadOnlyList<WayBack.Step> steps = ReadWayBack(history, first, last, keepsCall).Steps;
                HistoryPlace? found = FindStepBack(steps, from, getLine, out bool beganEarlier);
                if (found is { } place && (!beganEarlier || first == 0))
                {
                    ReplayTo(history, place);
                    return CreateStop(DebugStopReason.StepCompleted);
                }

                segments *= 4;
            }
            while (first > 0);
        }

        // Without a line, the history starts in the call, so go into it
        ReplayTo(history, from is null ? last : history.StartOf(0));

        return CreateStop(from is null ? DebugStopReason.StepCompleted : DebugStopReason.HistoryStart);
    }

    /// <param name="beganEarlier">The line began before the first of the steps, or with it.</param>
    private static HistoryPlace? FindStepBack(
        IReadOnlyList<WayBack.Step> steps, object? from, Func<ushort, object?>? getLine, out bool beganEarlier)
    {
        beganEarlier = false;
        if (from is null)
        {
            return steps.Count > 0 ? steps[^1].Place : null;
        }

        HistoryPlace? withoutSource = null;
        for (int i = steps.Count - 1; i >= 0; i--)
        {
            object? line = getLine!(steps[i].Address);
            if (line is null)
            {
                // A line may go into code without source that jumps back; only if no line did, the program was entered here
                withoutSource ??= steps[i].Place;
            }
            else if (from.Equals(line))
            {
                withoutSource = null;
            }
            else
            {
                int start = FindLineStart(steps, i, line, getLine);
                beganEarlier = start == 0;

                return steps[start].Place;
            }
        }

        return withoutSource;
    }

    /// <summary>The first of the steps that are in a line without a break. Code without source between them is no break.</summary>
    private static int FindLineStart(IReadOnlyList<WayBack.Step> steps, int index, object line, Func<ushort, object?> getLine)
    {
        int start = index;
        for (int i = index - 1; i >= 0; i--)
        {
            object? before = getLine(steps[i].Address);
            if (line.Equals(before))
            {
                start = i;
            }
            else if (before is not null)
            {
                break;
            }
        }

        return start;
    }

    /// <summary>Runs from the start of a segment to after the instruction at <paramref name="last"/>.</summary>
    private WayBack ReadWayBack(MachineHistory history, int first, HistoryPlace last, Func<ushort, bool>? keepsCall)
    {
        var way = new WayBack(keepsCall);
        Z80Registers registers = _core.Cpu.Registers;
        for (int segment = first; segment <= last.Segment; segment++)
        {
            int current = segment;
            ulong end = segment == last.Segment ? last.Instruction + 1 : ulong.MaxValue;
            history.Replay(new HistoryPlace(segment, end), () =>
            {
                ushort pc = registers.PC;
                ushort stack = registers.SP;
                ushort? afterCall = IsCall(pc) ? AfterCall(pc) : null;
                bool returned = IsReturn(pc) || _core.Cassette.IsAtCall;
                ulong interrupts = _core.Diagnostics.TotalAcceptedInterrupts;
                var step = new WayBack.Step(new HistoryPlace(current, _core.Diagnostics.TotalInstructions), pc);
                _core.StepWithoutSnapshots(out _);
                bool interrupted = _core.Diagnostics.TotalAcceptedInterrupts != interrupts;
                way.Add(step, stack, afterCall, returned, registers.SP + (interrupted ? 2 : 0),
                    interrupted ? _core.Memory.PeekWord(registers.SP) : registers.PC, interrupted);
            });
        }

        return way;
    }

    /// <summary>
    /// Goes back to where a breakpoint stopped the machine last, or would have, or to the start of the history. The hits on
    /// the way are not counted and not logged.
    /// </summary>
    internal DebugStop RunBack(MachineHistory history, CancellationToken cancellationToken)
    {
        CancelGoal();
        if (!history.TryFindPreviousInstruction(out HistoryPlace last))
        {
            return CreateStop(DebugStopReason.HistoryStart);
        }

        DebugStop? stop = null;
        int[] hitCounts = _breakpoints.ConvertAll(b => b.HitCount).ToArray();
        HistoryPlace? place;
        try
        {
            place = FindLast(history, last, () => ExecuteForReplay(ref stop), cancellationToken);
        }
        finally
        {
            for (int i = 0; i < hitCounts.Length; i++)
            {
                _breakpoints[i].HitCount = hitCounts[i];
            }
        }

        ReplayTo(history, place ?? history.StartOf(0));

        return place is null ? CreateStop(DebugStopReason.HistoryStart) : CreateStop(DebugStopReason.Breakpoint, stop!.Breakpoint, stop.Access);
    }

    internal DebugStop GoTo(MachineHistory history, ulong clock)
    {
        CancelGoal();
        ReplayTo(history, history.Find(clock));

        return CreateStop(DebugStopReason.StepCompleted);
    }

    private bool ExecuteForReplay(ref DebugStop? stop)
    {
        if (Execute(out _) is not { } found)
        {
            return false;
        }

        stop = found;

        return true;
    }

    /// <summary>The last moment up to <paramref name="last"/> after which <paramref name="execute"/> has returned true.</summary>
    /// <param name="execute">Executes one instruction.</param>
    private HistoryPlace? FindLast(MachineHistory history, HistoryPlace last, Func<bool> execute, CancellationToken cancellationToken)
    {
        Attach();
        _isReplaying = true;
        try
        {
            HistoryPlace? found = null;
            for (int segment = last.Segment; segment >= 0 && found is null; segment--)
            {
                HistoryPlace end = segment == last.Segment ? last : new HistoryPlace(segment, ulong.MaxValue);
                _lastLine = -1;
                history.Replay(end, () =>
                {
                    if (_lastLine < 0)
                    {
                        _lastLine = _core.Video.RasterLine;
                    }

                    if (execute())
                    {
                        found = new HistoryPlace(segment, _core.Diagnostics.TotalInstructions);
                    }
                }, cancellationToken);
            }

            return found;
        }
        finally
        {
            _isReplaying = false;
            _monitor.Detach();
        }
    }

    /// <summary>The trace is that of the way from the last snapshot, as nothing is known of the time before it.</summary>
    private void ReplayTo(MachineHistory history, HistoryPlace place)
    {
        ushort pc = _core.Cpu.Registers.PC;
        _traceCount = 0;
        history.Replay(place, () =>
        {
            pc = _core.Cpu.Registers.PC;
            if (_trace.Length > 0)
            {
                AddTrace(pc, _core.Cpu.Registers);
            }

            _core.StepWithoutSnapshots(out _);
        });
        _instructionAddress = pc;
        PortLog.GoTo(_core.TotalTStates);
    }

    internal DebugStop CreateStop(DebugStopReason reason, Breakpoint? breakpoint = null, DebugAccess? access = null)
    {
        _goal = GoalKind.None;
        if (reason != DebugStopReason.StepCompleted)
        {
            CancelGoal();
        }

        ushort pc = _core.Cpu.Registers.PC;

        return new DebugStop(reason, pc, _core.Memory.Locate(pc), _instructionAddress, _core.TotalTStates, breakpoint, access);
    }

    private DebugStop? ExecuteTowardsGoal(out bool frameCompleted)
    {
        DebugStop? stop;
        if (_nextStep is { } step)
        {
            _nextStep = null;
            _stepStack = _core.Cpu.Registers.SP;
            stop = step == StepKind.Into ? ExecuteInto(out frameCompleted) : ExecuteOver(out frameCompleted);
        }
        else
        {
            stop = Execute(out frameCompleted);
        }

        return stop is { Reason: DebugStopReason.StepCompleted } && ContinueLineStep() ? null : stop;
    }

    private bool ContinueLineStep()
    {
        if (_lineStep is not { } step)
        {
            return false;
        }

        Z80Registers registers = _core.Cpu.Registers;
        object? line = step.GetLine(registers.PC);
        if (step.From.Equals(line))
        {
            _nextStep = step.Kind;
            return true;
        }

        if (line is null && step.Kind == StepKind.Into && registers.SP < _stepStack)
        {
            StartReturn(registers.SP + 1);
            return true;
        }

        _lineStep = null;

        return false;
    }

    private void Attach()
    {
        _lastLine = _core.Video.RasterLine;
        _monitor.Attach();
    }

    private DebugStop? Execute(out bool frameCompleted)
    {
        Z80Registers registers = _core.Cpu.Registers;
        ushort pc = registers.PC;
        bool returns = _goal == GoalKind.Return && (IsReturn(pc) || _core.Cassette.IsAtCall);
        bool calls = _goal == GoalKind.Return && !returns && IsCall(pc);
        ushort stack = registers.SP;
        ulong interrupts = _core.Diagnostics.TotalAcceptedInterrupts;
        _instructionAddress = pc;
        if (_trace.Length > 0)
        {
            AddTrace(pc, registers);
        }

        _monitor.BeginInstruction();
        bool interrupted;
        if (IsProfiling && !_isReplaying)
        {
            ExecuteMeasured(pc, stack, interrupts, out frameCompleted, out interrupted);
        }
        else
        {
            _core.StepWithoutSnapshots(out frameCompleted);
            interrupted = _core.Diagnostics.TotalAcceptedInterrupts != interrupts;
        }

        if (interrupted && IsLoggingPorts && !_isReplaying)
        {
            (int beamLine, int character) = _core.Video.GetBeam(_core.TotalTStates);
            InterruptLog.Add(new InterruptEntry(
                _core.TotalTStates, _core.Memory.PeekWord(_core.Cpu.Registers.SP), beamLine, character, _core.Interrupt.AcceptedSources));
        }

        // Every breakpoint counts its hits; the first one that wants to stop is reported.
        _context.Instruction = pc;
        Breakpoint? hit = null;
        DebugAccess? hitAccess = null;
        foreach (DebugAccess access in _monitor.Accesses)
        {
            if (Check(access.Kind, access.Address, access.Value) is { } watchpoint && hit is null)
            {
                hit = watchpoint;
                hitAccess = access;
            }
        }

        if (interrupted && _breaksOnInterrupt)
        {
            Breakpoint? found = Check(BreakpointKind.Interrupt, registers.PC, 0);
            hit ??= found;
        }

        if (_breaksOnLine && _core.Video.RasterLine is var line && line != _lastLine)
        {
            _lastLine = line;
            Breakpoint? found = Check(BreakpointKind.RasterLine, registers.PC, 0);
            hit ??= found;
        }

        if ((_monitor.MemoryWatches[registers.PC] & Watch.Execute) != 0 && !(registers.PC == pc && IsRepeating(pc)))
        {
            Breakpoint? found = Check(BreakpointKind.Execute, registers.PC, _core.Memory.Peek(registers.PC));
            hit ??= found;
        }

        return hit is null ? CheckGoal(registers, stack, calls, returns, interrupted) : CreateStop(DebugStopReason.Breakpoint, hit, hitAccess);
    }

    private void ExecuteMeasured(ushort pc, ushort stack, ulong interrupts, out bool frameCompleted, out bool interrupted)
    {
        PortableTvcMemory memory = _core.Memory;
        Z80Registers registers = _core.Cpu.Registers;
        TvcAddress location = memory.Locate(pc);
        ushort? afterCall = IsCall(pc) ? AfterCall(pc) : null;
        bool returns = IsReturn(pc) || _core.Cassette.IsAtCall;
        bool waits = memory.Peek(pc) == HaltOpcode;
        ulong start = _core.TotalTStates;
        BasicProfiler.BeforeInstruction(_core, pc, location);
        ulong tStates = _core.StepWithoutSnapshots(out frameCompleted);
        interrupted = _core.Diagnostics.TotalAcceptedInterrupts != interrupts;
        ushort next = interrupted ? memory.PeekWord(registers.SP) : registers.PC;
        ushort after = (ushort)(registers.SP + (interrupted ? 2 : 0));
        Profiler.Add(new ProfiledInstruction(
            location, pc, start, tStates, stack, after, afterCall, returns, waits, next, afterCall is null ? default : memory.Locate(next),
            interrupted ? memory.Locate(registers.PC) : null));
        BasicProfiler.Add(start, tStates);
    }

    /// <param name="before">The stack before the instruction.</param>
    /// <param name="called">The instruction is a call; it may not have been taken. The same for <paramref name="returned"/>.</param>
    private DebugStop? CheckGoal(Z80Registers registers, ushort before, bool called, bool returned, bool interrupted)
    {
        switch (_goal)
        {
            case GoalKind.Address when Covers(_goalAddress, 1, registers.PC):
                return CreateStop(DebugStopReason.AddressReached);

            case GoalKind.Leave when !interrupted && registers.PC != _goalAddress.Address && registers.SP >= _goalStack:
                return CreateStop(DebugStopReason.StepCompleted);

            case GoalKind.Return:
                return CheckReturn(registers, before, called, returned, interrupted);

            default:
                return null;
        }
    }

    private DebugStop? CheckReturn(Z80Registers registers, ushort before, bool called, bool returned, bool interrupted)
    {
        // As the instruction left them, before the interrupt
        int stack = registers.SP + (interrupted ? 2 : 0);
        ushort address = interrupted ? _core.Memory.PeekWord(registers.SP) : registers.PC;
        if (called && stack == before - 2 && before >= _goalStack)
        {
            _innerCalls.Add(before);
        }
        else if (returned && stack >= _goalStack && !(stack == before && address == (ushort)(_instructionAddress + 1))) // not a RET cc not taken
        {
            if (_innerCalls.Count > 0 && stack >= _innerCalls[^1] && address != _goalReturn)
            {
                _innerCalls.RemoveAt(_innerCalls.Count - 1);
            }
            else if (interrupted)
            {
                StartReturn(stack); // the routine has returned, but an interrupt came first and must finish too
                return null;
            }
            else
            {
                return CreateStop(DebugStopReason.StepCompleted);
            }
        }

        if (interrupted && stack >= _goalStack)
        {
            _innerCalls.Add(stack);
        }

        return null;
    }

    private Breakpoint? Check(BreakpointKind kind, ushort address, byte value)
    {
        _context.Address = address;
        _context.Value = value;
        Breakpoint? hit = null;
        foreach (Breakpoint breakpoint in _breakpoints)
        {
            if (!breakpoint.Enabled || !Applies(breakpoint, kind, address))
            {
                continue;
            }

            _context.Hits = breakpoint.HitCount;
            if (!breakpoint.IsConditionTrue(_context))
            {
                continue;
            }

            _context.Hits = ++breakpoint.HitCount;
            if (breakpoint.HitCount <= breakpoint.IgnoreCount)
            {
                continue;
            }

            if (breakpoint.Stops)
            {
                hit ??= breakpoint;
                continue;
            }

            if (_isReplaying)
            {
                continue;
            }

            if (_log.Count == LogCapacity)
            {
                _log.Dequeue();
            }

            _log.Enqueue(breakpoint.FormatLog(_context, kind));
            LogLinesWritten++;
        }

        return hit;
    }

    private bool Applies(Breakpoint breakpoint, BreakpointKind kind, ushort address) => kind switch
    {
        BreakpointKind.Interrupt => breakpoint.Kind == kind,
        BreakpointKind.RasterLine => breakpoint.Kind == kind && breakpoint.Number == _lastLine,
        BreakpointKind.PortRead or BreakpointKind.PortWrite => breakpoint.Kind == kind && breakpoint.Number == (address & 0xff),
        BreakpointKind.Execute => breakpoint.Kind == kind && Covers(breakpoint.Address, breakpoint.Length, address),
        _ => (breakpoint.Kind == kind || breakpoint.Kind == BreakpointKind.MemoryAccess) &&
            Covers(breakpoint.Address, breakpoint.Length, address)
    };

    private bool Covers(TvcAddress first, int length, ushort address)
    {
        TvcAddress location = first.Bank is null ? new TvcAddress(address) : _core.Memory.Locate(address);

        return location.Bank == first.Bank && IsPageVisible(first) && location.Address >= first.Address && location.Address < first.Address + length;
    }

    private bool IsPageVisible(TvcAddress address) =>
        address.Page is null || _core.Memory.GetPages(address.Bank!.Value)?.PageIndex == address.Page;

    /// <summary>The value of an expression now; see <see cref="DebugExpression"/>.</summary>
    /// <exception cref="FormatException">The text is not an expression.</exception>
    public long Evaluate(string expression) => DebugExpression.Parse(expression, Symbols).Evaluate(_context);

    private void UpdateWatches()
    {
        Array.Clear(_monitor.MemoryWatches);
        Array.Clear(_monitor.PortWatches);
        _monitor.WatchesMemory = false;
        _monitor.WatchesPorts = false;
        _breaksOnInterrupt = false;
        _breaksOnLine = false;
        foreach (Breakpoint breakpoint in _breakpoints.Where(b => b.Enabled))
        {
            switch (breakpoint.Kind)
            {
                case BreakpointKind.Execute:
                    WatchMemory(breakpoint, Watch.Execute);
                    break;
                case BreakpointKind.MemoryRead:
                    WatchMemory(breakpoint, Watch.Read);
                    break;
                case BreakpointKind.MemoryWrite:
                    WatchMemory(breakpoint, Watch.Write);
                    break;
                case BreakpointKind.MemoryAccess:
                    WatchMemory(breakpoint, Watch.Read | Watch.Write);
                    break;
                case BreakpointKind.PortRead:
                    WatchPort(breakpoint, Watch.Read);
                    break;
                case BreakpointKind.PortWrite:
                    WatchPort(breakpoint, Watch.Write);
                    break;
                case BreakpointKind.Interrupt:
                    _breaksOnInterrupt = true;
                    break;
                case BreakpointKind.RasterLine:
                    _breaksOnLine = true;
                    break;
            }
        }
    }

    private void WatchPort(Breakpoint breakpoint, Watch watch)
    {
        _monitor.PortWatches[breakpoint.Number] |= watch;
        _monitor.WatchesPorts = true;
    }

    private void WatchMemory(Breakpoint breakpoint, Watch watch)
    {
        // A bank can be paged in anywhere, so its offsets are watched in all four pages; the bank is checked on a hit.
        int pages = breakpoint.Address.Bank is null ? 1 : PortableTvcMemory.PageCount;
        for (int page = 0; page < pages; page++)
        {
            int start = page * PortableTvcMemory.PageLength + breakpoint.Address.Address;
            for (int i = 0; i < breakpoint.Length; i++)
            {
                _monitor.MemoryWatches[start + i] |= watch;
            }
        }

        _monitor.WatchesMemory |= watch != Watch.Execute;
    }

    private void LogPort(bool isWrite, ushort address, byte value)
    {
        if (_isReplaying)
        {
            return;
        }

        ulong time = _core.GetAccessTime();
        (int line, int character) = _core.Video.GetBeam(time);
        PortLog.Add(new PortAccess(
            time, _core.Memory.Locate(_instructionAddress), _instructionAddress, isWrite, address, value,
            _core.Video.M6845RegisterAddress, line, character));
    }

    private void AddTrace(ushort pc, Z80Registers registers) => _trace[_traceCount++ % _trace.Length] = CreateTraceEntry(pc, registers);

    /// <summary>The instruction at PC, which has not run yet, as the trace would note it.</summary>
    public TraceEntry GetNextTraceEntry() => CreateTraceEntry(_core.Cpu.Registers.PC, _core.Cpu.Registers);

    private TraceEntry CreateTraceEntry(ushort pc, Z80Registers registers)
    {
        PortableTvcMemory memory = _core.Memory;
        uint bytes = memory.PeekWord(pc) | (uint)memory.PeekWord((ushort)(pc + 2)) << 16;
        Z80 cpu = _core.Cpu;

        return new TraceEntry(
            _core.TotalTStates, memory.Locate(pc), pc, bytes, registers.AF, registers.BC, registers.DE, registers.HL,
            registers.IX, registers.IY, registers.SP, registers._AF_, registers._BC_, registers._DE_, registers._HL_,
            registers.I, (byte)((cpu.IFF1 & 1) | (cpu.IFF2 & 1) << 1), (byte)cpu.IM, _core.Diagnostics.TotalAcceptedInterrupts);
    }

    /// <summary>CALL nn, CALL cc,nn or RST n.</summary>
    private bool IsCall(ushort address)
    {
        byte opcode = _core.Memory.Peek(address);

        return opcode == 0xcd || (opcode & 0xc7) is 0xc4 or 0xc7;
    }

    /// <summary>The address behind a call, an RST or a CALL.</summary>
    private ushort AfterCall(ushort address) => (ushort)(address + ((_core.Memory.Peek(address) & 0xc7) == 0xc7 ? 1 : 3));

    /// <summary>RET, RET cc, RETI, RETN, and the jumps through a register that can end a call with data after it.</summary>
    private bool IsReturn(ushort address)
    {
        byte opcode = _core.Memory.Peek(address);
        if (opcode is 0xc9 or 0xe9 || (opcode & 0xc7) == 0xc0)
        {
            return true;
        }

        byte second = _core.Memory.Peek((ushort)(address + 1));

        return opcode == 0xed ? (second & 0xc7) == 0x45 : opcode is 0xdd or 0xfd && second == 0xe9;
    }

    /// <summary>HALT, or LDIR and its relatives: PC stays at the instruction until it is finished.</summary>
    private bool IsRepeating(ushort address)
    {
        byte opcode = _core.Memory.Peek(address);

        return opcode == HaltOpcode || opcode == 0xed && (_core.Memory.Peek((ushort)(address + 1)) & 0xf4) == 0xb0;
    }
}
