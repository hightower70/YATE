using System.Globalization;
using System.Text;
using YATE.Automation.Capture;
using YATE.Automation.Debugging;
using YATE.Core.Emulation;
using YATE.Core.Emulation.Debugging;
using YATE.Emulator.Z80CPU;
using YATE.Ide.Contracts;

namespace YATE.Automation.Remote;

/// <summary>
/// A text monitor with the commands of VICE's monitor. A command holds the machine; while it is held, the output ends
/// with the prompt <c>(C:$PC) </c>. Numbers are hexadecimal, <c>#</c> makes them decimal. Conditions of breakpoints are
/// those of the debugger, where numbers are decimal unless written <c>0x20</c>, <c>$20</c> or <c>20h</c>.
/// </summary>
public sealed class RemoteMonitor(RemoteMachine machine)
{
    private const int DefaultDumpLines = 8;
    private const int DefaultListingLines = 16;
    private const int MaxOutputBytes = 0x10000;
    private const int MaxSteps = 1000;
    private const int MaxFound = 100;
    private const int MaxBackSeconds = 60;

    private static readonly (string Names, string Usage, string Text)[] Commands =
    [
        ("help ?", "help [command]", "Lists the commands, or tells how to use one"),
        ("r registers", "r [REG=value ...]", "Shows the registers, or changes some: AF BC DE HL IX IY SP PC AF' BC' DE' HL' A F B C D E H L I R"),
        ("m mem", "m [start [end]]", "Shows memory in hex and text; BANK:offset reads a bank wherever it is (U0-U3, VID0-VID3, SYS, EXT, CART, CARD0-CARD3)"),
        ("d disass", "d [start [end]]", "Disassembles from start, or from where the last listing ended"),
        (">", "> address bytes", "Writes bytes, such as 3E 41, or \"text\""),
        ("f fill", "f start end bytes", "Fills memory with the bytes, again and again"),
        ("h hunt", "h start end bytes", "Searches memory for the bytes"),
        ("t transfer", "t start end destination", "Copies memory"),
        ("bank", "bank", "Shows which bank each part of the address space has"),
        ("g goto", "g [address]", "Runs on, from the address if given"),
        ("x exit", "x", "Runs on"),
        ("z step", "z [count]", "Executes instructions, into calls"),
        ("n next", "n", "Executes an instruction; a call or a repeated instruction runs to its end"),
        ("ret return", "ret", "Runs to the end of the current routine"),
        ("un until", "until address", "Runs until the instruction at the address is next"),
        ("back", "back [seconds]", "Goes back in time, by default 1 second, at most 60"),
        ("break bk", "break [kind] [start [end]] [if condition]", "Adds a breakpoint, or lists them all. Kinds: exec (default), load, store, in, out, irq, line"),
        ("watch w", "watch [load|store] start [end] [if condition]", "Adds a watchpoint for reads and writes, or for one of them"),
        ("trace tr", "trace [kind] [start [end]] [if condition]", "Adds a breakpoint that only reports its hits, as 'Trace' lines, and lets the machine run on. Kinds as for break"),
        ("condition cond", "condition number [if] [condition]", "Gives a breakpoint a condition, or takes it away"),
        ("ignore", "ignore number [count]", "The breakpoint passes over its next hits, 1 by default, 0 to stop passing over"),
        ("delete del", "delete [number ...]", "Removes breakpoints, or all of them"),
        ("enable en", "enable number", "Enables a breakpoint"),
        ("disable dis", "disable number", "Disables a breakpoint"),
        ("reset", "reset [hard]", "The reset button, or switching off and on"),
        ("keybuf", "keybuf \"text\"", "Types the text when the machine runs; \\n is RETURN"),
        ("bload bl", "bload \"file\" address", "Loads a file into memory"),
        ("bsave bs", "bsave \"file\" start end", "Saves memory into a file"),
        ("scrsh", "scrsh \"file.png\"", "Saves the picture"),
        ("dump", "dump \"file\"", "Saves the state of the machine"),
        ("undump", "undump \"file\"", "Loads a state of the machine"),
        ("lstep lnext", "lstep | lnext", "Steps to another source line, into calls or over them"),
        ("ll", "ll \"file\"", "Takes source lines and labels of the program in memory from a debug file: SDCC .noi/.cdb/.map, z88dk .map, sjasmplus listing"),
        ("quit", "quit [exit code]", "Ends the connection; yate debug ends too")
    ];

