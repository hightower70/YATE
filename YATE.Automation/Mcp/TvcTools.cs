using System.ComponentModel;
using System.Globalization;
using System.Text;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using YATE.Automation.Building;
using YATE.Basic;
using YATE.Automation.Capture;
using YATE.Automation.Debugging;
using YATE.Core.Emulation;
using YATE.Core.Emulation.Basic;
using YATE.Core.Emulation.Debugging;
using YATE.Emulator.Z80CPU;
using YATE.Ide.Contracts;

namespace YATE.Automation.Mcp;

/// <summary>
/// The tools of the MCP server, for one machine. Each call has the machine for itself; mistakes of the caller become
/// <see cref="McpException"/>s, whose message the model sees.
/// </summary>
public sealed partial class TvcTools : IDisposable
{
    private const int FramesPerSecond = 50;
    private const int MaxFrames = 10 * 60 * FramesPerSecond;
    private const int MaxMemoryRead = 4096;
    private const int MaxDisassembly = 500;
    private const int MaxTrace = 10_000;
    private const int MaxSteps = 1000;
    private const int MaxListedItems = 200;
    private const int MaxTypedKeys = 2000;
    private const int MaxBusyMilliseconds = 30;

    private readonly Workspace _workspace;
    private readonly IReadOnlyList<IProjectType> _projectTypes;
    private readonly Func<IProjectType, BuildOptions> _getBuildOptions;
    private readonly IMachineHost? _host;
    private readonly SemaphoreSlim _lock = new(1);
    private readonly TvcMachine _machine;
    private BuildResult? _build;
    private Screenshot? _lastScreenshot;
    private VideoRecorder? _video;

    /// <summary>Tools with a machine of their own.</summary>
    public TvcTools(Workspace workspace, IReadOnlyList<IProjectType> projectTypes, BuildOptions buildOptions)
        : this(workspace, projectTypes, _ => buildOptions, new TvcMachine(), null)
    {
    }

    /// <summary>Tools for the machine of a window.</summary>
    /// <param name="getBuildOptions">Called for each build, because the user can change the settings.</param>
    public TvcTools(Workspace workspace, IReadOnlyList<IProjectType> projectTypes, Func<IProjectType, BuildOptions> getBuildOptions, TvcMachine machine, IMachineHost? host)
    {
        _workspace = workspace;
        _projectTypes = projectTypes;
        _getBuildOptions = getBuildOptions;
        _machine = machine;
        _host = host;
        if (!machine.IsLive)
        {
            machine.Session.History.IsEnabled = true;
        }
    }

    /// <summary>The machine runs in real time and belongs to a window.</summary>
    public bool IsLive => _machine.IsLive;

    private TvcDebugger Debugger => _machine.Debugger;

    [McpServerTool(Name = "machine", Destructive = true)]
    [Description("Information about the emulated TVC, or resets it. power_on clears the memory and goes to the BASIC prompt (or starts an inserted cartridge); breakpoints stay.")]
    public Task<string> Machine(
        [Description("info, reset (the reset button), power_on, eject_cartridge, or for the machine of a window: pause, resume")] string action = "info",
        [Description("For power_on: ROM version 1.2, 2.1 or 2.2")] string? rom = null,
        [Description("For power_on: 32k, 64k, 64k_paging or 64k_plus")] string? model = null,
        [Description("For power_on: the CPU waits for the video memory as in the real machine, so programs run at their true, slower speed")] bool? clock_stretching = null,
        CancellationToken cancellationToken = default) => DoAsync(() =>
    {
        switch (action)
        {
            case "info":
                break;
            case "pause" or "resume" when !IsLive:
                throw new ArgumentException("Time only passes while a tool runs the machine here. Use run.");
            case "pause":
                _machine.Pause();
                break;
            case "resume":
                if (!_machine.Session.IsRunning)
                {
                    _machine.Session.Start();
                }

                break;
            case "reset":
                _machine.Reset();
                break;
            case "power_on" when IsLive && ((rom ?? model) is not null || clock_stretching is not null):
                throw new ArgumentException("The user chooses the ROM, the model and the timing of this machine. Leave them out.");
            case "power_on":
                _machine.Core.ClockStretchingEnabled = clock_stretching ?? _machine.Core.ClockStretchingEnabled;
                _machine.PowerOn(rom is null ? null : TvcMachine.ParseRom(rom), model is null ? null : TvcMachine.ParseModel(model));
                break;
            case "eject_cartridge":
                _machine.SetCartridge(null);
                break;
            default:
                throw new ArgumentException($"Unknown action '{action}'.");
        }

        if (action != "info")
        {
            _host?.OnMachineChanged(hasMoved: true);
        }

        string description = _host?.Description ?? $"{_machine.Core.Memory.CreateStatusSnapshot().HardwareVersion}, ROM {_machine.Rom}";

        return Task.FromResult($"""
                {description}, clock stretching {(_machine.Core.ClockStretchingEnabled ? "on" : "off")}
                Allowed folders: {string.Join(", ", _workspace.Folders)}
                {DescribeState()}
                """);
    }, cancellationToken);

    [McpServerTool(Name = "build")]
    [Description("Assembles a program with sjasmplus, or compiles a TVC BASIC 1.2 program to machine code. Give a .asm or .bas file or a .yateproj project, and source to write that file first. Returns errors with file and line, or the segments and labels (for BASIC: the lines and variables). Use load_program afterwards. Chapter 'Compiling BASIC programs' of the guide says what the compiler supports.")]
    public Task<string> Build(
        [Description("Path of the .asm, .bas or .yateproj file")] string path,
        [Description("If given, replaces the content of the .asm or .bas file before building")] string? source = null,
        CancellationToken cancellationToken = default) => DoAsync(async () =>
    {
        string file = _workspace.Resolve(path);
        if (source is not null)
        {
            if (!_projectTypes.Any(type => Path.GetExtension(type.DefaultMainFileName).Equals(Path.GetExtension(file), StringComparison.OrdinalIgnoreCase)))
            {
                throw new ArgumentException($"source can only be written to a {string.Join(" or ", _projectTypes.Select(type => Path.GetExtension(type.DefaultMainFileName)).Distinct())} file.");
            }

            _host?.CheckCanWrite(file);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            await File.WriteAllTextAsync(file, source, cancellationToken);
            _host?.OnFileWritten(file);
        }

        AsmProject project = ProjectFiles.Open(file, _projectTypes);
        foreach (string used in project.Files.Append(project.MainFile).Concat(project.IncludeDirectories).Append("build"))
        {
            _workspace.Resolve(project.ResolveAbsolute(used));
        }

        IProjectType projectType = _projectTypes.FirstOrDefault(type => type.Id == project.ProjectTypeId)
            ?? throw new ArgumentException($"Projects of type '{project.ProjectTypeId}' are not supported here.");
        BuildResult result = await BuildService.BuildAsync(project, projectType, _getBuildOptions(projectType), cancellationToken: cancellationToken);
        _build = result.Success ? result : null;

        return DescribeBuild(result);
    }, cancellationToken);

