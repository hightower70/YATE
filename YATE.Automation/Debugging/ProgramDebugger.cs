using System.Globalization;
using System.Text;
using YATE.Core.Emulation;
using YATE.Core.Emulation.Debugging;
using YATE.Ide.Contracts;

namespace YATE.Automation.Debugging;

/// <summary>
/// The assembled program in a machine, with its source lines and names. The window and <see cref="TvcMachine"/> both use
/// it. Hold <see cref="EmulatorSession.SyncRoot"/> if the session may be running.
/// </summary>
public sealed class ProgramDebugger
{
    public const string ProgramSymbols = "program";

    private const ulong StartLimit = 10ul * PortableTvcCore.CpuClock;
    private const int LinesToSearch = 50;

    private readonly EmulatorSession _session;
    private string[] _sourceFiles = [];

    public ProgramDebugger(EmulatorSession session)
    {
        _session = session;
        SourceBreakpoints = new SourceBreakpoints(this, session.Debugger);
        BasicBreakpoints = new CompiledBasicBreakpoints(this, session.Debugger);
    }

    public SourceBreakpoints SourceBreakpoints { get; }
    public CompiledBasicBreakpoints BasicBreakpoints { get; }

    /// <summary>Source lines of the program loaded by <see cref="Load"/>.</summary>
    public IDebugInfo? DebugInfo { get; private set; }

    /// <summary>The files that produced code.</summary>
    public IReadOnlyList<string> SourceFiles => _sourceFiles;

    private PortableTvcMemory Memory => _session.Core.Memory;
    private SymbolTable Symbols => _session.Debugger.Symbols;

    /// <summary>Puts assembled code into memory as the CPU sees it now, with its symbols and source lines.</summary>
    /// <exception cref="InvalidOperationException">A part of the program would not be in RAM.</exception>
    public void Load(IReadOnlyList<LoadSegment> segments, IDebugInfo? debugInfo)
    {
        foreach (LoadSegment segment in segments)
        {
            for (int i = 0; i < segment.Data.Length; i++)
            {
                int address = segment.LoadAddress + i;
                if (address > 0xffff || !Memory.Poke(new TvcAddress((ushort)address), segment.Data[i]))
                {
                    throw new InvalidOperationException(
                        $"Address {address:X4} is not RAM now, so the program cannot be loaded there. After power on, 1A00 to BFFF is free.");
                }
            }
        }

        Unload();
        DebugInfo = debugInfo;
        _sourceFiles = debugInfo is null ? [] : FindSourceFiles(debugInfo);
        AddSymbols(debugInfo, ProgramSymbols);
        SourceBreakpoints.Resolve();
        BasicBreakpoints.Synchronize();
    }

    /// <summary>
    /// Takes the source lines and symbols of a program that is already in memory, loaded some other way, for example a
    /// C program from a .bin or .cas file with its compiler's debug file.
    /// </summary>
    public void Attach(IDebugInfo debugInfo)
    {
        Unload();
        DebugInfo = debugInfo;
        _sourceFiles = FindSourceFiles(debugInfo);
        AddSymbols(debugInfo, ProgramSymbols);
        SourceBreakpoints.Resolve();
        BasicBreakpoints.Synchronize();
    }

    /// <summary>Forgets the program, for example after a cold reset. Breakpoints on source lines wait for the next one.</summary>
    public void Unload()
    {
        SourceBreakpoints.Unresolve();
        BasicBreakpoints.Unresolve();
        DebugInfo = null;
        _sourceFiles = [];
        Symbols.RemoveSource(ProgramSymbols);
    }

    /// <param name="memory">Where the program is, if it is not simply in the memory the CPU sees.</param>
    public void AddSymbols(IDebugInfo? debugInfo, string source, MemoryView? memory = null)
    {
        Symbols.RemoveSource(source);
        foreach ((string name, int value) in debugInfo?.Symbols ?? new Dictionary<string, int>())
        {
            if (value is >= 0 and <= 0xffff)
            {
                Symbols.Add(new Symbol(name, (ushort)value, memory?.Bank is null ? null : memory.Locate((ushort)value), source, debugInfo!.DescribeSymbol(name), debugInfo.IsLabel(name)));
            }
        }
    }