    private ushort _nextDump;
    private ushort _nextListing;
    private TvcBank? _dumpBank;
    private bool _isWaiting;
    private int _stopsAtResume;
    private long _traceSeen = machine.Debugger.LogLinesWritten;

    public RemoteMachine Machine => machine;

    /// <summary>The machine runs because of this monitor; <see cref="PollAsync"/> reports the stop.</summary>
    public bool IsWaiting => _isWaiting;

    /// <summary>Set by <c>quit</c>.</summary>
    public bool HasQuit { get; private set; }

    public static string Prompt(ushort pc) => $"(C:${pc:X4}) ";

    /// <summary>Holds the machine and runs one command line. The output ends with the prompt unless the machine runs on.</summary>
    public Task<string> ExecuteAsync(string line) => machine.RunAsync(() =>
    {
        var output = new StringBuilder();
        if (_isWaiting)
        {
            _isWaiting = false;
            output.Append(DescribeStop("stopped by the monitor"));
        }

        try
        {
            Execute(line.Trim(), output);
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException or InvalidOperationException or IOException
                                       or UnauthorizedAccessException or InvalidDataException or NotSupportedException)
        {
            output.Append($"Error: {ex.Message}\n");
        }

        if (!_isWaiting && !HasQuit)
        {
            output.Append(Prompt(machine.Registers.PC));
        }

        return output.ToString();
    });

    /// <summary>The stop and the prompt once a machine that this monitor let run has stopped; otherwise null.</summary>
    public Task<string?> PollAsync()
    {
        if (machine.IsRunning && machine.Debugger.LogLinesWritten != _traceSeen)
        {
            return machine.RunAsync<string?>(() => TakeTraceLines() is { Length: > 0 } lines ? lines : null, hold: false);
        }

        if (!_isWaiting || machine.IsRunning)
        {
            return Task.FromResult<string?>(null);
        }

        return machine.RunAsync<string?>(() =>
        {
            if (!_isWaiting || machine.IsRunning)
            {
                return null;
            }

            _isWaiting = false;
            DebugStop? stop = machine.StopCount != _stopsAtResume ? machine.LastStop : null;

            return DescribeStop(stop is null ? "stopped" : DescribeReason(stop)) + Prompt(machine.Registers.PC);
        }, hold: false);
    }

    /// <summary>The monitor lets the machine run on, and reports when it stops.</summary>
    internal void Resume()
    {
        _stopsAtResume = machine.StopCount;
        _isWaiting = true;
        machine.Resume();
    }

