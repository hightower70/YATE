using System.Text;
using ModelContextProtocol.Server;
using YATE.Automation;
using YATE.Automation.Building;
using YATE.Automation.Capture;
using YATE.Automation.Debugging;
using YATE.Automation.Mcp;
using YATE.Automation.Remote;
using YATE.Cli;
using YATE.Core.Emulation;
using YATE.Core.Emulation.Debugging;
using YATE.Core.Emulation.Files;
using YATE.Core.Emulation.States;
using YATE.Ide.Contracts;
using YATE.Ide.Plugin.Sjasmplus;
using YATE.Ide.Plugin.TvcBasic;

const int Ok = 0;
const int BuildFailed = 1;
const int WrongUsage = 2;
const int CannotRun = 3;
const int NotReached = 4;
const int MaxNotes = 1000;
const int MaxProfileEntries = 20;
const string SjasmplusVariable = "YATE_SJASMPLUS";
const string Usage =
    """
    yate build <file> [options]     Assembles a .asm file or a .yateproj project, or compiles a TVC BASIC 1.2 program
                                    (.bas) to machine code, into the folder build beside it.
    yate run <file> [options]       Runs a .asm, .yateproj, .bin, .cas, .bas or .rom file, a tape (.wav, .ttp) or a saved
                                    state (.tvcstate, WinTVC's .tvs) without a window.
    yate mcp [options]              Offers the emulator to a language model (Model Context Protocol on stdin and stdout).
    yate debug [file] [options]     Runs the machine in real time, without a window, for debuggers: gdb, DeZog in VS Code,
                                    or the text monitor over telnet or netcat. Takes the files and options of run.

    Options for all:
      --sjasmplus <path>    The assembler. Default: the environment variable YATE_SJASMPLUS, else sjasmplus on the PATH.

    run:
      --frames <n>          Emulated time in frames, 50 per second. Default: 250.
      --until <address>     Stop at a hex address, a symbol or a line such as main.asm:12. Exit code 4 if it is not reached.
      --type <text>         Type this after the start; \n is RETURN.
      --address <hex>       Load address of a .bin file.
      --entry <address>     First instruction of machine code. Default: the start of the program.
      --rom <1.2|2.1|2.2>   ROM version. Default: 2.2.
      --model <name>        32k, 64k, 64k_paging or 64k_plus. Default: 64k.
      --cassette <folder>   LOAD and SAVE use the CAS files of this folder. Without it a program can only load files beside it.
      --debug-info <file>   Source lines and symbols of a program built elsewhere: SDCC's .noi, .cdb or .map (--debug),
                            z88dk's .map (-debug -m), or a sjasmplus listing (--lst).
      --clock-stretching    The CPU waits for the video memory, as in the real machine.
      --profile             Print the routines that took the most time.
      --profile-by <what>   The same for routine, line (of the source), basic (BASIC lines; --rom 1.2) or instruction.
      --profile-order <o>   Sort by self (default) or total, the time with everything that was called.
      --profile-calls <name>
                            Print who calls a routine and what it calls.
      --profile-csv <file>  Save everything that was measured, for a spreadsheet.
      --save-state <file>   Save the machine at the end, to go on from there with yate run.
      --screenshot <png>    Save the picture at the end.
      --wav <wav>           Save the sound.
      --video <mp4>         Record the run as an MP4 video (H.264 and AAC), in the machine's time.
      --encoder <name>      auto (default: ffmpeg if found, else Windows' own encoders), ffmpeg or windows.
      --ffmpeg <file>       The ffmpeg to use; otherwise YATE_FFMPEG, beside yate, or the PATH.
      --text                Print the text screen at the end.
      --notes               Print the notes that were heard.

    debug:
      --monitor             The text monitor on 127.0.0.1:6580 (VICE's commands; help lists them).
      --gdb                 The GDB stub on 127.0.0.1:6583, for gdb, DeZog's gdb remote, Ghidra or IDA.
      --dezog               The DZRP server on 127.0.0.1:6582, for DeZog's dzrp remote.
      --monitor-port <n>, --gdb-port <n>, --dezog-port <n>
                            Another port; 0 takes a free one. The servers take connections from this computer only.
      --commands <file>     Monitor commands to run first, one per line. A command that runs the machine waits for its stop.
      --console             Monitor commands from stdin.
      A program (.asm, .yateproj, .bin) waits at its first instruction; anything else runs. quit ends the program.

    mcp:
      --folder <path>       A folder the model may use, can be given several times. Default: the current folder.
      --allow-commands      Let projects run commands on this computer. Without it, build commands and the assembler's
                            directives that start programs or write files are refused. The assembler can still read any
                            file a source includes.

    Exit codes: 0 done, 1 build failed, 2 wrong usage, 3 cannot load or run, 4 --until not reached.
    """;

