using System.Text;
using YATE.Automation.Building;
using YATE.Automation.Capture;
using YATE.Automation.Debugging;
using YATE.Core.Emulation;
using YATE.Core.Emulation.Debugging;
using YATE.Core.Emulation.Files;
using YATE.Core.Platform;
using YATE.Ide.Contracts;

namespace YATE.Automation;

/// <summary>
/// A TVC for programs that use it by calls. Its own machine runs only during a call, as fast as it can, and every run has
/// a limit. The machine of a window (<see cref="IsLive"/>) runs in real time with picture and sound, and goes on after a
/// call if it was running before. The command line and the MCP tools are built on it. Not safe for use by several
/// threads at once.
/// </summary>
public sealed class TvcMachine : IDisposable
{
    public const ulong TStatesPerFrame = PortableTvcCore.CpuClock / 50;
    public const int ScreenColumns = 64;
    public const int ScreenRows = 24;

    private const string HungarianLetters = "ÁÉÍÓÖŐÚÜŰ";
    private const int TextScreenAddress = 0x0100;

    private readonly VirtualJoystick[] _joysticks = [new(), new()];
    private readonly bool[] _joystickConnected = new bool[2];

    public TvcMachine(PortableTvcRomVersion rom = PortableTvcRomVersion.Basic22, PortableTvcHardwareVersion model = PortableTvcHardwareVersion.Tvc64k)
    {
        Session = new EmulatorSession { FastBootEnabled = true };
        Sound = new SoundRecorder(Session);
        Program = new ProgramDebugger(Session);
        Core.Video.InterruptMarkerMode = TvcInterruptMarkerMode.Off; // it would draw into the picture
        PowerOn(rom, model);
    }

    /// <summary>For the machine of a window, which stays the owner of the session.</summary>
    public TvcMachine(EmulatorSession session, ProgramDebugger program)
    {
        Session = session;
        Program = program;
        IsLive = true;
        lock (session.SyncRoot)
        {
            Sound = new SoundRecorder(session);
        }
    }

    public bool IsLive { get; }

    public EmulatorSession Session { get; }
    public PortableTvcCore Core => Session.Core;
    public TvcDebugger Debugger => Session.Debugger;
    public SoundRecorder Sound { get; }

    /// <summary>Not known for the machine of a window.</summary>
    public PortableTvcRomVersion Rom { get; private set; }

    public ProgramDebugger Program { get; }

    /// <summary>Source lines of the program loaded by <see cref="LoadProgram"/>.</summary>
    public IDebugInfo? DebugInfo => Program.DebugInfo;

    /// <summary>
    /// Switches the machine off and on and takes it to the BASIC prompt, or to the start of a cartridge. Memory is
    /// cleared; breakpoints stay. If the machine was running it goes on.
    /// </summary>
    public void PowerOn(PortableTvcRomVersion? rom = null, PortableTvcHardwareVersion? model = null)
    {
        bool wasRunning = Pause();
        if (rom is { } version)
        {
            Core.Memory.LoadRom(PortableRomSet.Load(version));
            Rom = version;
        }

        if (model is { } hardware)
        {
            Core.Memory.HardwareVersion = hardware;
        }

        bool fastBoot = Session.FastBootEnabled;
        lock (Session.SyncRoot)
        {
            Program.Unload();
            Core.Cassette.ProgramFile = null;
            Session.FastBootEnabled = true;
            Session.ColdReset();
            Session.FastBootEnabled = fastBoot;
        }

        Session.CompleteFastBoot();
        Session.RunFrame();
        Session.RunFrame(); // the picture was not drawn while booting
        Sound.Clear();
        if (wasRunning)
        {
            Session.Start();
        }
    }

    /// <summary>Stops a machine that runs in real time.</summary>
    /// <returns>It was running.</returns>
    public bool Pause()
    {
        bool wasRunning = Session.IsRunning;
        Session.Stop();

        return wasRunning;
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
        lock (Session.SyncRoot)
        {
            Session.Reset();
            Sound.Clear();
        }
    }