    private void Execute(string line, StringBuilder output)
    {
        if (line.Length == 0 || line[0] == ';')
        {
            return;
        }

        if (line[0] == '>')
        {
            line = "> " + line[1..];
        }

        string[] words = SplitWords(line);
        string name = words[0].ToLowerInvariant();
        string[] args = words[1..];
        switch (name)
        {
            case "help" or "?":
                output.Append(Help(args.FirstOrDefault()));
                break;
            case "r" or "registers":
                foreach (string change in args.SelectMany(a => a.Split(',', StringSplitOptions.RemoveEmptyEntries)))
                {
                    SetRegister(change);
                }

                output.Append(DescribeRegisters()).Append('\n');
                break;
            case "m" or "mem":
                Dump(args, output);
                break;
            case "d" or "disass":
                List(args, output);
                break;
            case ">":
                Need(args, 2);
                WriteBytes(ParseAddress(args[0]), ParseBytes(args[1..]));
                break;
            case "f" or "fill":
                Fill(args);
                break;
            case "h" or "hunt":
                Hunt(args, output);
                break;
            case "t" or "transfer":
                Transfer(args);
                break;
            case "bank":
                output.Append(DescribeBanks()).Append('\n');
                break;
            case "g" or "goto":
                if (args.Length > 0)
                {
                    machine.Registers.PC = ParseCpuAddress(args[0]);
                }

                Resume();
                break;
            case "x" or "exit":
                Resume();
                break;
            case "z" or "step":
                Step(args.Length > 0 ? (int)Math.Clamp(ParseNumber(args[0]), 1, MaxSteps) : 1, output);
                break;
            case "n" or "next":
                StartStep(StepKind.Over, output);
                break;
            case "lstep" or "lnext":
                Check(machine.Machine.Program.DebugInfo is not null, "There are no source lines: build the program, or load its debug file with ll.");
                StartStep(name == "lstep" ? StepKind.Into : StepKind.Over, output, bySourceLine: true);
                break;
            case "ret" or "return":
                StartStep(StepKind.Out, output);
                break;
            case "un" or "until":
                Need(args, 1);
                _stopsAtResume = machine.StopCount;
                machine.Session.StartRunTo(ParseAddress(args[0]));
                _isWaiting = true;
                break;
            case "back":
                GoBack(args.Length > 0 ? (int)ParseNumber(args[0], decimalByDefault: true) : 1, output);
                break;
            case "break" or "bk":
                AddBreakpoint(args, output, watch: false);
                break;
            case "watch" or "w":
                AddBreakpoint(args, output, watch: true);
                break;
            case "trace" or "tr":
                Need(args, 1);
                AddBreakpoint(args, output, watch: false, trace: true);
                break;
            case "condition" or "cond":
            {
                Need(args, 1);
                int id = ParseId(args[0]);
                string[] condition = args.Length > 1 && args[1].Equals("if", StringComparison.OrdinalIgnoreCase) ? args[2..] : args[1..];
                Check(machine.Debugger.SetCondition(id, string.Join(' ', condition)), $"There is no breakpoint {args[0]}.");
                DescribeBreakpoint(id, output);
                machine.OnChanged(hasMoved: false);
                break;
            }
            case "ignore":
            {
                Need(args, 1);
                int id = ParseId(args[0]);
                long count = args.Length > 1 ? ParseNumber(args[1], decimalByDefault: true) : 1;
                Check(count is >= 0 and <= int.MaxValue, $"{count} is not a count.");
                Check(machine.Debugger.SetIgnores(id, (int)count), $"There is no breakpoint {args[0]}.");
                DescribeBreakpoint(id, output);
                machine.OnChanged(hasMoved: false);
                break;
            }
            case "delete" or "del":
                if (args.Length == 0)
                {
                    machine.Debugger.RemoveAll();
                }

                foreach (string id in args)
                {
                    Check(machine.Debugger.Remove(ParseId(id)), $"There is no breakpoint {id}.");
                }

                machine.OnChanged(hasMoved: false);
                break;
            case "enable" or "en" or "disable" or "dis":
                Need(args, 1);
                foreach (string id in args)
                {
                    Check(machine.Debugger.SetEnabled(ParseId(id), name.StartsWith('e')), $"There is no breakpoint {id}.");
                }

                machine.OnChanged(hasMoved: false);
                break;
            case "reset":
                if (args.FirstOrDefault()?.ToLowerInvariant() == "hard")
                {
                    machine.Machine.PowerOn(); // stays held
                }
                else
                {
                    machine.Machine.Reset();
                }

                break;
            case "keybuf":
                Need(args, 1);
                machine.Session.TypeKeys(KeyboardText.Parse(Unescape(string.Join(' ', args))));
                break;
            case "bload" or "bl":
                Need(args, 2);
                WriteBytes(ParseAddress(args[1]), File.ReadAllBytes(Unquote(args[0])));
                break;
            case "bsave" or "bs":
                Need(args, 3);
                SaveFile(Unquote(args[0]), ReadRange(args[1], args[2]));
                break;
            case "scrsh":
                Need(args, 1);
                SaveFile(Unquote(args[0]), Screenshot.Take(machine.Core).ToPngAsDisplayed());
                break;
            case "dump":
                Need(args, 1);
                SaveFile(Unquote(args[0]), machine.Session.SaveState());
                break;
            case "ll":
                Need(args, 1);
                IDebugInfo debugInfo = DebugFile.Load(Path.GetFullPath(Unquote(args[0])));
                machine.Machine.Program.Attach(debugInfo);
                output.Append($"{debugInfo.Symbols.Count} labels and the lines of {machine.Machine.Program.SourceFiles.Count} source files.\n");
                break;
            case "undump":
                Need(args, 1);
                machine.Session.LoadState(File.ReadAllBytes(Unquote(args[0])));
                output.Append(DescribeStop("state loaded"));
                break;
            case "quit":
                HasQuit = true;
                machine.Quit(args.Length > 0 ? (int)ParseNumber(args[0], decimalByDefault: true) : 0);
                break;
            default:
                throw new ArgumentException($"Unknown command '{words[0]}'. help lists them.");
        }
    }

