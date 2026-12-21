using System.Text;
using YATE.Automation.Building;
using YATE.Automation.Capture;
using YATE.Core.Emulation;
using YATE.Core.Emulation.Debugging;
using YATE.Core.Emulation.Files;
using YATE.Core.Platform;
using YATE.Ide.Contracts;

namespace YATE.Automation;

public enum StepKind
{
    Into,
    Over,
    Out
}

/// <summary>
/// A TVC for programs that use it by calls: it runs only during a call, as fast as it can, and every run has a limit.
/// The command line and the MCP tools are built on it. Not safe for use by several threads at once.
/// </summary>
public sealed class TvcMachine : IDisposable
{
    public const string ProgramSymbols = "program";
    public const ulong TStatesPerFrame = PortableTvcCore.CpuClock / 50;
    public const int ScreenColumns = 64;
    public const int ScreenRows = 24;

    private const string HungarianLetters = "ÁÉÍÓÖŐÚÜŰ";
    private const int TextScreenAddress = 0x0100;
    private const ulong StartLimit = 10ul * PortableTvcCore.CpuClock;
    private const int MaxSourceSteps = 100_000;
    private const int LinesToSearch = 50;

    private readonly VirtualJoystick[] _joysticks = [new(), new()];

    public TvcMachine(PortableTvcRomVersion rom = PortableTvcRomVersion.Basic22, PortableTvcHardwareVersion model = PortableTvcHardwareVersion.Tvc64k)
    {
        Session = new EmulatorSession { FastBootEnabled = true };
        Sound = new SoundRecorder(Session);
        Core.Video.InterruptMarkerMode = TvcInterruptMarkerMode.Off; // it would draw into the picture
        _joysticks[0].ConnectTo(Core.Joystick1);
        _joysticks[1].ConnectTo(Core.Joystick2);
        PowerOn(rom, model);
    }

    public EmulatorSession Session { get; }
    public PortableTvcCore Core => Session.Core;
    public TvcDebugger Debugger => Session.Debugger;
    public SoundRecorder Sound { get; }
    public PortableTvcRomVersion Rom { get; private set; }

    /// <summary>Source lines of the program loaded by <see cref="LoadProgram"/>.</summary>
    public IDebugInfo? DebugInfo { get; private set; }

    /// <summary>
    /// Switches the machine off and on and takes it to the BASIC prompt, or to the start of a cartridge. Memory is
    /// cleared; breakpoints stay.
    /// </summary>
    public void PowerOn(PortableTvcRomVersion? rom = null, PortableTvcHardwareVersion? model = null)
    {
        if (rom is { } version)
        {
            Core.Memory.LoadRom(PortableRomSet.Load(version));
            Rom = version;
        }

        if (model is { } hardware)
        {
            Core.Memory.HardwareVersion = hardware;
        }

        DebugInfo = null;
        Debugger.Symbols.RemoveSource(ProgramSymbols);
        Session.ColdReset();
        Session.CompleteFastBoot();
        Session.RunFrame();
        Session.RunFrame(); // the picture was not drawn while booting
        Sound.Clear();
    }

    /// <exception cref="ArgumentException">Not 1.2, 2.1 or 2.2.</exception>
    public static PortableTvcRomVersion ParseRom(string text) => text switch
    {
        "1.2" => PortableTvcRomVersion.Basic12,
        "2.1" => PortableTvcRomVersion.Basic21,
        "2.2" => PortableTvcRomVersion.Basic22,
        _ => throw new ArgumentException($"Unknown ROM '{text}'. Use 1.2, 2.1 or 2.2.")
    };

    /// <exception cref="ArgumentException">An unknown name.</exception>
    public static PortableTvcHardwareVersion ParseModel(string text) => text switch
    {
        "32k" => PortableTvcHardwareVersion.Tvc32k,
        "64k" => PortableTvcHardwareVersion.Tvc64k,
        "64k_paging" => PortableTvcHardwareVersion.Tvc64kPaging,
        "64k_plus" => PortableTvcHardwareVersion.Tvc64kPlus,
        _ => throw new ArgumentException($"Unknown model '{text}'. Use 32k, 64k, 64k_paging or 64k_plus.")
    };