    [McpServerTool(Name = "load_program", Destructive = true)]
    [Description("Powers the TVC on and loads a program. Without a path it loads the last successful build, also a compiled BASIC program. Machine code is started like PRINT USR(entry) and stops at its first instruction; use run to go on. BASIC programs are started with RUN.")]
    public Task<string> LoadProgram(
        [Description("A .cas, .bas (plain text), .bin or .rom (cartridge) file. Leave out for the last build")] string? path = null,
        [Description("For .bin: load address, for example 1A00")] string? address = null,
        [Description("First instruction of machine code: address or symbol. Default: the start of the first segment")] string? entry = null,
        [Description("False only loads the program")] bool start = true,
        [Description("For a program built elsewhere, its debug file for source lines and symbols: SDCC's .noi, .cdb or .map (--debug), z88dk's .map (-debug -m), a sjasmplus listing (--lst), or the .debug.json the BASIC compiler writes beside its .cas")] string? debug_info = null,
        CancellationToken cancellationToken = default) => DoAsync(async () =>
    {
        IReadOnlyList<LoadSegment> segments;
        IDebugInfo? debugInfo = debug_info is null ? null : DebugFile.Load(_workspace.Resolve(debug_info));
        if (path is null)
        {
            BuildResult build = _build ?? throw new InvalidOperationException("There is no successful build yet.");
            segments = build.Segments;
            debugInfo = build.DebugInfo;
        }
        else
        {
            string file = _workspace.Resolve(path);
            switch (Path.GetExtension(file).ToLowerInvariant())
            {
                case ".bin":
                    if (address is null)
                    {
                        throw new ArgumentException("A .bin file needs an address.");
                    }

                    segments = [new LoadSegment(ParseAddress(address).Address, File.ReadAllBytes(file))];
                    break;
                case ".rom":
                    _machine.SetCartridge(File.ReadAllBytes(file));
                    _host?.OnMachineChanged(hasMoved: true);

                    return $"The cartridge is inserted.\n{DescribeState()}";
                case ".asm" or AsmProject.FileExtension:
                    throw new ArgumentException("Use build first, then load_program without a path.");
                default:
                    bool wasRunning = _machine.Pause();
                    _machine.PowerOn();
                    bool autoStart = _machine.LoadBasic(file);
                    if (debugInfo is not null)
                    {
                        _machine.Program.Attach(debugInfo);
                    }

                    _host?.OnMachineChanged(hasMoved: true);
                    if (wasRunning)
                    {
                        _machine.Session.Start();
                    }

                    if (start)
                    {
                        Debugger.ClearProfile();
                        await _machine.TypeAsync(KeyboardText.Parse("RUN\n"), 0, cancellationToken);
                    }

                    return $"The BASIC program is loaded{(start ? " and started" : $", autostart: {autoStart}")}.\n{DescribeState()}";
            }
        }

        if (segments.Count == 0)
        {
            throw new InvalidOperationException("The program has no code.");
        }

        _machine.Pause();
        _machine.PowerOn();
        if (debugInfo is BasicDebugInfo && !TvcBasicLines.IsSupported(_machine.Core.Memory))
        {
            throw new InvalidOperationException(
                IsLive ? "A compiled BASIC program needs the ROM of BASIC 1.2; ask the user to switch the machine to it." : "A compiled BASIC program needs the ROM of BASIC 1.2: use machine with action power_on and rom 1.2 first.");
        }

        _machine.LoadProgram(segments, debugInfo);
        _host?.OnMachineChanged(hasMoved: true);
        string loaded = $"Loaded {string.Join(", ", segments.Select(DescribeSegment))}.";
        if (!start)
        {
            return $"{loaded}\n{DescribeState()}";
        }

        ushort entryAddress = entry is null ? (ushort)segments[0].LoadAddress : ParseAddress(entry).Address;
        ulong before = _machine.Core.TotalTStates;
        DebugStop stop = _machine.StartProgram(entryAddress, cancellationToken);
        _host?.OnMachineChanged(hasMoved: true);

        return $"{loaded}\n{DescribeStop(stop, before)}";
    }, cancellationToken);

    [McpServerTool(Name = "run")]
    [Description("Runs until a breakpoint, an address or the time limit, and says why and where it stopped.")]
    public Task<string> Run(
        [Description("Time limit in frames, 50 per second")] int frames = 50,
        [Description("Stop before this address, symbol or source line")] string? until = null,
        CancellationToken cancellationToken = default) => DoAsync(async () =>
    {
        CheckFrames(frames);
        ulong before = _machine.Core.TotalTStates;
        DebugStop stop = until is null
            ? await _machine.RunAsync(frames, cancellationToken)
            : await _machine.RunToAsync(ParseAddress(until), frames, cancellationToken);

        return DescribeStop(stop, before);
    }, cancellationToken);

    [McpServerTool(Name = "step")]
    [Description("Steps by instruction or source line. into follows calls, over runs them, out runs until the current routine returns.")]
    public Task<string> Step(
        [Description("into, over or out")] string kind = "into",
        [Description("Number of steps")] int count = 1,
        [Description("True steps to the next line of the source instead of the next instruction")] bool line = false,
        [Description("Time limit in frames for each step")] int frames = 250,
        CancellationToken cancellationToken = default) => DoAsync(async () =>
    {
        CheckFrames(frames);
        CheckRange(count, 1, MaxSteps, nameof(count));
        StepKind step = kind switch
        {
            "into" => StepKind.Into,
            "over" => StepKind.Over,
            "out" => StepKind.Out,
            _ => throw new ArgumentException($"Unknown kind '{kind}'.")
        };
        ulong before = _machine.Core.TotalTStates;
        long busySince = Environment.TickCount64;
        DebugStop stop;
        do
        {
            busySince = await LetWindowReactAsync(busySince);
            stop = await _machine.StepAsync(step, line, frames, cancellationToken);
        }
        while (--count > 0 && stop.Reason == DebugStopReason.StepCompleted && !cancellationToken.IsCancellationRequested);

        _host?.OnMachineChanged(hasMoved: true);

        return DescribeStop(stop, before);
    }, cancellationToken);