    // --- Running -----------------------------------------------------------------------------------

    private void Step(int count, StringBuilder output)
    {
        for (int i = 0; i < count; i++)
        {
            machine.Session.StepInto();
            output.Append(DescribeInstruction(machine.Registers.PC)).Append('\n');
        }
    }

    private void StartStep(StepKind kind, StringBuilder output, bool bySourceLine = false)
    {
        _stopsAtResume = machine.StopCount;
        if (machine.StartStep(kind, bySourceLine ? machine.Machine.Program.FindSource : null) is { } stop)
        {
            output.Append(DescribeInstruction(stop.ProgramCounter)).Append('\n');
        }
        else
        {
            _isWaiting = true;
        }
    }

    private void GoBack(int seconds, StringBuilder output)
    {
        Check(seconds is > 0 and <= MaxBackSeconds, $"Go back 1 to {MaxBackSeconds} seconds.");
        var history = machine.Session.History;
        if (history.Obstacle is { } obstacle)
        {
            throw new InvalidOperationException(obstacle);
        }

        ulong distance = (ulong)seconds * PortableTvcCore.CpuClock;
        DebugStop stop = machine.Session.GoTo(history.Position - history.Start > distance ? history.Position - distance : history.Start);
        output.Append(DescribeStop(stop.Reason == DebugStopReason.HistoryStart ? "the oldest moment that is known" : $"{seconds} s back"));
    }

    // --- Memory ------------------------------------------------------------------------------------

    private void Dump(string[] args, StringBuilder output)
    {
        TvcAddress first = args.Length > 0 ? ParseAddress(args[0]) : new TvcAddress(_nextDump, _dumpBank);
        int length = args.Length > 1 ? RangeLength(first, ParseAddress(args[1])) : DefaultDumpLines * 16;
        length = Math.Min(length, Available(first));
        for (int line = 0; line < length; line += 16)
        {
            int count = Math.Min(16, length - line);
            byte[] bytes = [.. Enumerable.Range(line, count).Select(i => machine.Core.Memory.Peek(Offset(first, i)))];
            string text = new([.. bytes.Select(b => b is >= 0x20 and < 0x7f ? (char)b : '.')]);
            output.Append($"{Offset(first, line),-9} {string.Join(' ', bytes.Select(b => b.ToString("X2"))),-47}  {text}\n");
        }

        TvcAddress next = Offset(first, length);
        (_nextDump, _dumpBank) = (next.Address, next.Bank);
    }

    private void List(string[] args, StringBuilder output)
    {
        ushort address = args.Length > 0 ? ParseCpuAddress(args[0]) : _nextListing;
        int? end = args.Length > 1 ? ParseCpuAddress(args[1]) : null;
        for (int i = 0; i < (end is null ? DefaultListingLines : MaxOutputBytes); i++)
        {
            DisassemblyLine line = machine.Debugger.Disassembler.Disassemble(address);
            output.Append(FormatLine(line)).Append('\n');
            ushort next = line.NextAddress;
            if (end is { } last && (address <= last && next > last || next < address))
            {
                address = next;
                break;
            }

            address = next;
        }

        _nextListing = address;
    }