    /// <summary>Puts assembled code into memory as the CPU sees it now, with its symbols and source lines.</summary>
    /// <exception cref="InvalidOperationException">A part of the program would not be in RAM.</exception>
    public void LoadProgram(IReadOnlyList<LoadSegment> segments, IDebugInfo? debugInfo) => Program.Load(segments, debugInfo);

    /// <summary>
    /// Calls machine code as BASIC does, by typing <c>PRINT USR(address)</c>, so a RET ends in BASIC. Stops at its first
    /// instruction and begins a new sound recording. The machine must be at the BASIC prompt.
    /// </summary>
    public DebugStop StartProgram(ushort address, CancellationToken cancellationToken = default)
    {
        DebugStop stop = Program.Start(address, cancellationToken);
        Sound.Clear();

        return stop;
    }

    /// <summary>
    /// Loads a tokenised or plain BASIC program as LOAD would. The program can load other files beside it. Returns true if the
    /// file asks to be started.
    /// </summary>
    public bool LoadBasic(string path)
    {
        PortableProgramStorage storage = Path.GetExtension(path).ToLowerInvariant() is ".bas" or ".txt"
            ? PortableTvcBasicProgram.Tokenize(File.ReadAllText(path, Encoding.UTF8))
            : PortableTvcProgramFileLoader.Load(path);
        if (Core.Memory.GetBasicProgramPointers().Lomem < 0x100)
        {
            throw new InvalidOperationException("BASIC is not running. Power the machine on without a cartridge first.");
        }

        lock (Session.SyncRoot)
        {
            Core.Memory.LoadProgram(storage);
            Core.Cassette.ProgramFile = Path.GetFullPath(path);
        }

        return storage.AutoStart;
    }

    /// <summary>
    /// Inserts a tape, types LOAD and runs until the ROM has stopped the tape. Loads as slowly as the TVC, but in
    /// emulated time. The machine must be at the BASIC prompt.
    /// </summary>
    /// <returns>True if the program has started itself.</returns>
    /// <exception cref="InvalidOperationException">The tape came to its end first.</exception>
    public bool LoadTape(TapeSignal signal, CancellationToken cancellationToken = default)
    {
        const int loadHeaderAutoStart = 0x19df + 4;
        const int maxPauseFrames = 50; // the ROM also stops the tape between two blocks
        PortableTvcTape tape = Core.Tape;
        tape.Insert(signal);
        Type(KeyboardText.Parse("LOAD\n"), cancellationToken);
        Session.RunFrames(maxPauseFrames, cancellationToken);
        for (int pause = 0; pause < maxPauseFrames; pause = tape.IsMotorOn ? 0 : pause + 1)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (tape.IsMotorOn && !tape.IsPlaying)
            {
                throw new InvalidOperationException("The end of the tape was reached before the program was loaded.");
            }

            Session.RunFrames(1, cancellationToken);
        }

