using System.Globalization;
using System.Text;
using YATE.Basic;
using YATE.Core.Emulation;
using YATE.Core.Emulation.Basic;
using YATE.Core.Emulation.Debugging;
using YATE.Core.Emulation.Files;

namespace YATE.Automation.Debugging;

/// <summary>
/// What the profiler has measured, in the words of the program: its routines, source lines and BASIC lines. Hold
/// <see cref="EmulatorSession.SyncRoot"/> if the session may be running.
/// </summary>
public sealed class ProgramProfile
{
    private const int MaxListedCalls = 8;

    private readonly ProgramDebugger _program;
    private readonly TvcDebugger _debugger;
    private readonly PortableTvcCore _core;

    internal ProgramProfile(ProgramDebugger program, EmulatorSession session)
    {
        _program = program;
        _debugger = session.Debugger;
        _core = session.Core;
    }

    private Profiler Profiler => _debugger.Profiler;

    public bool IsEmpty => Profiler.TotalInstructions == 0;

    /// <summary>How many pictures of 1/50 s were measured.</summary>
    public double Frames => (double)Profiler.TotalTStates / TvcMachine.TStatesPerFrame;

    /// <summary>What was measured, the slowest first. Without a name or a line, an address stands for itself.</summary>
    public IReadOnlyList<ProfileEntry> GetEntries(ProfileGrouping grouping, int maxCount = int.MaxValue, ProfileOrder order = ProfileOrder.Self)
    {
        if (grouping != ProfileGrouping.Basic)
        {
            return CreateReport(grouping).GetEntries(maxCount, order);
        }

        Dictionary<int, (ushort Address, string Text)> lines = ReadBasicLines();

        return _debugger.BasicProfiler.GetEntries(maxCount, order, line => lines.GetValueOrDefault(line).Address);
    }

    /// <summary>The same for routines, lines and instructions, with who called whom. BASIC lines have no report.</summary>
    public ProfileReport CreateReport(ProfileGrouping grouping) => new(
        Profiler,
        grouping switch
        {
            ProfileGrouping.Routine => _debugger.Symbols.CreateRoutineLookup(),
            ProfileGrouping.Line => location => _program.FindSource(location)?.ToString(),
            _ => null
        },
        isRoutine: grouping == ProfileGrouping.Routine);

    /// <summary>The source text of an entry, or nothing.</summary>
    public Func<ProfileEntry, string> CreateSourceReader(ProfileGrouping grouping)
    {
        if (grouping == ProfileGrouping.Basic)
        {
            Dictionary<int, (ushort Address, string Text)> lines = ReadBasicLines();

            return entry => lines.GetValueOrDefault(int.Parse(entry.Name, CultureInfo.InvariantCulture)).Text ?? string.Empty;
        }

        var files = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);