    private void WriteBytes(TvcAddress first, byte[] bytes)
    {
        Check(bytes.Length > 0, "There are no bytes.");
        Check(bytes.Length <= Available(first), "The bytes go beyond the end of the memory.");
        for (int i = 0; i < bytes.Length; i++)
        {
            Check(machine.Core.Memory.Poke(Offset(first, i), bytes[i]), $"{Offset(first, i)} is not RAM; {i} bytes were written.");
        }

        machine.OnChanged(hasMoved: false);
    }

    private void Fill(string[] args)
    {
        Need(args, 3);
        TvcAddress first = ParseAddress(args[0]);
        int length = RangeLength(first, ParseAddress(args[1]));
        byte[] pattern = ParseBytes(args[2..]);
        Check(pattern.Length > 0, "There are no bytes.");
        WriteBytes(first, [.. Enumerable.Range(0, length).Select(i => pattern[i % pattern.Length])]);
    }

    private void Hunt(string[] args, StringBuilder output)
    {
        Need(args, 3);
        TvcAddress first = ParseAddress(args[0]);
        byte[] memory = ReadRange(args[0], args[1]);
        byte[] pattern = ParseBytes(args[2..]);
        Check(pattern.Length > 0, "There are no bytes.");
        int found = 0;
        for (int i = 0; i <= memory.Length - pattern.Length && found < MaxFound; i++)
        {
            if (memory.AsSpan(i, pattern.Length).SequenceEqual(pattern))
            {
                output.Append(Offset(first, i)).Append('\n');
                found++;
            }
        }

        output.Append(found == 0 ? "Not found.\n" : found == MaxFound ? "(more not shown)\n" : string.Empty);
    }

    private void Transfer(string[] args)
    {
        Need(args, 3);
        WriteBytes(ParseAddress(args[2]), ReadRange(args[0], args[1]));
    }

    private byte[] ReadRange(string start, string end)
    {
        TvcAddress first = ParseAddress(start);
        int length = RangeLength(first, ParseAddress(end));

        return [.. Enumerable.Range(0, length).Select(i => machine.Core.Memory.Peek(Offset(first, i)))];
    }

    private void SaveFile(string file, byte[] bytes)
    {
        string path = Path.GetFullPath(file);
        machine.CheckCanWrite(path);
        File.WriteAllBytes(path, bytes);
        machine.OnFileWritten(path);
    }

    private static int RangeLength(TvcAddress first, TvcAddress last)
    {
        Check(last.Bank == first.Bank && last.Address >= first.Address, $"{last} is not after {first} in the same memory.");

        return last.Address - first.Address + 1;
    }

    private static int Available(TvcAddress first) => (first.Bank is null ? 0x10000 : PortableTvcMemory.PageLength) - first.Address;

    private static TvcAddress Offset(TvcAddress first, int offset) =>
        first with { Address = (ushort)(first.Bank is null ? first.Address + offset : (first.Address + offset) % PortableTvcMemory.PageLength) };

    // --- Breakpoints -------------------------------------------------------------------------------

