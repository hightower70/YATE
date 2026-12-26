#nullable enable

using YATE.Core.Emulation.Basic;

namespace YATE.Core.Emulation.Debugging;

/// <summary>
/// Counts how long each line of a BASIC program takes, with all that the interpreter or the runtime routines do for it. It
/// works for the interpreter of BASIC 1.2 (<see cref="TvcBasicLines"/>) and for a program compiled by YATE, whose lines are
/// in <see cref="CompiledLines"/>.
/// <para>
/// A line begins at the interpreter's statement start, or at the first instruction of a compiled line. Both keep a GOSUB as
/// a frame on the BASIC stack, which IY points to, with the frame's size in its first byte: 6 in the interpreter, 3 in a
/// compiled program. The line of a GOSUB stays active until the frame is gone, so its total includes the subroutine.
/// </para>
/// </summary>
public sealed class BasicProfiler
{
    private sealed class LineTime
    {
        public ulong TStates;
        public ulong TotalTStates;
        public ulong Count;
    }

    private const byte InterpretedGosub = 6;
    private const byte CompiledGosub = 3;
    private const int MaxDepth = 1000;

    private readonly Dictionary<int, LineTime> _lines = new();
    private readonly List<(int Line, ushort Frame)> _gosubs = new();
    private readonly HashSet<int> _active = new();
    private int? _line;
    private bool _isCompiled;
    private int _programStack;
    private ulong _elapsed; // in the line, not yet added
    private ulong _now;

    /// <summary>The BASIC line numbers of a compiled program, by the address of the first instruction; or null.</summary>
    public IReadOnlyDictionary<ushort, int>? CompiledLines { get; set; }

    /// <summary>The time while BASIC lines ran.</summary>
    public ulong TotalTStates { get; private set; }

    public void Clear()
    {
        _lines.Clear();
        TotalTStates = 0;
        EndProgram();
    }

    /// <summary>The lines that ran, the slowest first. The percentages are of the time while BASIC lines ran.</summary>
    /// <param name="getAddress">Where a line is, for the entry's location.</param>
    public IReadOnlyList<ProfileEntry> GetEntries(int maxCount, ProfileOrder order, Func<int, ushort> getAddress)
    {
        AddElapsed();

        return _lines
            .OrderByDescending(line => order == ProfileOrder.Total ? line.Value.TotalTStates : line.Value.TStates)
            .ThenByDescending(line => line.Value.TStates)
            .Take(maxCount)
            .Select(line => new ProfileEntry(
                line.Key.ToString(System.Globalization.CultureInfo.InvariantCulture), new TvcAddress(getAddress(line.Key)),
                line.Value.TStates, 0, Percent(line.Value.TStates))
            {
                TotalTStates = line.Value.TotalTStates,
                TotalPercent = Percent(line.Value.TotalTStates),
                Count = line.Value.Count
            })
            .ToList();
    }

    private double Percent(ulong tStates) => TotalTStates == 0 ? 0 : 100.0 * tStates / TotalTStates;

    /// <summary>Looks at an instruction before it is executed.</summary>
    internal void BeforeInstruction(PortableTvcCore core, ushort pc, TvcAddress location)
    {
        if (_line is not null && core.TotalTStates != _now)
        {
            EndProgram(); // the machine ran without the profiler, went back or was reset
        }

        if (location == TvcBasicLines.StatementStart)
        {
            if (TvcBasicLines.GetCurrentLine(core.Memory) is { } line)
            {
                bool isStart = core.Cpu.Registers.HL == (ushort)(PeekRam(core.Memory, TvcBasicLines.LineAddress) + 3);
                _isCompiled = false;
                BeginLine(core, line, isStart, InterpretedGosub);
            }
            else if (!_isCompiled)
            {
                EndProgram();
            }
        }
        else if (CompiledLines is { } compiled && location.Bank is >= TvcBank.U0 and <= TvcBank.U3 && compiled.TryGetValue(pc, out int line))
        {
            int stack = core.Cpu.Registers.SP;
            if (_line is null || !_isCompiled)
            {
                EndProgram();
                _programStack = stack;
            }

            _isCompiled = true;
            BeginLine(core, line, isStart: true, CompiledGosub);
        }
        else if (_line is not null && (_isCompiled
            ? core.Cpu.Registers.SP > _programStack // the CPU stack is where it was between two lines
            : (core.Memory.Peek(new TvcAddress(TvcBasicLines.FlagsAddress, TvcBank.U0)) & TvcBasicLines.RunningFlag) == 0))
        {
            EndProgram();
        }
    }

    internal void Add(ulong start, ulong tStates)
    {
        _now = start + tStates;
        if (_line is not null)
        {
            _elapsed += tStates;
        }
    }

    private void BeginLine(PortableTvcCore core, int line, bool isStart, byte gosubFrame)
    {
        AddElapsed();
        ushort stack = core.Cpu.Registers.IY;
        while (_gosubs.Count > 0 && _gosubs[^1].Frame < stack)
        {
            _gosubs.RemoveAt(_gosubs.Count - 1);
        }

        // A FOR has a longer frame, so a new one of this size is the GOSUB of the line before
        if (_line is { } caller && (_gosubs.Count == 0 || _gosubs[^1].Frame != stack) && core.Memory.Peek(stack) == gosubFrame &&
            _gosubs.Count < MaxDepth)
        {
            _gosubs.Add((caller, stack));
        }

        _line = line;
        if (isStart)
        {
            GetLine(line).Count++;
        }
    }

    private void AddElapsed()
    {
        if (_line is not { } line || _elapsed == 0)
        {
            return;
        }

        LineTime own = GetLine(line);
        own.TStates += _elapsed;
        own.TotalTStates += _elapsed;
        TotalTStates += _elapsed;
        if (_gosubs.Count > 0)
        {
            _active.Clear();
            _active.Add(line);
            foreach ((int caller, _) in _gosubs)
            {
                if (_active.Add(caller))
                {
                    GetLine(caller).TotalTStates += _elapsed;
                }
            }
        }

        _elapsed = 0;
    }

    private void EndProgram()
    {
        AddElapsed();
        _line = null;
        _isCompiled = false;
        _elapsed = 0;
        _gosubs.Clear();
    }

    private LineTime GetLine(int line)
    {
        if (!_lines.TryGetValue(line, out LineTime? time))
        {
            _lines.Add(line, time = new LineTime());
        }

        return time;
    }

    private static ushort PeekRam(PortableTvcMemory memory, ushort address) => (ushort)(
        memory.Peek(new TvcAddress(address, TvcBank.U0)) | memory.Peek(new TvcAddress((ushort)(address + 1), TvcBank.U0)) << 8);
}