    /// <summary>
    /// Switches the machine off and on, takes it to the BASIC prompt, loads a program and starts it; see
    /// <see cref="Start"/>. It runs as fast as possible.
    /// </summary>
    /// <exception cref="InvalidOperationException">There is no code, or it cannot be loaded.</exception>
    public DebugStop Restart(IReadOnlyList<LoadSegment> segments, IDebugInfo? debugInfo, CancellationToken cancellationToken = default)
    {
        if (segments.Count == 0)
        {
            throw new InvalidOperationException("The program has no code.");
        }

        bool fastBoot = _session.FastBootEnabled;
        lock (_session.SyncRoot)
        {
            Unload();
            _session.FastBootEnabled = true;
            _session.ColdReset();
            _session.FastBootEnabled = fastBoot;
        }

        _session.CompleteFastBoot(cancellationToken);
        lock (_session.SyncRoot)
        {
            Load(segments, debugInfo);
        }

        return Start((ushort)segments[0].LoadAddress, cancellationToken);
    }

    /// <summary>
    /// Calls machine code as BASIC does, by typing <c>PRINT USR(address)</c>, so a RET ends in BASIC. Stops at its first
    /// instruction. The machine must be at the BASIC prompt.
    /// </summary>
    public DebugStop Start(ushort address, CancellationToken cancellationToken = default)
    {
        _session.TypeKeys(KeyboardText.Parse($"PRINT USR({address})\n"));

        return _session.RunTo(new TvcAddress(address), StartLimit, cancellationToken);
    }

    /// <summary>
    /// Goes back to the source line that was executed before, or by one instruction where there is no source. Needs the
    /// history of the session.
    /// </summary>
    /// <param name="over">Go back over a call that has returned. Calls without source are always gone over.</param>
    public DebugStop StepBackLine(bool over)
    {
        const int maxInstructions = 200;
        SourceLine? start = FindSource(_session.Core.Cpu.Registers.PC);
        DebugStop stop = null!;
        for (int i = 0; i < maxInstructions; i++)
        {
            ulong before = _session.History.Position;
            stop = _session.StepBack(over);
            if (start is not null && FindSource(stop.ProgramCounter) is null && !over && stop.Reason == DebugStopReason.StepCompleted)
            {
                _session.GoTo(before);
                stop = _session.StepBack(over: true);
            }

            if (stop.Reason != DebugStopReason.StepCompleted || start is null || FindSource(stop.ProgramCounter) != start)
            {
                break;
            }
        }

        return stop;
    }

    public SourceLine? FindSource(ushort address) =>
        DebugInfo is not null && DebugInfo.TryGetLocation(address, out string file, out int line) ? new SourceLine(file, line) : null;

    /// <summary>The same for a place in RAM, wherever it is paged in.</summary>
    public SourceLine? FindSource(TvcAddress location) => location.Bank switch
    {
        null => FindSource(location.Address),
        >= TvcBank.U0 and <= TvcBank.U3 => FindSource((ushort)((location.Bank.Value - TvcBank.U0) * PortableTvcMemory.PageLength + location.Address)),
        _ => null
    };

    /// <summary>What the profiler has measured, the slowest first. Without a name or a line, an address stands for itself.</summary>
    public IReadOnlyList<ProfileEntry> GetProfile(ProfileGrouping grouping, int maxCount) => _session.Debugger.Profiler.GetEntries(maxCount, grouping switch
    {
        ProfileGrouping.Routine => Symbols.CreateRoutineLookup(),
        ProfileGrouping.Line => location => FindSource(location)?.ToString(),
        _ => null
    });