    [McpServerTool(Name = "breakpoints")]
    [Description("Adds, lists and removes breakpoints and watchpoints. Conditions use registers, memory and symbols, for example: A == 0x20 && HL > table, or PC < 0x4000 to leave out the ROM. Numbers in conditions are decimal unless written 0x20, $20 or 20h.")]
    public Task<string> Breakpoints(
        [Description("list, add, remove, enable, disable, clear; condition (sets or clears the condition of breakpoint id) or ignore (it passes over its next 'ignore' hits)")] string action = "list",
        [Description("For add: execute, memory_read, memory_write, memory_access, port_read, port_write, interrupt or raster_line")] string kind = "execute",
        [Description("For execute and memory: address, symbol or source line")] string? address = null,
        [Description("For memory: number of bytes to watch")] int length = 1,
        [Description("For port_read and port_write: port in hex. For raster_line: line in decimal")] string? number = null,
        [Description("Only count hits when this is not 0")] string? condition = null,
        [Description("Do not stop for this many hits")] int ignore = 0,
        [Description("Write this to the log instead of stopping, for example: x is {HL} or {B:d}")] string? log = null,
        [Description("For add: only write each hit to the log (what, where, from which instruction, when) and run on")] bool trace = false,
        [Description("For remove, enable and disable: number of the breakpoint")] int id = 0,
        CancellationToken cancellationToken = default) => Do(() =>
    {
        switch (action)
        {
            case "list":
                break;
            case "add":
                Debugger.Add(CreateBreakpoint(kind, address, length, number, condition, ignore, log, trace));
                break;
            case "condition":
                CheckFound(Debugger.SetCondition(id, condition));
                break;
            case "ignore":
                CheckFound(Debugger.SetIgnores(id, ignore));
                break;
            case "remove":
                CheckFound(Debugger.Remove(id));
                break;
            case "enable" or "disable":
                CheckFound(Debugger.SetEnabled(id, action == "enable"));
                break;
            case "clear":
                Debugger.RemoveAll();
                break;
            default:
                throw new ArgumentException($"Unknown action '{action}'.");
        }

        if (action != "list")
        {
            _host?.OnMachineChanged(hasMoved: false);
        }

        return Debugger.Breakpoints.Count == 0
            ? "There are no breakpoints."
            : string.Join('\n', Debugger.Breakpoints.Select(DescribeBreakpoint));

        void CheckFound(bool found)
        {
            if (!found)
            {
                throw new ArgumentException($"There is no breakpoint {id}.");
            }
        }
    }, cancellationToken);

    [McpServerTool(Name = "registers")]
    [Description("Shows the CPU registers and flags, or changes some.")]
    public Task<string> Registers(
        [Description("Changes, for example: HL=1A00 A=20. Values are hex or symbols. Registers: AF BC DE HL IX IY SP PC, A F B C D E H L")] string? set = null,
        CancellationToken cancellationToken = default) => Do(() =>
    {
        if (set is not null && _machine.Session.IsRunning)
        {
            throw new InvalidOperationException("The machine is running. Pause it with the machine tool first.");
        }

        foreach (string change in (set ?? string.Empty).Split([' ', ','], StringSplitOptions.RemoveEmptyEntries))
        {
            string[] parts = change.Split('=');
            if (parts.Length != 2)
            {
                throw new FormatException($"'{change}' is not of the form HL=1A00.");
            }

            SetRegister(parts[0].ToUpperInvariant(), ParseAddress(parts[1]).Address);
        }

        if (set is not null)
        {
            _host?.OnMachineChanged(hasMoved: true);
        }

        Z80Registers r = _machine.Core.Cpu.Registers;

        return $"""
                {DescribeRegisters()}
                AF'={r._AF_:X4} BC'={r._BC_:X4} DE'={r._DE_:X4} HL'={r._HL_:X4} I={r.I:X2} R={r.R:X2} interrupts {(_machine.Core.Cpu.IFF1 != 0 ? "on" : "off")}{(_machine.Core.Cpu.Halted ? ", halted" : string.Empty)}
                """;
    }, cancellationToken);

    [McpServerTool(Name = "memory", Destructive = true)]
    [Description("Reads, writes or searches memory without side effects, as the CPU sees it now or in a bank (U0 to U3, VID0 to VID3, SYS, EXT, CART).")]
    public Task<string> Memory(
        [Description("read, write (RAM only) or search")] string action,
        [Description("First address, for example 1A00, VID0:0000, a symbol, or the register HL, IX, IY, SP or PC")] string address,
        [Description("Number of bytes to read or search")] int length = 128,
        [Description("For write and search: bytes in hex, such as 3E 41, or text in double quotes")] string? data = null,
        CancellationToken cancellationToken = default) => Do(() =>
    {
        TvcAddress first = ParseAddress(address);
        int available = (first.Bank is null ? 0x10000 : PortableTvcMemory.PageLength) - first.Address;
        switch (action)
        {
            case "read":
                CheckRange(length, 1, MaxMemoryRead, nameof(length));
                return DumpMemory(first, Math.Min(length, available));
            case "write":
                byte[] bytes = ParseData(data);
                if (bytes.Length > available)
                {
                    throw new ArgumentException("The data goes beyond the end of the memory.");
                }

                for (int i = 0; i < bytes.Length; i++)
                {
                    if (!_machine.Core.Memory.Poke(Offset(first, i), bytes[i]))
                    {
                        throw new InvalidOperationException($"{Offset(first, i)} is not RAM; {i} bytes were written.");
                    }
                }

                _host?.OnMachineChanged(hasMoved: false);

                return $"{bytes.Length} bytes written.";
            case "search":
                byte[] pattern = ParseData(data);
                byte[] searched = ReadMemory(first, Math.Clamp(length, 1, available));
                var found = new List<TvcAddress>();
                for (int i = 0; i <= searched.Length - pattern.Length && found.Count < MaxListedItems; i++)
                {
                    if (searched.AsSpan(i, pattern.Length).SequenceEqual(pattern))
                    {
                        found.Add(Offset(first, i));
                    }
                }

                return found.Count == 0 ? "Not found." : $"Found at {string.Join(", ", found)}.";
            default:
                throw new ArgumentException($"Unknown action '{action}'.");
        }
    }, cancellationToken);