    /// <summary>The reset button.</summary>
    public void Reset()
    {
        Session.Reset();
        Sound.Clear();
    }

    /// <summary>Puts assembled code into memory as the CPU sees it now, with its symbols and source lines.</summary>
    /// <exception cref="InvalidOperationException">A part of the program would not be in RAM.</exception>
    public void LoadProgram(IReadOnlyList<LoadSegment> segments, IDebugInfo? debugInfo)
    {
        foreach (LoadSegment segment in segments)
        {
            for (int i = 0; i < segment.Data.Length; i++)
            {
                int address = segment.LoadAddress + i;
                if (address > 0xffff || !Core.Memory.Poke(new TvcAddress((ushort)address), segment.Data[i]))
                {
                    throw new InvalidOperationException(
                        $"Address {address:X4} is not RAM now, so the program cannot be loaded there. After power on, 1A00 to BFFF is free.");
                }
            }
        }

        DebugInfo = debugInfo;
        Debugger.Symbols.RemoveSource(ProgramSymbols);
        foreach ((string name, int value) in debugInfo?.Symbols ?? new Dictionary<string, int>())
        {
            if (value is >= 0 and <= 0xffff)
            {
                Debugger.Symbols.Add(new Symbol(name, (ushort)value, null, ProgramSymbols, string.Empty, debugInfo!.IsLabel(name)));
            }
        }
    }

    /// <summary>
    /// Calls machine code as BASIC does, by typing <c>PRINT USR(address)</c>, so a RET ends in BASIC. Stops at its first
    /// instruction and begins a new sound recording. The machine must be at the BASIC prompt.
    /// </summary>
    public DebugStop StartProgram(ushort address, CancellationToken cancellationToken = default)
    {
        Session.TypeKeys(KeyboardText.Parse($"PRINT USR({address})\n"));

        DebugStop stop = Session.RunTo(new TvcAddress(address), StartLimit, cancellationToken);
        Sound.Clear();

        return stop;
    }

    /// <summary>Loads a tokenised or plain BASIC program as LOAD would. Returns true if the file asks to be started.</summary>
    public bool LoadBasic(string path)
    {
        PortableProgramStorage storage = Path.GetExtension(path).ToLowerInvariant() is ".bas" or ".txt"
            ? PortableTvcBasicProgram.Tokenize(File.ReadAllText(path, Encoding.UTF8))
            : PortableTvcProgramFileLoader.Load(path);
        if (Core.Memory.GetBasicProgramPointers().Lomem < 0x100)
        {
            throw new InvalidOperationException("BASIC is not running. Power the machine on without a cartridge first.");
        }

        Core.Memory.LoadProgram(storage);

        return storage.AutoStart;
    }

    /// <summary>Inserts a cartridge, or removes it if <paramref name="image"/> is null, and powers on.</summary>
    public void SetCartridge(byte[]? image)
    {
        if (image is null)
        {
            Core.Memory.ClearCartridge();
        }
        else
        {
            Core.Memory.LoadCartridge(image);
        }

        PowerOn();
    }

    /// <summary>Types text and runs until the last key is released.</summary>
    /// <returns>Why it stopped: normally <see cref="DebugStopReason.LimitReached"/>.</returns>
    public DebugStop Type(IEnumerable<TypedKey> keys, CancellationToken cancellationToken = default)
    {
        Session.TypeKeys(keys);
        DebugStop stop;
        do
        {
            stop = Session.RunFrames(1, cancellationToken);
        }
        while (Session.IsTyping && stop.Reason == DebugStopReason.LimitReached);

        return stop;
    }

    /// <summary>Moves an external joystick, port 1 or 2, which stays there until the next call.</summary>
    public void SetJoystick(int port, IEnumerable<string> directions) => _joysticks[port - 1].Set(directions);