        return entry => _program.FindSource(entry.Location) is not { } source ? string.Empty
            : grouping == ProfileGrouping.Routine ? source.ToString()
            : ReadLine(files, source);
    }

    /// <summary>The times of the lines of one source file, by line, for the editor.</summary>
    public IReadOnlyDictionary<int, ProfileEntry> GetFileLines(string file)
    {
        var result = new Dictionary<int, ProfileEntry>();
        if (IsEmpty || !_program.SourceFiles.Any(source => IsSame(source, file)))
        {
            return result;
        }

        foreach (ProfileEntry entry in GetEntries(ProfileGrouping.Line))
        {
            if (_program.FindSource(entry.Location) is { } source && IsSame(source.File, file))
            {
                result.TryAdd(source.Line, entry);
            }
        }

        return result;

        static bool IsSame(string first, string second) =>
            string.Equals(Path.GetFullPath(first), Path.GetFullPath(second), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>How long was measured, in one line.</summary>
    public string DescribeTime()
    {
        string waiting = Profiler.WaitingTStates == 0 ? string.Empty
            : string.Create(CultureInfo.InvariantCulture, $", {100.0 * Profiler.WaitingTStates / Profiler.TotalTStates:0.0}% waiting in HALT");
        ulong inInterrupts = Profiler.GetInterruptTStates();
        string interrupts = inInterrupts == 0 ? string.Empty
            : string.Create(CultureInfo.InvariantCulture, $", {100.0 * inInterrupts / Profiler.TotalTStates:0.0}% in interrupts");
        string full = Profiler.IsCallTreeFull ? ". Too many ways through the calls: the totals are too small" : string.Empty;

        return string.Create(CultureInfo.InvariantCulture, $"{Profiler.TotalTStates} T-states, {Frames:0.0} frames, {Profiler.TotalInstructions} instructions{interrupts}{waiting}{full}");
    }

    /// <summary>A table for reading.</summary>
    public string Describe(ProfileGrouping grouping, int maxCount, ProfileOrder order = ProfileOrder.Self)
    {
        if (IsEmpty)
        {
            return "Nothing was measured.";
        }

        IReadOnlyList<ProfileEntry> entries = GetEntries(grouping, maxCount, order);
        if (entries.Count == 0)
        {
            return ExplainNoBasic();
        }

        Func<ProfileEntry, string> getSource = CreateSourceReader(grouping);
        bool isRoutine = grouping == ProfileGrouping.Routine;
        var text = new StringBuilder();
        text.Append(CultureInfo.InvariantCulture, $"{DescribeTime()}.\n");
        text.Append($"   Self  Total  Self T-states  {(isRoutine ? "    Calls  T per call (longest)" : "    Count")}  Where");
        foreach (ProfileEntry entry in entries)
        {
            string calls = !isRoutine ? string.Empty
                : entry.Calls is { } times ? string.Create(CultureInfo.InvariantCulture, $"{times.Average,12} {$"({times.Longest})",-13}")
                : new string(' ', 26);
            string location = grouping == ProfileGrouping.Basic || entry.Name == entry.Location.ToString() ? string.Empty : $"  ({entry.Location})";
            string source = isRoutine ? string.Empty : $"  {getSource(entry)}".TrimEnd();
            text.Append(CultureInfo.InvariantCulture, $"\n{entry.Percent,6:0.0}% {entry.TotalPercent,5:0.0}% {entry.TStates,13}  {entry.Count,9}  {calls}{(isRoutine ? "  " : string.Empty)}{entry.Name}{location}{source}");
        }

        return text.ToString();
    }

    /// <summary>Who calls a routine and what it calls.</summary>
    /// <exception cref="ArgumentException">Nothing with this name was measured.</exception>
    public string DescribeCalls(string routine)
    {
        ProfileReport report = CreateReport(ProfileGrouping.Routine);
        ProfileEntry entry = report.GetEntries(int.MaxValue).FirstOrDefault(entry => entry.Name.Equals(routine, StringComparison.OrdinalIgnoreCase))
            ?? throw new ArgumentException($"No routine '{routine}' was measured.");
        var text = new StringBuilder();
        text.Append(CultureInfo.InvariantCulture, $"{entry.Name}: {entry.Percent:0.0}% itself, {entry.TotalPercent:0.0}% with what it calls, {entry.Count} calls");
        if (entry.Calls is { } times)
        {
            text.Append(CultureInfo.InvariantCulture, $" of {times.Average} T on average, {times.Shortest} to {times.Longest}");
        }

        Append("Called by", report.GetCallers(entry.Name));
        Append("Calls", report.GetCallees(entry.Name));

        return text.ToString();

        void Append(string title, IReadOnlyList<ProfileCall> calls)
        {
            text.Append($"\n{title}:{(calls.Count == 0 ? " nothing that was measured" : string.Empty)}");
            foreach (ProfileCall call in calls.Take(MaxListedCalls))
            {
                text.Append(CultureInfo.InvariantCulture, $"\n{call.Percent,6:0.0}% {call.TStates,13} T  {call.Count,9} times  {call.Name}");
            }

            if (calls.Count > MaxListedCalls)
            {
                text.Append(CultureInfo.InvariantCulture, $"\n  and {calls.Count - MaxListedCalls} more");
            }
        }
    }

    /// <summary>All entries as comma-separated values with a header, for a spreadsheet.</summary>
    public string ToCsv(ProfileGrouping grouping)
    {
        Func<ProfileEntry, string> getSource = CreateSourceReader(grouping);
        var text = new StringBuilder("name,address,self_tstates,self_percent,total_tstates,total_percent,count,shortest_call,average_call,longest_call,source\r\n");
        foreach (ProfileEntry entry in GetEntries(grouping))
        {
            text.Append(CultureInfo.InvariantCulture,
                $"{Quote(entry.Name)},{entry.Location},{entry.TStates},{entry.Percent:0.000},{entry.TotalTStates},{entry.TotalPercent:0.000},{entry.Count},{entry.Calls?.Shortest},{entry.Calls?.Average},{entry.Calls?.Longest},{Quote(getSource(entry))}\r\n");
        }

        return text.ToString();

        static string Quote(string value) => value.AsSpan().IndexOfAny(",\"\r\n") < 0 ? value : $"\"{value.Replace("\"", "\"\"")}\"";
    }

    /// <summary>Why there are no BASIC lines.</summary>
    public string ExplainNoBasic() => TvcBasicLines.IsSupported(_core.Memory)
        ? "No line of a BASIC program ran while it was measured."
        : "The lines of an interpreted program can be measured with the ROM of BASIC 1.2 only.";

    private static string ReadLine(Dictionary<string, string[]> files, SourceLine source)
    {
        if (!files.TryGetValue(source.File, out string[]? lines))
        {
            try
            {
                lines = File.ReadAllLines(source.File);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                lines = [];
            }

            files.Add(source.File, lines);
        }

        return lines.ElementAtOrDefault(source.Line - 1)?.Trim() ?? string.Empty;
    }

    /// <summary>The lines of the compiled program, if there is one, or else of that in the interpreter's memory.</summary>
    private Dictionary<int, (ushort Address, string Text)> ReadBasicLines()
    {
        var result = new Dictionary<int, (ushort, string)>();
        if (_program.DebugInfo is BasicDebugInfo compiled)
        {
            var files = new Dictionary<string, string[]>();
            foreach (BasicLineInfo line in compiled.Lines)
            {
                result.TryAdd(line.Number, ((ushort)line.Address, compiled.File is { } file ? WithoutNumber(ReadLine(files, new SourceLine(file, line.SourceLine))) : string.Empty));
            }

            return result;
        }

        if (!TvcBasicLines.IsSupported(_core.Memory))
        {
            return result;
        }

        Func<ushort, byte> peek = TvcBasicVariables.RamReader(_core.Memory);
        int address = peek(TvcBasicLines.ProgramAddress) | peek(TvcBasicLines.ProgramAddress + 1) << 8;
        while (address < 0xc000 && peek((ushort)address) is >= 4 and var length)
        {
            var line = new byte[length + 1]; // with the end of the program behind it
            for (int i = 0; i < length; i++)
            {
                line[i] = peek((ushort)(address + i));
            }

            string text = PortableTvcBasicProgram.Detokenize(line).Split('\n')[0];
            result.TryAdd(line[1] | line[2] << 8, ((ushort)address, WithoutNumber(text)));
            address += length;
        }

        return result;
    }

    private static string WithoutNumber(string line) => line.TrimStart().TrimStart('0', '1', '2', '3', '4', '5', '6', '7', '8', '9').Trim();
}