    private void AddBreakpoint(string[] args, StringBuilder output, bool watch, bool trace = false)
    {
        if (args.Length == 0)
        {
            foreach (Breakpoint b in machine.Debugger.Breakpoints)
            {
                DescribeBreakpoint(b.Id, output);
            }

            if (machine.Debugger.Breakpoints.Count == 0)
            {
                output.Append("No breakpoints.\n");
            }

            return;
        }

        int conditionAt = Array.FindIndex(args, a => a.Equals("if", StringComparison.OrdinalIgnoreCase));
        string? condition = conditionAt < 0 ? null : string.Join(' ', args[(conditionAt + 1)..]);
        string[] place = conditionAt < 0 ? args : args[..conditionAt];
        string kindName = place.Length > 0 && IsKind(place[0]) ? place[0].ToLowerInvariant() : watch ? "access" : "exec";
        if (place.Length > 0 && IsKind(place[0]))
        {
            place = place[1..];
        }

        BreakpointKind kind = kindName switch
        {
            "exec" => BreakpointKind.Execute,
            "load" => BreakpointKind.MemoryRead,
            "store" => BreakpointKind.MemoryWrite,
            "access" => BreakpointKind.MemoryAccess,
            "in" => BreakpointKind.PortRead,
            "out" => BreakpointKind.PortWrite,
            "irq" => BreakpointKind.Interrupt,
            _ => BreakpointKind.RasterLine
        };

        Breakpoint breakpoint;
        if (kind is BreakpointKind.Interrupt)
        {
            breakpoint = new Breakpoint { Kind = kind, Condition = condition, Trace = trace };
        }
        else
        {
            Need(place, 1);
            if (kind is BreakpointKind.PortRead or BreakpointKind.PortWrite or BreakpointKind.RasterLine)
            {
                long number = ParseNumber(place[0], decimalByDefault: kind == BreakpointKind.RasterLine);
                Check(number >= 0 && number < (kind == BreakpointKind.RasterLine ? 0x10000 : 0x100), $"{place[0]} is out of range.");
                breakpoint = new Breakpoint { Kind = kind, Number = (int)number, Condition = condition, Trace = trace };
            }
            else
            {
                TvcAddress first = ParseAddress(place[0]);
                int length = place.Length > 1 ? RangeLength(first, ParseAddress(place[1])) : 1;
                breakpoint = new Breakpoint { Kind = kind, Address = first, Length = length, Condition = condition, Trace = trace };
            }
        }

        breakpoint = machine.Debugger.Add(breakpoint);
        machine.OnChanged(hasMoved: false);
        DescribeBreakpoint(breakpoint.Id, output);

        static bool IsKind(string word) => word.ToLowerInvariant() is "exec" or "load" or "store" or "in" or "out" or "irq" or "line";
    }

    private void DescribeBreakpoint(int id, StringBuilder output)
    {
        Breakpoint b = machine.Debugger.Breakpoints.First(b => b.Id == id);
        string how = b.Stops ? string.Empty : b.LogMessage is null ? ", trace" : ", only logs";
        string ignores = b.IgnoresLeft > 0 ? $", passes over the next {b.IgnoresLeft}" : string.Empty;
        output.Append($"#{b.Id} {b}{how}{(b.Enabled ? string.Empty : " (disabled)")}, {b.HitCount} hits{ignores}\n");
    }

    /// <summary>The hits of trace breakpoints and the log lines since the last time, 32 at most.</summary>
    private string TakeTraceLines()
    {
        const int MaxLines = 32;
        TvcDebugger debugger = machine.Debugger;
        int fresh = (int)Math.Min(debugger.LogLinesWritten - _traceSeen, debugger.Log.Count);
        _traceSeen = debugger.LogLinesWritten;
        var text = new StringBuilder();
        foreach (string line in debugger.Log.Skip(debugger.Log.Count - fresh).Take(MaxLines))
        {
            text.Append("Trace ").Append(line).Append('\n');
        }

        if (fresh > MaxLines)
        {
            text.Append($"({fresh - MaxLines} more trace hits)\n");
        }

        return text.ToString();
    }

    // --- Registers ---------------------------------------------------------------------------------

    private void SetRegister(string change)
    {
        string[] parts = change.Split('=', 2, StringSplitOptions.TrimEntries);
        Check(parts.Length == 2, $"'{change}' is not of the form HL=1A00.");
        long value = ParseNumber(parts[1]);
        string name = parts[0].ToUpperInvariant();
        Check(value is >= 0 and <= 0xffff && (name.Length > 1 || value <= 0xff), $"{parts[1]} does not fit into {name}.");
        Z80Registers r = machine.Registers;
        ushort word = (ushort)value;
        switch (name)
        {
            case "AF": r.AF = word; break;
            case "BC": r.BC = word; break;
            case "DE": r.DE = word; break;
            case "HL": r.HL = word; break;
            case "IX": r.IX = word; break;
            case "IY": r.IY = word; break;
            case "SP": r.SP = word; break;
            case "PC": r.PC = word; break;
            case "AF'": r._AF_ = word; break;
            case "BC'": r._BC_ = word; break;
            case "DE'": r._DE_ = word; break;
            case "HL'": r._HL_ = word; break;
            case "A": r.A = (byte)value; break;
            case "F": r.F = (byte)value; break;
            case "B": r.B = (byte)value; break;
            case "C": r.C = (byte)value; break;
            case "D": r.D = (byte)value; break;
            case "E": r.E = (byte)value; break;
            case "H": r.H = (byte)value; break;
            case "L": r.L = (byte)value; break;
            case "I": r.I = (byte)value; break;
            case "R": r.R = (byte)value; break;
            default: throw new ArgumentException($"Unknown register '{parts[0]}'.");
        }

        machine.OnChanged(hasMoved: true);
    }