Console.OutputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
using var cancellation = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    cancellation.Cancel();
};

try
{
    string[] rest = args.Skip(1).ToArray();
    switch (args.FirstOrDefault())
    {
        case "build":
            return await BuildAsync(rest);
        case "run":
            return await RunAsync(rest);
        case "mcp":
            return await ServeAsync(rest);
        case "debug":
            return await DebugAsync(rest);
        case null or "help" or "--help" or "-h":
            Console.WriteLine(Usage);
            return args.Length == 0 ? WrongUsage : Ok;
        default:
            throw new UsageException($"Unknown command '{args[0]}'.");
    }
}
catch (UsageException ex)
{
    Console.Error.WriteLine($"{ex.Message} Try yate --help.");
    return WrongUsage;
}
catch (OperationCanceledException)
{
    Console.Error.WriteLine("Cancelled.");
    return CannotRun;
}
catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException
                               or NotSupportedException or FormatException or ArgumentException or System.Xml.XmlException)
{
    Console.Error.WriteLine(ex.Message);
    return CannotRun;
}

async Task<int> BuildAsync(string[] arguments)
{
    var options = new CommandLine(arguments, ["--sjasmplus"], []);
    BuildResult result = await BuildFileAsync(options);

    return result.Success ? Ok : BuildFailed;
}

async Task<int> RunAsync(string[] arguments)
{
    var options = new CommandLine(
        arguments,
        ["--sjasmplus", "--frames", "--until", "--type", "--address", "--entry", "--rom", "--model", "--screenshot", "--wav", "--save-state", "--cassette", "--debug-info", "--video", "--encoder", "--ffmpeg",
         "--profile-by", "--profile-order", "--profile-calls", "--profile-csv"],
        ["--text", "--notes", "--clock-stretching", "--profile"]);
    int frames = options.GetNumber("--frames", 250);
    VideoEncoderKind encoder = options.Get("--encoder") switch
    {
        null or "auto" => VideoEncoderKind.Automatic,
        "ffmpeg" => VideoEncoderKind.Ffmpeg,
        "windows" => VideoEncoderKind.Windows,
        { } other => throw new UsageException($"--encoder is auto, ffmpeg or windows, not {other}.")
    };
    ProfileGrouping profileBy = GetChoice<ProfileGrouping>(options, "--profile-by");
    ProfileOrder profileOrder = GetChoice<ProfileOrder>(options, "--profile-order");
    using TvcMachine? machine = await CreateMachineAsync(options, options.RequiredFile);
    if (machine is null)
    {
        return BuildFailed;
    }

    machine.Debugger.IsProfiling = Measures(options);

    using VideoRecorder? video = options.Get("--video") is { } mp4
        ? VideoRecorder.Start(machine.Session, mp4, encoder, options.Get("--ffmpeg"))
        : null;

    // Typed keys go in while the machine runs, so --until also works during them.
    machine.Session.TypeKeys(KeyboardText.Parse((options.Get("--type") ?? string.Empty).Replace("\\n", "\n")));
    DebugStop stop = options.Get("--until") is { } until
        ? machine.Session.RunTo(machine.ParseAddress(until), (ulong)frames * TvcMachine.TStatesPerFrame, cancellation.Token)
        : machine.Session.RunFrames(frames, cancellation.Token);
    cancellation.Token.ThrowIfCancellationRequested();
    if (video is not null)
    {
        video.Stop();
        Console.WriteLine($"{video.Path}: {video.Duration.TotalSeconds:0.0} s, {video.EncoderName}");
    }

    if (options.Get("--screenshot") is { } picture)
    {
        File.WriteAllBytes(picture, Screenshot.Take(machine.Core).ToPng());
    }

    short[] sound = machine.Sound.Samples.ToArray();
    if (options.Get("--wav") is { } wav)
    {
        File.WriteAllBytes(wav, SoundRecorder.ToWav(sound));
    }

    if (options.Has("--text"))
    {
        Console.WriteLine(string.Join('\n', machine.ReadTextScreen()).TrimEnd('\n'));
    }

    if (options.Has("--notes"))
    {
        Console.WriteLine(SoundReport.DescribeSound(sound, machine.Sound.StartTime, MaxNotes));
    }

    if (PrintsProfile(options))
    {
        Console.WriteLine(machine.Program.Profile.Describe(profileBy, MaxProfileEntries, profileOrder));
    }

    if (options.Get("--profile-calls") is { } routine)
    {
        Console.WriteLine(machine.Program.Profile.DescribeCalls(routine));
    }

    if (options.Get("--profile-csv") is { } csv)
    {
        File.WriteAllText(csv, machine.Program.Profile.ToCsv(profileBy));
    }

    if (options.Get("--save-state") is { } state)
    {
        File.WriteAllBytes(state, machine.Session.SaveState());
    }

    if (options.Has("--until") && stop.Reason != DebugStopReason.AddressReached)
    {
        Console.Error.WriteLine($"{options.Get("--until")} was not reached; the machine is at {stop.ProgramCounter:X4}.");
        return NotReached;
    }

    return Ok;
}