    /// <summary>The same as a table for reading.</summary>
    public string DescribeProfile(ProfileGrouping grouping, int maxCount)
    {
        Profiler profiler = _session.Debugger.Profiler;
        if (profiler.TotalInstructions == 0)
        {
            return "Nothing was measured.";
        }

        var text = new StringBuilder();
        text.Append(CultureInfo.InvariantCulture, $"{profiler.TotalTStates} T-states in {profiler.TotalInstructions} instructions.\n");
        text.Append("   Time   T-states  Instructions  Where");
        foreach (ProfileEntry entry in GetProfile(grouping, maxCount))
        {
            string location = entry.Name == entry.Location.ToString() ? string.Empty : $"  ({entry.Location})";
            string code = grouping == ProfileGrouping.Line ? $"  {FindSource(entry.Location)?.ReadText()}" : string.Empty;
            text.Append(CultureInfo.InvariantCulture, $"\n{entry.Percent,6:0.0}% {entry.TStates,10} {entry.Instructions,13}  {entry.Name}{location}{code}");
        }

        return text.ToString();
    }

    public string DescribePorts(PortFilter filter, int maxCount)
    {
        IReadOnlyList<PortAccess> accesses = _session.Debugger.PortLog.GetNewest(maxCount, filter);
        if (accesses.Count == 0)
        {
            return "No access to these ports was logged.";
        }

        Func<TvcAddress, string?> getRoutine = _session.Debugger.Symbols.CreateRoutineLookup();
        var text = new StringBuilder("  T-states  Line.character  Instruction, access, port");
        foreach (PortAccess access in accesses)
        {
            string count = access.Count > 1 ? $", {access.Count} times" : string.Empty;
            string routine = getRoutine(access.Location) is { } name ? $" ({name})" : string.Empty;
            text.Append(CultureInfo.InvariantCulture, $"\n{access.TStates,10} {access.Line,4}.{access.Character:00}  {access.Location}{routine} ");
            text.Append(CultureInfo.InvariantCulture, $"{(access.IsWrite ? "OUT" : "IN")} {access.Port:X2} = {access.Value:X2}  {access.Description}{count}");
        }

        return text.ToString();
    }

    /// <summary>The first code at or after a source line.</summary>
    public (ushort Address, int Line)? FindCode(string file, int line)
    {
        for (int i = line; DebugInfo is not null && i < line + LinesToSearch; i++)
        {
            if (DebugInfo.TryGetAddress(file, i, out int address) && address is >= 0 and <= 0xffff)
            {
                return ((ushort)address, i);
            }
        }

        return null;
    }

    /// <summary>
    /// Reads a place in the program: <c>main.asm:12</c> (the first code at or after that line), a symbol, <c>1A00</c> or
    /// <c>U2:1000</c>.
    /// </summary>
    /// <exception cref="FormatException">It is none of these.</exception>
    public TvcAddress ParseAddress(string text)
    {
        if (_session.Debugger.TryParseAddress(text, out TvcAddress address))
        {
            return address;
        }

        int colon = text.LastIndexOf(':');
        if (colon > 0 && int.TryParse(text[(colon + 1)..], out int line))
        {
            string file = text[..colon].Trim();
            foreach (string source in _sourceFiles.Where(path => path.EndsWith(file, StringComparison.OrdinalIgnoreCase)))
            {
                if (FindCode(source, line) is { } code)
                {
                    return new TvcAddress(code.Address);
                }
            }
        }

        throw new FormatException(
            $"'{text}' is not an address. Use hex like 1A00, a bank with an offset like U2:1000, a symbol, or a source line like main.asm:12.");
    }

    private static string[] FindSourceFiles(IDebugInfo debugInfo)
    {
        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int address = 0; address <= 0xffff; address++)
        {
            if (debugInfo.TryGetLocation(address, out string file, out _))
            {
                files.Add(file);
            }
        }

        return files.ToArray();
    }
}

/// <param name="File">Absolute path.</param>
public sealed record SourceLine(string File, int Line)
{
    public override string ToString() => $"{Path.GetFileName(File)}:{Line}";

    /// <summary>The text of the line, or nothing if the file can no longer be read.</summary>
    public string ReadText()
    {
        try
        {
            return System.IO.File.ReadLines(File).ElementAtOrDefault(Line - 1)?.Trim() ?? string.Empty;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return string.Empty;
        }
    }
}