    [McpServerTool(Name = "disassemble", ReadOnly = true)]
    [Description("Disassembles memory with labels, names of system calls and source lines.")]
    public Task<string> Disassemble(
        [Description("First address, symbol, source line, or the register HL, IX, IY, SP or PC. Default: the next instruction")] string? address = null,
        [Description("Number of instructions")] int count = 20,
        CancellationToken cancellationToken = default) => Do(() =>
    {
        CheckRange(count, 1, MaxDisassembly, nameof(count));
        ushort first = address is null ? _machine.Core.Cpu.Registers.PC : FindCpuAddress(ParseAddress(address));

        return string.Join('\n', Debugger.Disassembler.Disassemble(first, count).Select(line =>
            _machine.FindSource(line.Address) is { } source ? $"; {source}  {source.ReadText()}\n{line}" : line.ToString()));
    }, cancellationToken);

    [McpServerTool(Name = "screenshot")]
    [Description("The picture as a 640 x 288 PNG with the border, the video mode, the palette, and what has changed since the last screenshot. In the middle of a frame it shows the video memory as it is now.")]
    public Task<IEnumerable<ContentBlock>> TakeScreenshot(
        [Description("Also save the PNG to this file")] string? path = null,
        CancellationToken cancellationToken = default) => Do<IEnumerable<ContentBlock>>(() =>
    {
        Screenshot screenshot = Screenshot.Take(_machine.Core);
        byte[] png = screenshot.ToPng();
        Save(path, ".png", png);
        string text = $"{screenshot.Description}\n{screenshot.DescribeChanges(_lastScreenshot)}";
        _lastScreenshot = screenshot;

        return [new TextContentBlock { Text = text }, ImageContentBlock.FromBytes(png, "image/png")];
    }, cancellationToken);

    [McpServerTool(Name = "video")]
    [Description("Records the picture and sound into an MP4 file (H.264, AAC) while the machine runs, in the machine's time, for people to watch. start begins, stop writes the file, status tells how long it is. Uses ffmpeg if found, otherwise Windows' encoders.")]
    public Task<string> Video(
        [Description("start, stop or status")] string action = "status",
        [Description("The .mp4 file, for start")] string? path = null,
        CancellationToken cancellationToken = default) => GuardAsync(async () =>
    {
        switch (action)
        {
            case "start":
                if (_video is not null)
                {
                    throw new InvalidOperationException($"Already recording {_video.Path}; stop first.");
                }

                string file = _workspace.Resolve(path ?? throw new ArgumentException("Give the .mp4 file as path."));
                if (!Path.GetExtension(file).Equals(".mp4", StringComparison.OrdinalIgnoreCase))
                {
                    throw new ArgumentException("The file must be a .mp4 file.");
                }

                _video = VideoRecorder.Start(_machine.Session, file);
                return $"Recording {file} with {_video.EncoderName}. Run the machine, then stop.";
            case "stop":
                VideoRecorder video = _video ?? throw new InvalidOperationException("Nothing is being recorded.");
                _video = null;
                using (video)
                {
                    await Task.Run(video.Stop, cancellationToken).ConfigureAwait(false);
                }

                return $"Wrote {video.Path}: {video.Duration.TotalSeconds:0.0} s of the machine's time, {new FileInfo(video.Path).Length / 1024} KiB.";
            case "status":
                return _video is null
                    ? $"Not recording. It would use {VideoRecorder.DescribeEncoder()}."
                    : $"Recording {_video.Path}: {_video.Duration.TotalSeconds:0.0} s" + (_video.Error is { } error ? $"; the encoder failed: {error.Message}" : ".");
            default:
                throw new ArgumentException("action is start, stop or status.");
        }
    }, cancellationToken);

    [McpServerTool(Name = "screen_text", ReadOnly = true)]
    [Description("The 64 x 24 characters of BASIC's screen editor. Text that a program draws itself is only in the screenshot.")]
    public Task<string> ScreenText(CancellationToken cancellationToken = default) =>
        Do(() => string.Join('\n', _machine.ReadTextScreen()).TrimEnd('\n'), cancellationToken);

    [McpServerTool(Name = "type_text")]
    [Description("Types text on the TVC's keyboard, then runs some frames. A line feed is RETURN.")]
    public Task<string> TypeText(
        string text,
        [Description("Frames to run after the last key")] int frames = 10,
        CancellationToken cancellationToken = default) => DoAsync(() =>
    {
        CheckFrames(frames);
        CheckRange(text.Length, 1, MaxTypedKeys, "length of text");

        return TypeKeysAsync(KeyboardText.Parse(text), frames, cancellationToken);
    }, cancellationToken);

    [McpServerTool(Name = "press_keys")]
    [Description("Presses keys one after the other, then runs some frames. A letter without Shift is a small letter. Names: A, 7, Space, Return, Escape, Backspace, Insert, Lock, Up, Down, Left, Right, Fire (the built-in joystick's button), Shift+A, Ctrl+Escape.")]
    public Task<string> PressKeys(
        string[] keys,
        [Description("How many frames to hold each key")] int hold = 5,
        [Description("Frames to run after the last key")] int frames = 10,
        CancellationToken cancellationToken = default) => DoAsync(() =>
    {
        CheckFrames(frames);
        CheckRange(keys.Length, 1, MaxTypedKeys, "number of keys");
        CheckRange(hold, 1, MaxFrames / keys.Length, nameof(hold));

        return TypeKeysAsync(keys.Select(key => KeyboardText.ParseKey(key, hold)).ToArray(), frames, cancellationToken);
    }, cancellationToken);

    [McpServerTool(Name = "joystick")]
    [Description("Moves a joystick plugged into port 1 or 2, then runs some frames. It stays like that until the next call.")]
    public Task<string> Joystick(
        [Description("Any of up, down, left, right, fire, acceleration; empty to let go")] string[] directions,
        int port = 1,
        int frames = 10,
        CancellationToken cancellationToken = default) => DoAsync(async () =>
    {
        CheckRange(port, 1, 2, nameof(port));
        CheckFrames(frames);
        _machine.SetJoystick(port, directions);
        ulong before = _machine.Core.TotalTStates;

        DebugStop stop = await _machine.RunAsync(frames, cancellationToken);
        if (directions.Length == 0)
        {
            ReleaseJoysticks();
        }

        return DescribeStop(stop, before);
    }, cancellationToken);