static bool PrintsProfile(CommandLine options) => options.Has("--profile") || options.Has("--profile-by") || options.Has("--profile-order");

static bool Measures(CommandLine options) => PrintsProfile(options) || options.Has("--profile-calls") || options.Has("--profile-csv");

static T GetChoice<T>(CommandLine options, string name)
    where T : struct, Enum
{
    if (options.Get(name) is not { } text)
    {
        return default;
    }

    return Enum.GetNames<T>().Contains(text, StringComparer.OrdinalIgnoreCase)
        ? Enum.Parse<T>(text, ignoreCase: true)
        : throw new UsageException($"{name} is {string.Join(", ", Enum.GetNames<T>()).ToLowerInvariant()}, not {text}.");
}

async Task<int> DebugAsync(string[] arguments)
{
    var options = new CommandLine(
        arguments,
        ["--sjasmplus", "--address", "--entry", "--rom", "--model", "--cassette", "--debug-info", "--monitor-port", "--gdb-port", "--dezog-port", "--commands"],
        ["--clock-stretching", "--monitor", "--gdb", "--dezog", "--console"]);
    var ports = new List<(RemoteProtocol Protocol, int Port)>();
    foreach ((RemoteProtocol protocol, string name) in (ReadOnlySpan<(RemoteProtocol, string)>)[(RemoteProtocol.Monitor, "--monitor"), (RemoteProtocol.Gdb, "--gdb"), (RemoteProtocol.Dzrp, "--dezog")])
    {
        if (options.Has(name) || options.Has(name + "-port"))
        {
            int port = options.GetNumber(name + "-port", RemoteDebugServer.DefaultPort(protocol));
            ports.Add((protocol, port <= ushort.MaxValue ? port : throw new UsageException($"{name}-port must be at most 65535.")));
        }
    }

    if (ports.Count == 0 && !options.Has("--console") && !options.Has("--commands"))
    {
        throw new UsageException("Choose at least one of --monitor, --gdb, --dezog, --console or --commands.");
    }

    using TvcMachine? machine = await CreateMachineAsync(options, options.File);
    if (machine is null)
    {
        return BuildFailed;
    }

    machine.Session.History.IsEnabled = true;
    using var remote = new RemoteMachine(machine, null);
    var quit = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
    remote.QuitRequested += code => quit.TrySetResult(code);
    await using var cancelled = cancellation.Token.Register(() => quit.TrySetResult(Ok));
    var servers = new List<RemoteDebugServer>();
    try
    {
        foreach ((RemoteProtocol protocol, int port) in ports)
        {
            servers.Add(new RemoteDebugServer(protocol, port, remote));
            Console.Error.WriteLine($"The {RemoteDebugServer.Name(protocol)} listens on 127.0.0.1:{servers[^1].Port}.");
        }

        if (machine.Program.DebugInfo is null && Path.GetExtension(options.File ?? string.Empty).ToLowerInvariant() != ".bin")
        {
            machine.Session.Start();
        }
        else
        {
            Console.Error.WriteLine($"The program waits at {machine.Core.Cpu.Registers.PC:X4}.");
        }

        var monitor = new RemoteMonitor(remote);
        if (options.Get("--commands") is { } script)
        {
            await RunScriptAsync(monitor, File.ReadAllLines(script), quit.Task);
        }

        if (options.Has("--console") && !quit.Task.IsCompleted)
        {
            Console.Write(await monitor.ExecuteAsync(string.Empty));
            await RunConsoleAsync(monitor, quit.Task);
        }

        return ports.Count == 0 ? Ok : await quit.Task;
    }
    finally
    {
        foreach (RemoteDebugServer server in servers)
        {
            await server.DisposeAsync();
        }

        machine.Session.Stop();
    }
}