    private string DescribeRegisters()
    {
        Z80Registers r = machine.Registers;
        Z80 cpu = machine.Core.Cpu;
        string flags = string.Concat("SZ5H3PNC".Select((flag, bit) => (r.F & 0x80 >> bit) != 0 ? flag : '-'));

        return $"PC={r.PC:X4} SP={r.SP:X4} AF={r.AF:X4} BC={r.BC:X4} DE={r.DE:X4} HL={r.HL:X4} IX={r.IX:X4} IY={r.IY:X4} {flags}\n" +
               $"AF'={r._AF_:X4} BC'={r._BC_:X4} DE'={r._DE_:X4} HL'={r._HL_:X4} I={r.I:X2} R={r.R:X2} IM{(int)cpu.IM} " +
               $"interrupts {(cpu.IFF1 != 0 ? "on" : "off")}{(cpu.Halted ? ", halted" : string.Empty)}, clock {machine.Core.TotalTStates}";
    }

    private string DescribeBanks()
    {
        PortableTvcMemory memory = machine.Core.Memory;

        return string.Join("  ", ((ushort[])[0x0000, 0x4000, 0x8000, 0xc000, 0xe000]).Select(a => $"{a:X4} {memory.Locate(a).Bank.ToString()!.ToUpperInvariant()}"));
    }

    // --- Text --------------------------------------------------------------------------------------

    private string DescribeStop(string reason) => $"{TakeTraceLines()}({reason})\n{DescribeInstruction(machine.Registers.PC)}\n";

    private static string DescribeReason(DebugStop stop) => stop.Reason switch
    {
        DebugStopReason.Breakpoint when stop.Access is { } access => $"#{stop.Breakpoint?.Id} {access.Kind} at {access.Address:X4}, value {access.Value:X2}",
        DebugStopReason.Breakpoint => $"#{stop.Breakpoint?.Id} {stop.Breakpoint}",
        DebugStopReason.StepCompleted => "step",
        DebugStopReason.AddressReached => "until",
        _ => stop.Reason.ToString().ToLowerInvariant()
    };

    /// <summary>The instruction, after its source line if the program has one there.</summary>
    private string DescribeInstruction(ushort address)
    {
        _nextListing = address;
        string line = FormatLine(machine.Debugger.Disassembler.Disassemble(address));

        return machine.Machine.Program.FindSource(address) is { } source ? $"{source}  {source.ReadText()}\n{line}" : line;
    }

    private static string FormatLine(DisassemblyLine line)
    {
        string text = $".{line.Location,-9} {Convert.ToHexString(line.Bytes.AsSpan(0, Math.Min(line.Bytes.Length, 4))),-8}  {line.Text}";
        text = line.Comment.Length > 0 ? $"{text,-48} ; {line.Comment}" : text;

        return line.Label.Length > 0 ? $"{line.Label}:\n{text}" : text;
    }

    private static string Help(string? command)
    {
        if (command is null)
        {
            return string.Join('\n', Commands.Select(c => $"{c.Usage,-44} {c.Text}")) +
                   "\nNumbers are hex; #10 is decimal. Conditions are C expressions, with decimal numbers unless written 0x20, $20 or 20h.\n";
        }

        var found = Commands.FirstOrDefault(c => c.Names.Split(' ').Contains(command.ToLowerInvariant()));

        return found.Names is null ? $"Unknown command '{command}'.\n" : $"{found.Usage}\n{found.Text}\n";
    }

    // --- Parsing -----------------------------------------------------------------------------------