    [McpServerTool(Name = "audio")]
    [Description("Analyses the sound since the program was started or since the last clear: loudness, and a list of notes with time, pitch and length. On request also a spectrogram picture, the writes to the sound ports, and the sound as WAV.")]
    public Task<IEnumerable<ContentBlock>> Audio(
        [Description("Only the last seconds; 0 for all, at most 120 are kept")] double seconds = 0,
        [Description("Add a spectrogram PNG")] bool spectrogram = false,
        [Description("Add the writes to the sound ports 04h to 06h, the most exact view of a music player")] bool registers = false,
        [Description("Add the sound itself as WAV, for models that can listen")] bool wav = false,
        [Description("Save the sound to this .wav file")] string? path = null,
        [Description("Start a new recording afterwards")] bool clear = false,
        CancellationToken cancellationToken = default) => GuardAsync<IEnumerable<ContentBlock>>(async () =>
    {
        (short[] samples, double start, SoundRegisterWrite[] writes) = _host is null
            ? CopySound(clear)
            : await _host.InvokeAsync(() => Task.FromResult(CopySound(clear)));
        int skipped = seconds > 0 ? (int)Math.Max(0, samples.Length - seconds * PortableTvcSound.DefaultSampleRate) : 0;
        samples = samples[skipped..];
        start += (double)skipped / PortableTvcSound.DefaultSampleRate;
        var content = new List<ContentBlock> { new TextContentBlock { Text = SoundReport.DescribeSound(samples, start, MaxListedItems) } };
        if (spectrogram && samples.Length > 0)
        {
            content.Add(new TextContentBlock { Text = SoundReport.DescribeSpectrogram(samples, start) });
            content.Add(ImageContentBlock.FromBytes(SoundAnalysis.DrawSpectrogram(samples), "image/png"));
        }

        if (registers)
        {
            content.Add(new TextContentBlock { Text = SoundReport.DescribeWrites(writes, start, MaxListedItems) });
        }

        if (path is not null || wav)
        {
            byte[] file = SoundRecorder.ToWav(samples);
            Save(path, ".wav", file);
            if (wav)
            {
                content.Add(AudioContentBlock.FromBytes(file, "audio/wav"));
            }
        }

        return content;
    }, cancellationToken);

    private (short[] Samples, double Start, SoundRegisterWrite[] Writes) CopySound(bool clear)
    {
        lock (_machine.Session.SyncRoot)
        {
            SoundRecorder sound = _machine.Sound;
            var copy = (sound.Samples.ToArray(), sound.StartTime, sound.Writes.ToArray());
            if (clear)
            {
                sound.Clear();
            }

            return copy;
        }
    }

    [McpServerTool(Name = "trace")]
    [Description("Remembers executed instructions. Call it with record first, then run, then call it without to see the newest ones, with the registers before each and the registers each changed (after 'changed'). 'interrupt' marks an instruction an interrupt followed.")]
    public Task<string> Trace(
        [Description("Start a new recording that keeps this many instructions, 0 switches it off")] int? record = null,
        [Description("Number of instructions to show")] int count = 50,
        CancellationToken cancellationToken = default) => Do(() =>
    {
        if (record is { } capacity)
        {
            CheckRange(capacity, 0, MaxTrace, nameof(record));
            Debugger.TraceCapacity = capacity;

            return capacity == 0 ? "The trace is off." : $"The last {capacity} instructions will be kept.";
        }

        CheckRange(count, 1, MaxDisassembly, nameof(count));
        if (Debugger.TraceCapacity == 0)
        {
            throw new InvalidOperationException("The trace is off. Call trace with record=1000, then run.");
        }

        IReadOnlyList<TraceEntry> trace = Debugger.GetTrace(count);
        TraceEntry next = Debugger.GetNextTraceEntry();

        return string.Join('\n', trace.Select((entry, i) => DescribeTraceEntry(entry, i + 1 < trace.Count ? trace[i + 1] : next)));
    }, cancellationToken);

    [McpServerTool(Name = "io_state", ReadOnly = true)]
    [Description("State of the hardware: memory paging, last port writes, CRTC registers, raster line, interrupts and sound.")]
    public Task<string> IoState(CancellationToken cancellationToken = default) => Do(() =>
    {
        PortableTvcCore core = _machine.Core;
        var memory = core.Memory.CreateStatusSnapshot();
        var crtc = core.Video.CreateM6845RegisterSnapshot();
        var ports = new[] { 0x00, 0x02, 0x03, 0x04, 0x05, 0x06, 0x0f, 0x60, 0x61, 0x62, 0x63 };
        byte Port(int port) => core.Ports.GetLastWrittenValue((ushort)port);

        return $"""
                Paging: 0000 {memory.Page0MappedName}, 4000 {memory.Page1MappedName}, 8000 {memory.Page2MappedName}, C000 {memory.Page3MappedName}
                Last port writes: {string.Join(' ', ports.Select(port => $"{port:X2}={Port(port):X2}"))}
                CRTC R0-R17: {Convert.ToHexString(crtc.Registers)}, selected R{crtc.RegisterAddress}
                Raster line: {core.Video.RasterLine}, frame {core.Video.FrameCounter}
                Interrupt waiting: {(core.Interrupt.IsInterruptActive() ? "yes" : "no")}
                Sound: {SoundReport.DescribePort(5, Port(5), Port(4), Port(5))}, {SoundReport.DescribePort(6, Port(6), Port(4), Port(5))}
                Video: {Screenshot.Take(core).Description}
                """;
    }, cancellationToken);

    [McpServerTool(Name = "symbols", ReadOnly = true)]
    [Description("Finds names of the loaded program and of the ROM, with their addresses.")]
    public Task<string> Symbols(
        [Description("Part of the name, or an address; everything if left out")] string filter = "",
        CancellationToken cancellationToken = default) => Do(() =>
    {
        ushort? address = TvcAddress.TryParse(filter, out TvcAddress parsed) && parsed.Bank is null ? parsed.Address : null;
        Symbol[] found = Debugger.Symbols.Symbols
            .Where(symbol => symbol.Name.Contains(filter, StringComparison.OrdinalIgnoreCase) || symbol.IsLabel && symbol.Address == address)
            .OrderBy(symbol => symbol.Source != ProgramDebugger.ProgramSymbols)
            .ToArray();
        string more = found.Length > MaxListedItems ? $"\nand {found.Length - MaxListedItems} more" : string.Empty;

        return found.Length == 0 ? "Nothing found." : string.Join('\n', found.Take(MaxListedItems).Select(DescribeSymbol)) + more;
    }, cancellationToken);