        return Core.Memory.Peek(new TvcAddress(loadHeaderAutoStart)) != 0;
    }

    /// <summary>Inserts a cartridge, or removes it if <paramref name="image"/> is null, and powers on.</summary>
    public void SetCartridge(byte[]? image)
    {
        lock (Session.SyncRoot)
        {
            if (image is null)
            {
                Core.Memory.ClearCartridge();
            }
            else
            {
                Core.Memory.LoadCartridge(image);
            }
        }

        PowerOn();
    }

    /// <summary>Runs for a number of frames, unless the debugger stops the machine.</summary>
    public Task<DebugStop> RunAsync(int frames, CancellationToken cancellationToken = default) => IsLive
        ? Session.RunLiveAsync(null, AfterFrames(frames), cancellationToken)
        : Task.FromResult(Session.RunFrames(frames, cancellationToken));

    public Task<DebugStop> RunToAsync(TvcAddress address, int maxFrames, CancellationToken cancellationToken = default) => IsLive
        ? Session.RunLiveAsync(() => Debugger.StartRunTo(address), AfterFrames(maxFrames), cancellationToken)
        : Task.FromResult(Session.RunTo(address, (ulong)maxFrames * TStatesPerFrame, cancellationToken));

    /// <summary>See <see cref="Step"/>. A machine that runs in real time is stopped first.</summary>
    public Task<DebugStop> StepAsync(StepKind kind, bool sourceLine, int maxFrames, CancellationToken cancellationToken = default)
    {
        if (!IsLive)
        {
            return Task.FromResult(Step(kind, sourceLine, (ulong)maxFrames * TStatesPerFrame, cancellationToken));
        }

        Pause();

        return Session.StepLiveAsync(kind, sourceLine ? Program.FindSource : null, AfterFrames(maxFrames), cancellationToken);
    }

    /// <summary>Types keys, runs until the last one is released, and then for some more frames.</summary>
    public async Task<DebugStop> TypeAsync(IEnumerable<TypedKey> keys, int framesAfter, CancellationToken cancellationToken = default)
    {
        if (IsLive)
        {
            Func<bool> isOver = AfterFrames(framesAfter);

            return await Session.RunLiveAsync(() => Session.TypeKeys(keys), () => !Session.IsTyping && isOver(), cancellationToken);
        }

        DebugStop stop = Type(keys, cancellationToken);

        return stop.Reason == DebugStopReason.LimitReached && framesAfter > 0 ? Session.RunFrames(framesAfter, cancellationToken) : stop;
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
    public void SetJoystick(int port, IEnumerable<string> directions)
    {
        lock (Session.SyncRoot)
        {
            _joysticks[port - 1].Set(directions);
            if (!_joystickConnected[port - 1])
            {
                _joysticks[port - 1].ConnectTo(port == 1 ? Core.Joystick1 : Core.Joystick2);
                _joystickConnected[port - 1] = true;
            }
        }
    }

    /// <summary>The joysticks were moved here and hide those of the window's user, who now needs to get them back.</summary>
    /// <returns>False if there is nothing to give back.</returns>
    public bool ReleaseJoysticks()
    {
        bool wasConnected = _joystickConnected.Contains(true);
        lock (Session.SyncRoot)
        {
            foreach (VirtualJoystick joystick in _joysticks)
            {
                joystick.Set([]);
            }
        }

        Array.Clear(_joystickConnected);

        return wasConnected;
    }

    /// <summary>
    /// Steps an instruction or, if <paramref name="sourceLine"/> is set and the program has source lines, to the next
    /// line. A line step into a call without source, such as a ROM call, runs through it.
    /// </summary>
    public DebugStop Step(StepKind kind, bool sourceLine, ulong maxTStates, CancellationToken cancellationToken = default) =>
        Session.Step(kind, sourceLine ? Program.FindSource : null, maxTStates, cancellationToken);

    public SourceLine? FindSource(ushort address) => Program.FindSource(address);

    /// <summary>See <see cref="ProgramDebugger.ParseAddress"/>.</summary>
    /// <exception cref="FormatException">It is not a place in the program.</exception>
    public TvcAddress ParseAddress(string text) => Program.ParseAddress(text);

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

    public void Dispose()
    {
        if (!IsLive)
        {
            Session.Dispose();
        }
    }

    private static Func<bool> AfterFrames(int frames) => () => --frames <= 0;

    /// <summary>The screen has the Hungarian capitals from 80h and the small letters from 90h.</summary>
    private static char ToUnicode(byte code) => code switch
    {
        >= 0x20 and < 0x7f => (char)code,
        >= 0x80 and <= 0x88 => HungarianLetters[code - 0x80],
        >= 0x90 and <= 0x98 => char.ToLowerInvariant(HungarianLetters[code - 0x90]),
        _ => '.'
    };
}