    /// <summary>Words; a quoted text is one word, with its quotes.</summary>
    private static string[] SplitWords(string line)
    {
        var words = new List<string>();
        int i = 0;
        while (i < line.Length)
        {
            if (char.IsWhiteSpace(line[i]))
            {
                i++;
            }
            else if (line[i] == '"')
            {
                int end = i + 1;
                while (end < line.Length && (line[end] != '"' || line[end - 1] == '\\'))
                {
                    end++;
                }

                words.Add(line[i..Math.Min(end + 1, line.Length)]);
                i = end + 1;
            }
            else
            {
                int end = i;
                while (end < line.Length && !char.IsWhiteSpace(line[end]))
                {
                    end++;
                }

                words.Add(line[i..end]);
                i = end;
            }
        }

        return [.. words];
    }

    private TvcAddress ParseAddress(string text)
    {
        text = Unquote(text);
        if (text.StartsWith('#') && long.TryParse(text[1..], NumberStyles.None, CultureInfo.InvariantCulture, out long number) && number <= 0xffff)
        {
            return new TvcAddress((ushort)number);
        }

        Check(machine.Debugger.TryParseAddress(text, out TvcAddress address), $"'{text}' is not an address or a symbol.");

        return address;
    }

    private ushort ParseCpuAddress(string text)
    {
        TvcAddress address = ParseAddress(text);
        if (address.Bank is null)
        {
            return address.Address;
        }

        return new MemoryView(machine.Core.Memory).Find(address)
               ?? throw new InvalidOperationException($"{address} is not visible to the CPU now. m can read it.");
    }

    private long ParseNumber(string text, bool decimalByDefault = false)
    {
        text = Unquote(text);
        if (text.StartsWith('#') || decimalByDefault && text.All(char.IsAsciiDigit))
        {
            return long.TryParse(text.TrimStart('#'), NumberStyles.None, CultureInfo.InvariantCulture, out long number)
                ? number
                : throw new FormatException($"'{text}' is not a decimal number.");
        }

        return ParseAddress(text) is { Bank: null } address ? address.Address : throw new FormatException($"'{text}' is not a number.");
    }

    private static int ParseId(string text) => int.TryParse(text.TrimStart('#'), NumberStyles.None, CultureInfo.InvariantCulture, out int id)
        ? id
        : throw new FormatException($"'{text}' is not a breakpoint number.");

    private static byte[] ParseBytes(string[] words)
    {
        var bytes = new List<byte>();
        foreach (string word in words)
        {
            if (word.Length >= 2 && word[0] == '"' && word[^1] == '"')
            {
                bytes.AddRange(Encoding.Latin1.GetBytes(Unescape(word)));
                continue;
            }

            string hex = word.TrimStart('$').Replace("0x", string.Empty, StringComparison.OrdinalIgnoreCase);
            Check(hex.Length is > 0 and <= 2 && byte.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte value),
                  $"'{word}' is not a byte.");
            bytes.Add(byte.Parse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture));
        }

        return [.. bytes];
    }

    private static string Unquote(string text) => text.Length >= 2 && text[0] == '"' && text[^1] == '"' ? text[1..^1] : text;

    /// <summary>A quoted text with \n, \r, \t, \", \\ and \xNN.</summary>
    private static string Unescape(string text)
    {
        text = Unquote(text);
        var result = new StringBuilder();
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] != '\\' || i + 1 == text.Length)
            {
                result.Append(text[i]);
                continue;
            }

            char c = text[++i];
            if (c == 'x' && i + 2 < text.Length && byte.TryParse(text.AsSpan(i + 1, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte code))
            {
                result.Append((char)code);
                i += 2;
                continue;
            }

            result.Append(c switch { 'n' or 'r' => '\n', 't' => '\t', _ => c });
        }

        return result.ToString();
    }

    private static void Need(string[] args, int count) => Check(args.Length >= count, "Arguments are missing; help tells how to use the command.");

    private static void Check(bool condition, string message)
    {
        if (!condition)
        {
            throw new ArgumentException(message);
        }
    }
}