    [McpServerTool(Name = "basic_variables", ReadOnly = true)]
    [Description("The variables of the BASIC 1.2 program in memory with their values: of a program compiled with build, or of one the interpreter runs. Arrays show their sizes; ask for elements with names.")]
    public Task<string> BasicVariables(
        [Description("Only these, separated by spaces: A N$ B(2,3). Default: all variables")] string? names = null,
        CancellationToken cancellationToken = default) => Do(() =>
    {
        PortableTvcMemory memory = _machine.Core.Memory;
        if (!TvcBasicLines.IsSupported(memory))
        {
            throw new InvalidOperationException("The variables are read for BASIC 1.2 only, and this machine has another ROM.");
        }

        Func<ushort, byte> peek = TvcBasicVariables.RamReader(memory);
        BasicDebugInfo? compiled = _machine.Program.DebugInfo as BasicDebugInfo;
        IReadOnlyList<TvcBasicVariable> variables = compiled?.ReadVariables(peek) ?? TvcBasicVariables.Read(peek);
        int? interpretedLine = compiled?.OwnsVariables(peek) == true ? null : TvcBasicLines.GetCurrentLine(memory);
        string where = interpretedLine is not null ? $"The interpreter runs line {interpretedLine}."
            : compiled is not null ? compiled.FindLine(_machine.Core.Cpu.Registers.PC) is { } line ? $"The compiled program is in line {line.Number}." : "The compiled program is loaded; the CPU is not in its lines."
            : "The interpreter runs no program.";
        if (!string.IsNullOrWhiteSpace(names))
        {
            return where + "\n" + string.Join('\n', SplitNames(names).Select(name => $"{name.ToUpperInvariant()} = {TvcBasicVariables.Evaluate(peek, variables, name)}"));
        }

        string missing = compiled is null || interpretedLine is not null ? string.Empty : string.Join(' ', compiled.Variables
            .Where(v => TvcBasicVariables.Find(variables, v.Name) is null).Select(v => v.SymbolName));
        string list = variables.Count == 0 ? "No variables yet." : string.Join('\n', variables.Take(MaxListedItems).Select(v =>
            $"{v.Name}{(v.IsArray ? "()" : string.Empty)} = {TvcBasicVariables.Format(peek, v)}"));

        return $"{where}\n{list}{(missing.Length > 0 ? $"\nNot made yet (DIM has not run): {missing}" : string.Empty)}";
    }, cancellationToken);

    /// <summary>Names separated by spaces or commas outside parentheses: <c>A, B(1,2) N$</c>.</summary>
    private static IEnumerable<string> SplitNames(string names)
    {
        var name = new StringBuilder();
        int depth = 0;
        foreach (char c in names)
        {
            depth += c == '(' ? 1 : c == ')' ? -1 : 0;
            if (depth == 0 && c is ' ' or ',' or ';')
            {
                if (name.Length > 0)
                {
                    yield return name.ToString();
                    name.Clear();
                }
            }
            else
            {
                name.Append(c);
            }
        }

        if (name.Length > 0)
        {
            yield return name.ToString();
        }
    }

    [McpServerTool(Name = "guide", ReadOnly = true)]
    [Description("The programming guide of the TVC: quick start, Z80, sjasmplus, memory map, ports, video, sound, ROM calls, and the BASIC compiler. Without parameters it lists the chapters with the numbers to use here; headings inside the text have other numbers.")]
    public Task<string> Guide(
        [Description("Number of a chapter")] int? chapter = null,
        [Description("Lists the lines with this text instead")] string? search = null,
        CancellationToken cancellationToken = default) => Do(() =>
    {
        if (search is not null)
        {
            string[] lines = TvcGuide.Search(search).Take(MaxListedItems).ToArray();

            return lines.Length == 0 ? "Nothing found." : string.Join('\n', lines);
        }

        if (chapter is not { } number)
        {
            return TvcGuide.Contents;
        }

        CheckRange(number, 1, TvcGuide.Chapters.Count, nameof(chapter));

        return TvcGuide.Chapters[number - 1].Text;
    }, cancellationToken);

    public void Dispose()
    {
        ReleaseJoysticks();
        _video?.Dispose();
        _machine.Dispose();
    }

    /// <summary>Lets go of what a call holds, and gives the joysticks back to the user of the window.</summary>
    public void ReleaseJoysticks()
    {
        if (_host is not null && _machine.ReleaseJoysticks())
        {
            _host.RestoreJoysticks();
        }
    }

    /// <summary>For a loop on the thread of the window.</summary>
    /// <returns>Since when the window has been waiting.</returns>
    private async Task<long> LetWindowReactAsync(long busySince)
    {
        if (_host is null || Environment.TickCount64 - busySince <= MaxBusyMilliseconds)
        {
            return busySince;
        }

        await Task.Delay(1, CancellationToken.None);

        return Environment.TickCount64;
    }

    /// <summary>For what only takes a moment: the machine does not run on meanwhile.</summary>
    private Task<T> Do<T>(Func<T> action, CancellationToken cancellationToken) => DoAsync(
        () =>
        {
            lock (_machine.Session.SyncRoot)
            {
                return Task.FromResult(action());
            }
        },
        cancellationToken);

    /// <summary>For what runs the machine, stops it or takes longer. It has to lock the machine itself where it reads it.</summary>
    private Task<T> DoAsync<T>(Func<Task<T>> action, CancellationToken cancellationToken) =>
        GuardAsync(() => _host is null ? action() : _host.InvokeAsync(action), cancellationToken);