/// <summary>Runs monitor commands one after the other; one that lets the machine run waits for its stop.</summary>
static async Task RunScriptAsync(RemoteMonitor monitor, IEnumerable<string> lines, Task quit)
{
    foreach (string line in lines)
    {
        Console.WriteLine(line);
        Console.Write(await monitor.ExecuteAsync(line));
        while (monitor.IsWaiting && !quit.IsCompleted)
        {
            await Task.WhenAny(quit, Task.Delay(20));
            Console.Write(await monitor.PollAsync());
        }

        if (monitor.HasQuit || quit.IsCompleted)
        {
            return;
        }
    }
}

/// <summary>Monitor commands from stdin. A command while the machine runs stops it, as in VICE.</summary>
static async Task RunConsoleAsync(RemoteMonitor monitor, Task quit)
{
    Task<string?> reading = Task.Run(Console.In.ReadLine);
    while (!quit.IsCompleted && !monitor.HasQuit)
    {
        if (await Task.WhenAny(reading, quit, Task.Delay(20)) == reading)
        {
            if (await reading is not { } line)
            {
                return;
            }

            Console.Write(await monitor.ExecuteAsync(line));
            reading = Task.Run(Console.In.ReadLine);
        }
        else
        {
            Console.Write(await monitor.PollAsync());
        }
    }
}

/// <summary>A machine with the file loaded, or null if the program could not be built.</summary>
async Task<TvcMachine?> CreateMachineAsync(CommandLine options, string? file)
{
    string extension = Path.GetExtension(file ?? string.Empty).ToLowerInvariant();
    BuildResult? build = null;
    if (extension is ".asm" or AsmProject.FileExtension)
    {
        build = await BuildFileAsync(options);
        if (!build.Success)
        {
            return null;
        }
    }

    var machine = new TvcMachine(
        options.Get("--rom") is { } rom ? TvcMachine.ParseRom(rom) : PortableTvcRomVersion.Basic22,
        options.Get("--model") is { } model ? TvcMachine.ParseModel(model) : PortableTvcHardwareVersion.Tvc64k);
    try
    {
        machine.Core.ClockStretchingEnabled = options.Has("--clock-stretching");
        machine.Core.Cassette.Message += Console.Error.WriteLine;
        if (options.Get("--cassette") is { } folder)
        {
            machine.Core.Cassette.Folder = Directory.Exists(folder)
                ? Path.GetFullPath(folder)
                : throw new DirectoryNotFoundException($"The folder {folder} does not exist.");
        }

        IDebugInfo? debugInfo = options.Get("--debug-info") is { } debugFile ? DebugFile.Load(debugFile) : null;
        if (build is not null || extension == ".bin")
        {
            IReadOnlyList<LoadSegment> segments = build?.Segments ??
                [new LoadSegment(machine.ParseAddress(options.Get("--address") ?? throw new UsageException("A .bin file needs --address.")).Address, File.ReadAllBytes(file!))];
            if (segments.Count == 0)
            {
                throw new InvalidOperationException("The program has no code.");
            }

            machine.LoadProgram(segments, debugInfo ?? build?.DebugInfo);
            ushort entry = options.Get("--entry") is { } text ? machine.ParseAddress(text).Address : (ushort)segments[0].LoadAddress;
            if (machine.StartProgram(entry, cancellation.Token).Reason != DebugStopReason.AddressReached)
            {
                throw new InvalidOperationException($"The program did not start at {entry:X4}.");
            }
        }
        else if (extension == ".rom")
        {
            machine.SetCartridge(File.ReadAllBytes(file!));
        }
        else if (extension == MachineStateFile.Extension)
        {
            machine.Session.LoadState(File.ReadAllBytes(file!));
        }
        else if (extension == WinTvcSnapshot.Extension)
        {
            machine.Session.LoadWinTvcSnapshot(File.ReadAllBytes(file!));
        }
        else if (extension is ".wav" or ".ttp")
        {
            bool autoStart = machine.LoadTape(PortableTvcTapeFile.Load(file!), cancellation.Token);
            Attach(machine, debugInfo);
            if (!autoStart)
            {
                machine.Debugger.IsProfiling = Measures(options); // from the first line on
                machine.Type(KeyboardText.Parse("RUN\n"), cancellation.Token);
            }
        }
        else if (file is not null)
        {
            machine.LoadBasic(file);
            Attach(machine, debugInfo);
            machine.Debugger.IsProfiling = Measures(options); // from the first line on
            machine.Type(KeyboardText.Parse("RUN\n"), cancellation.Token);
        }
        else
        {
            Attach(machine, debugInfo);
        }
    }
    catch
    {
        machine.Dispose();
        throw;
    }

    return machine;
}