    /// <summary>
    /// Steps an instruction or, if <paramref name="sourceLine"/> is set and the program has source lines, to the next
    /// line. A line step into a call without source, such as a ROM call, runs through it.
    /// </summary>
    public DebugStop Step(StepKind kind, bool sourceLine, ulong maxTStates, CancellationToken cancellationToken = default)
    {
        SourceLine? from = sourceLine ? FindSource(Core.Cpu.Registers.PC) : null;
        ulong start = Core.TotalTStates;
        for (int i = 0; ; i++)
        {
            ulong elapsed = Core.TotalTStates - start;
            ulong left = maxTStates > elapsed ? maxTStates - elapsed : 1;
            ushort stack = Core.Cpu.Registers.SP;
            DebugStop stop = kind switch
            {
                StepKind.Into => Session.StepInto(),
                StepKind.Over => Session.StepOver(left, cancellationToken),
                _ => Session.StepOut(left, cancellationToken)
            };
            if (kind == StepKind.Out || from is null || stop.Reason != DebugStopReason.StepCompleted || i == MaxSourceSteps || elapsed >= maxTStates)
            {
                return stop;
            }

            SourceLine? now = FindSource(stop.ProgramCounter);
            if (now is null && kind == StepKind.Into && Core.Cpu.Registers.SP < stack)
            {
                stop = Session.StepOut(left, cancellationToken);
                if (stop.Reason != DebugStopReason.StepCompleted)
                {
                    return stop;
                }

                now = FindSource(stop.ProgramCounter);
            }

            // Only the first instruction of a line has its own entry, so a line that is still going on is not "null".
            if (now is null || now != from)
            {
                return stop;
            }
        }
    }

    public SourceLine? FindSource(ushort address) =>
        DebugInfo is not null && DebugInfo.TryGetLocation(address, out string file, out int line) ? new SourceLine(file, line) : null;

    /// <summary>
    /// Reads a place in the program: <c>main.asm:12</c> (the first code at or after that line), a symbol, <c>1A00</c> or
    /// <c>U2:1000</c>.
    /// </summary>
    /// <exception cref="FormatException">It is none of these.</exception>
    public TvcAddress ParseAddress(string text)
    {
        if (Debugger.TryParseAddress(text, out TvcAddress address))
        {
            return address;
        }

        int colon = text.LastIndexOf(':');
        if (DebugInfo is not null && colon > 0 && int.TryParse(text[(colon + 1)..], out int line))
        {
            string file = text[..colon].Trim();
            foreach (string source in SourceFiles().Where(path => path.EndsWith(file, StringComparison.OrdinalIgnoreCase)))
            {
                for (int i = line; i < line + LinesToSearch; i++)
                {
                    if (DebugInfo.TryGetAddress(source, i, out int found))
                    {
                        return new TvcAddress((ushort)found);
                    }
                }
            }
        }

        throw new FormatException(
            $"'{text}' is not an address. Use hex like 1A00, a bank with an offset like U2:1000, a symbol, or a source line like main.asm:12.");
    }

    /// <summary>The 64 x 24 characters the TVC's screen editor keeps, without trailing spaces.</summary>
    public string[] ReadTextScreen()
    {
        var rows = new string[ScreenRows];
        var text = new StringBuilder(ScreenColumns);
        for (int row = 0; row < ScreenRows; row++)
        {
            text.Clear();
            for (int column = 0; column < ScreenColumns; column++)
            {
                text.Append(ToUnicode(Core.Memory.Peek(new TvcAddress((ushort)(TextScreenAddress + row * ScreenColumns + column), TvcBank.U0))));
            }

            rows[row] = text.ToString().TrimEnd();
        }

        return rows;
    }

    public void Dispose() => Session.Dispose();

    private IEnumerable<string> SourceFiles()
    {
        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int address = 0; address <= 0xffff; address++)
        {
            if (DebugInfo!.TryGetLocation(address, out string file, out _))
            {
                files.Add(file);
            }
        }

        return files;
    }

    /// <summary>The screen has the Hungarian capitals from 80h and the small letters from 90h.</summary>
    private static char ToUnicode(byte code) => code switch
    {
        >= 0x20 and < 0x7f => (char)code,
        >= 0x80 and <= 0x88 => HungarianLetters[code - 0x80],
        >= 0x90 and <= 0x98 => char.ToLowerInvariant(HungarianLetters[code - 0x90]),
        _ => '.'
    };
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