    private async Task<T> GuardAsync<T>(Func<Task<T>> action, CancellationToken cancellationToken)
    {
        await _lock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await action().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException or InvalidOperationException or IOException
                                       or UnauthorizedAccessException or InvalidDataException or NotSupportedException or System.Xml.XmlException)
        {
            throw new McpException(ex.Message, ex);
        }
        finally
        {
            _lock.Release();
        }
    }

    private static string DescribeBuild(BuildResult result)
    {
        var text = new StringBuilder(result.Summary);
        foreach (Diagnostic diagnostic in result.Diagnostics)
        {
            string place = diagnostic.File is null ? string.Empty : diagnostic.Line > 0 ? $"{diagnostic.File}({diagnostic.Line}): " : $"{diagnostic.File}: ";
            text.Append($"\n{place}{diagnostic.Severity.ToString().ToLowerInvariant()}: {diagnostic.Message}");
        }

        if (result.Success)
        {
            text.Append($"\nSegments: {string.Join(", ", result.Segments.Select(DescribeSegment))}");
            if (result.DebugInfo is BasicDebugInfo basic)
            {
                text.Append($"\nLines (BASIC line=address): {string.Join(' ', basic.Lines.Take(MaxListedItems).Select(line => $"{line.Number}={line.Address:X4}"))}");
                text.Append($"\nVariables: {(basic.Variables.Count == 0 ? "none" : string.Join(' ', basic.Variables.Select(v => v.SymbolName)))}");
                text.Append("\nBreakpoints take a line of the .bas file (main.bas:3) or a BASIC line as L30; basic_variables reads the variables.");
                return text.ToString();
            }

            string[] labels = (result.DebugInfo?.Symbols ?? new Dictionary<string, int>())
                .Where(symbol => result.DebugInfo!.IsLabel(symbol.Key))
                .OrderBy(symbol => symbol.Value)
                .Select(symbol => $"{symbol.Key}={symbol.Value:X4}")
                .ToArray();
            text.Append($"\nLabels: {string.Join(' ', labels.Take(MaxListedItems))}{(labels.Length > MaxListedItems ? " ..." : string.Empty)}");
        }

        return text.ToString();
    }

    private static string DescribeSegment(LoadSegment segment) =>
        $"{segment.LoadAddress:X4}-{segment.LoadAddress + segment.Data.Length - 1:X4} ({segment.Data.Length} bytes)";

    private static string DescribeSymbol(Symbol symbol)
    {
        string home = symbol.Home is { } bank ? $" ({bank})" : string.Empty;
        string constant = symbol.IsLabel ? string.Empty : ", constant";
        string comment = symbol.Comment.Length > 0 ? $": {symbol.Comment}" : string.Empty;

        return $"{symbol.Name} = {symbol.Address:X4}{home}{constant}, {symbol.Source}{comment}";
    }

    private Breakpoint CreateBreakpoint(
        string kind, string? address, int length, string? number, string? condition, int ignore, string? log, bool trace)
    {
        if (!Enum.TryParse(kind.Replace("_", string.Empty), ignoreCase: true, out BreakpointKind parsed) || !Enum.IsDefined(parsed) || int.TryParse(kind, out _))
        {
            throw new ArgumentException($"Unknown kind '{kind}'.");
        }

        bool needsAddress = parsed <= BreakpointKind.MemoryAccess;
        bool needsNumber = parsed is BreakpointKind.PortRead or BreakpointKind.PortWrite or BreakpointKind.RasterLine;
        if (needsAddress && address is null || needsNumber && number is null)
        {
            throw new ArgumentException($"{kind} needs {(needsAddress ? "an address" : "a number")}.");
        }

        return new Breakpoint
        {
            Kind = parsed,
            Address = needsAddress ? ParseAddress(address!) : default,
            Length = length,
            Number = !needsNumber ? 0 : parsed == BreakpointKind.RasterLine ? int.Parse(number!, CultureInfo.InvariantCulture) : ParsePort(number!),
            Condition = condition,
            IgnoreCount = ignore,
            LogMessage = log,
            Trace = trace,
        };
    }

    private string DescribeBreakpoint(Breakpoint breakpoint)
    {
        string source = breakpoint.Kind == BreakpointKind.Execute && breakpoint.Address.Bank is null &&
                        _machine.FindSource(breakpoint.Address.Address) is { } line ? $" ({line})" : string.Empty;
        string log = breakpoint.Stops ? string.Empty : breakpoint.LogMessage is null ? ", trace" : ", only logs";
        string enabled = breakpoint.Enabled ? string.Empty : ", disabled";
        string ignores = breakpoint.IgnoresLeft > 0 ? $", passes over the next {breakpoint.IgnoresLeft}" : string.Empty;

        return $"{breakpoint.Id}: {breakpoint}{source}, {breakpoint.HitCount} hits{ignores}{log}{enabled}";
    }

    private async Task<string> TypeKeysAsync(IReadOnlyList<TypedKey> keys, int frames, CancellationToken cancellationToken)
    {
        ulong before = _machine.Core.TotalTStates;
        DebugStop stop = await _machine.TypeAsync(keys, frames, cancellationToken);

        string unfinished = _machine.Session.IsTyping ? "\nThe typing is not finished: the last key is still held down, or more keys follow, when the machine runs on." : string.Empty;

        return DescribeStop(stop, before) + unfinished;
    }

    private string DescribeStop(DebugStop stop, ulong before) => DescribeStop(stop, (long)(stop.TotalTStates - before));

    private string DescribeStop(DebugStop stop, long tStates)
    {
        string reason = stop.Reason switch
        {
            DebugStopReason.Breakpoint => $"Stopped by breakpoint {stop.Breakpoint!.Id}: {stop.Breakpoint}",
            DebugStopReason.StepCompleted => "Step completed",
            DebugStopReason.AddressReached => "Address reached",
            DebugStopReason.LimitReached => "Time limit reached",
            DebugStopReason.HistoryStart => "At the start of the history",
            _ => IsLive ? "Interrupted: the user or the client stopped it" : "Cancelled"
        };
        if (stop.Access is { } access)
        {
            bool isPort = access.Kind is BreakpointKind.PortRead or BreakpointKind.PortWrite;
            bool isWrite = access.Kind is BreakpointKind.PortWrite or BreakpointKind.MemoryWrite;
            string place = isPort ? $"port {access.Address & 0xff:X2}" : $"{access.Address:X4}";
            reason += $". The instruction at {stop.InstructionAddress:X4} {(isWrite ? "wrote" : "read")} {access.Value:X2} at {place}";
        }

        double frames = (double)Math.Abs(tStates) / TvcMachine.TStatesPerFrame;
        string direction = tStates < 0 ? "Went back" : "Ran";
        var text = new StringBuilder(string.Create(CultureInfo.InvariantCulture, $"{reason}. {direction} {Math.Abs(tStates)} T-states ({frames:0.0} frames).\n"));
        text.Append(DescribeState());
        lock (_machine.Session.SyncRoot)
        {
            if (Debugger.Log.Count > 0)
            {
                text.Append($"\nLog:\n{string.Join('\n', Debugger.Log.TakeLast(MaxListedItems))}");
                Debugger.ClearLog();
            }
        }

        return text.ToString();
    }

    private string DescribeState()
    {
        lock (_machine.Session.SyncRoot)
        {
            return IsLive
                ? $"The machine {(_machine.Session.IsRunning ? "runs on in real time" : "stands still")}.\n{DescribeNext()}"
                : DescribeNext();
        }
    }

    private string DescribeNext()
    {
        ushort pc = _machine.Core.Cpu.Registers.PC;
        string source = _machine.FindSource(pc) is { } line ? $"\n{line}  {line.ReadText()}" : string.Empty;

        return $"Next: {Debugger.Disassembler.Disassemble(pc)}{source}\n{DescribeRegisters()}";
    }

    private string DescribeRegisters()
    {
        Z80Registers r = _machine.Core.Cpu.Registers;
        string flags = string.Concat("SZ5H3PNC".Select((name, i) => (r.F & (0x80 >> i)) != 0 ? name : '-'));

        return $"PC={r.PC:X4} SP={r.SP:X4} AF={r.AF:X4} BC={r.BC:X4} DE={r.DE:X4} HL={r.HL:X4} IX={r.IX:X4} IY={r.IY:X4} flags {flags}";
    }

    private string DescribeTraceEntry(TraceEntry entry, TraceEntry after)
    {
        // The entry has only the bytes of the instruction, and the memory may have changed since then.
        DisassemblyLine line = Debugger.Disassembler.Disassemble(entry.PC);
        byte[] bytes = BitConverter.GetBytes(entry.Bytes);
        int compared = Math.Min(bytes.Length, line.Bytes.Length);
        bool same = _machine.Core.Memory.Locate(entry.PC) == entry.Location &&
                    line.Bytes.AsSpan(0, compared).SequenceEqual(bytes.AsSpan(0, compared));
        string text = same ? line.Text : $"{Convert.ToHexString(bytes)} (replaced since)";

        IReadOnlyList<string> changes = TraceEntry.GetChanges(entry, after);

        return $"{entry.TStates} {entry.PC:X4} {entry.Location,-8} {text,-24} AF={entry.AF:X4} BC={entry.BC:X4} DE={entry.DE:X4} HL={entry.HL:X4} IX={entry.IX:X4} IY={entry.IY:X4} SP={entry.SP:X4}" +
               (changes.Count > 0 ? $" changed {string.Join(' ', changes)}" : string.Empty) +
               (after.Interrupts != entry.Interrupts ? " interrupt" : string.Empty);
    }

    private string DumpMemory(TvcAddress first, int length)
    {
        const int RowLength = 16;
        var rows = new List<string>();
        byte[] bytes = ReadMemory(first, length);
        for (int row = 0; row < length; row += RowLength)
        {
            byte[] values = bytes[row..Math.Min(row + RowLength, length)];
            string hex = string.Join(' ', values.Select(value => value.ToString("X2")));
            string characters = string.Concat(values.Select(value => value is >= 0x20 and < 0x7f ? (char)value : '.'));
            rows.Add($"{Offset(first, row)}  {hex,-47}  {characters}");
        }

        return string.Join('\n', rows);
    }

    private byte[] ReadMemory(TvcAddress first, int length)
    {
        var bytes = new byte[length];
        for (int i = 0; i < length; i++)
        {
            bytes[i] = _machine.Core.Memory.Peek(Offset(first, i));
        }

        return bytes;
    }

    private static TvcAddress Offset(TvcAddress address, int offset) => address with { Address = (ushort)(address.Address + offset) };

    /// <summary>The disassembler follows the CPU's view, so a banked address has to be visible in it.</summary>
    private ushort FindCpuAddress(TvcAddress address)
    {
        if (address.Bank is null)
        {
            return address.Address;
        }

        for (int page = 0; page < 0x10000; page += PortableTvcMemory.PageLength)
        {
            var candidate = (ushort)(page + address.Address);
            if (_machine.Core.Memory.Locate(candidate) == address)
            {
                return candidate;
            }
        }

        throw new InvalidOperationException($"{address} is not visible to the CPU now, so it cannot be disassembled. The memory tool can read it.");
    }

    private void SetRegister(string name, ushort value)
    {
        Z80Registers r = _machine.Core.Cpu.Registers;
        if (name.Length == 1 && value > 0xff)
        {
            throw new ArgumentException($"{value:X} does not fit into {name}.");
        }

        switch (name)
        {
            case "AF": r.AF = value; break;
            case "BC": r.BC = value; break;
            case "DE": r.DE = value; break;
            case "HL": r.HL = value; break;
            case "IX": r.IX = value; break;
            case "IY": r.IY = value; break;
            case "SP": r.SP = value; break;
            case "PC": r.PC = value; break;
            case "A": r.A = (byte)value; break;
            case "F": r.F = (byte)value; break;
            case "B": r.B = (byte)value; break;
            case "C": r.C = (byte)value; break;
            case "D": r.D = (byte)value; break;
            case "E": r.E = (byte)value; break;
            case "H": r.H = (byte)value; break;
            case "L": r.L = (byte)value; break;
            default: throw new ArgumentException($"Unknown register '{name}'.");
        }
    }

    /// <summary>BC and DE are left out because they are hex numbers too.</summary>
    private TvcAddress ParseAddress(string text)
    {
        Z80Registers r = _machine.Core.Cpu.Registers;

        return text.Trim().ToUpperInvariant() switch
        {
            "HL" => new TvcAddress(r.HL),
            "IX" => new TvcAddress(r.IX),
            "IY" => new TvcAddress(r.IY),
            "SP" => new TvcAddress(r.SP),
            "PC" => new TvcAddress(r.PC),
            _ => _machine.ParseAddress(text)
        };
    }

    private static int ParsePort(string text) =>
        TvcAddress.TryParse(text.TrimEnd('h', 'H'), out TvcAddress port) && port.Bank is null && port.Address <= 0xff
            ? port.Address
            : throw new FormatException($"'{text}' is not a port from 00 to FF.");

    private static byte[] ParseData(string? data)
    {
        if (string.IsNullOrWhiteSpace(data))
        {
            throw new ArgumentException("data is missing.");
        }

        string trimmed = data.Trim();

        return trimmed.Length > 2 && trimmed[0] == '"' && trimmed[^1] == '"'
            ? Encoding.ASCII.GetBytes(trimmed[1..^1])
            : Convert.FromHexString(string.Concat(trimmed.Where(c => !char.IsWhiteSpace(c) && c != ',')));
    }

    private static void CheckFrames(int frames) => CheckRange(frames, 0, MaxFrames, nameof(frames));

    private static void CheckRange(int value, int min, int max, string name)
    {
        if (value < min || value > max)
        {
            throw new ArgumentException($"The {name} must be {min} to {max}.");
        }
    }

    /// <summary>The extension is fixed so that a capture cannot replace a source or a program.</summary>
    private void Save(string? path, string extension, byte[] data)
    {
        if (path is null)
        {
            return;
        }

        string file = _workspace.Resolve(path);
        if (!Path.GetExtension(file).Equals(extension, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException($"The file must be a {extension} file.");
        }

        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllBytes(file, data);
    }
}