async Task<int> ServeAsync(string[] arguments)
{
    var options = new CommandLine(arguments, ["--sjasmplus", "--folder"], ["--allow-commands"]);
    if (options.File is not null)
    {
        throw new UsageException($"Unexpected argument '{options.File}'.");
    }

    IReadOnlyList<string> folders = options.GetAll("--folder");
    var buildOptions = new BuildOptions { PluginSettings = PluginSettings(options), AllowCommands = options.Has("--allow-commands") };
    using var tools = new TvcTools(
        new Workspace(folders.Count > 0 ? folders : [Environment.CurrentDirectory]), ProjectTypes(), buildOptions);
    await using var transport = new StdioServerTransport("yate");

    // Standard output belongs to the protocol from here on.
    Console.SetOut(Console.Error);
    await TvcMcpServer.RunAsync(transport, tools, cancellationToken: cancellation.Token);

    return Ok;
}

async Task<BuildResult> BuildFileAsync(CommandLine options)
{
    AsmProject project = ProjectFiles.Open(options.RequiredFile, ProjectTypes());
    IProjectType projectType = ProjectTypes().FirstOrDefault(type => type.Id == project.ProjectTypeId)
        ?? throw new InvalidOperationException($"Projects of type '{project.ProjectTypeId}' are not supported.");
    BuildResult result = await BuildService.BuildAsync(
        project, projectType, new BuildOptions { PluginSettings = PluginSettings(options), AllowCommands = true }, PrintDiagnostic, cancellation.Token);
    (result.Success ? Console.Out : Console.Error).WriteLine(result.Summary);

    return result;
}

/// <summary>What can be built: sjasmplus projects and TVC BASIC programs.</summary>
static IReadOnlyList<IProjectType> ProjectTypes() => [.. new SjasmplusPlugin().ProjectTypes, .. new TvcBasicPlugin().ProjectTypes];

static Dictionary<string, string> PluginSettings(CommandLine options)
{
    var settings = new Dictionary<string, string>();
    if ((options.Get("--sjasmplus") ?? Environment.GetEnvironmentVariable(SjasmplusVariable)) is { Length: > 0 } path)
    {
        settings[SjasmplusPlugin.ExecutablePathSetting] = path;
    }

    return settings;
}

static void PrintDiagnostic(Diagnostic diagnostic)
{
    string place = diagnostic.File is null ? string.Empty : diagnostic.Line > 0 ? $"{diagnostic.File}({diagnostic.Line}): " : $"{diagnostic.File}: ";
    string severity = diagnostic.Severity == DiagnosticSeverity.Info ? string.Empty : $"{diagnostic.Severity.ToString().ToLowerInvariant()}: ";
    (diagnostic.Severity == DiagnosticSeverity.Error ? Console.Error : Console.Out).WriteLine($"{place}{severity}{diagnostic.Message}");
}

static void Attach(TvcMachine machine, IDebugInfo? debugInfo)
{
    if (debugInfo is not null)
    {
        machine.Program.Attach(debugInfo);
    }
}
