using System.ComponentModel;
using System.Globalization;
using ModelContextProtocol.Server;
using YATE.Automation.Debugging;
using YATE.Core.Emulation;
using YATE.Core.Emulation.Debugging;
using YATE.Core.Emulation.Files;
using YATE.Core.Emulation.States;

namespace YATE.Automation.Mcp;

/// <summary>The tools for going back in time, saved states, the profiler, the port log and the tape.</summary>
public sealed partial class TvcTools
{
    [McpServerTool(Name = "go_back", Destructive = true)]
    [Description("Goes back in time: the last minute of the machine is remembered. With a memory_write watchpoint, breakpoint finds out who changed an address last. The later moments are only forgotten when the machine runs on. Files, screenshots and logs are not taken back.")]
    public Task<string> GoBack(
        [Description("instruction (undo the last one), over (the same, but goes back over a call that has returned), breakpoint (the last place where one stops), frames, or end (forward again to the newest moment)")] string to = "instruction",
        [Description("Number of instructions, up to 1000, or of frames, 50 per second")] int count = 1,
        CancellationToken cancellationToken = default) => DoAsync(async () =>
    {
        CheckRange(count, 1, to == "frames" ? MaxFrames : MaxSteps, nameof(count));
        _machine.Pause();
        EmulatorSession session = _machine.Session;
        MachineHistory history = session.History;
        if (history.Obstacle is { } obstacle)
        {
            throw new InvalidOperationException(obstacle);
        }

        ulong before = history.Position;
        DebugStop stop;
        switch (to)
        {
            case "instruction" or "over":
                int left = count;
                long busySince = Environment.TickCount64;
                do
                {
                    busySince = await LetWindowReactAsync(busySince);
                    stop = session.StepBack(to == "over");
                }
                while (--left > 0 && stop.Reason == DebugStopReason.StepCompleted && !cancellationToken.IsCancellationRequested);

                break;
            case "breakpoint":
                stop = session.RunBack(cancellationToken);
                break;
            case "frames":
                ulong distance = (ulong)count * TvcMachine.TStatesPerFrame;
                stop = session.GoTo(before - history.Start > distance ? before - distance : history.Start);
                break;
            case "end":
                stop = session.GoTo(history.End);
                break;
            default:
                throw new ArgumentException($"Unknown value '{to}'.");
        }

        _machine.Sound.Clear();
        _host?.OnMachineChanged(hasMoved: true);

        return DescribeStop(stop, (long)(history.Position - before));
    }, cancellationToken);

    [McpServerTool(Name = "state", Destructive = true)]
    [Description("Saves the whole machine into a .tvcstate file, or continues from one. A state fits only the same ROM, model and cards.")]
    public Task<string> State(
        [Description("save or load")] string action,
        [Description("Path of the .tvcstate file")] string path,
        CancellationToken cancellationToken = default) => DoAsync(() =>
    {
        switch (action)
        {
            case "save":
                Save(path, MachineStateFile.Extension, _machine.Session.SaveState());

                return Task.FromResult("The state is saved.");
            case "load":
                byte[] state = File.ReadAllBytes(_workspace.Resolve(path));
                bool wasRunning = _machine.Pause();
                try
                {
                    _machine.Session.LoadState(state);
                    _machine.Sound.Clear();
                    _host?.OnMachineChanged(hasMoved: true);
                }
                finally
                {
                    if (wasRunning)
                    {
                        _machine.Session.Start();
                    }
                }

                return Task.FromResult($"The state is loaded.\n{DescribeState()}");
            default:
                throw new ArgumentException($"Unknown action '{action}'.");
        }
    }, cancellationToken);

    [McpServerTool(Name = "profile")]
    [Description("Measures where the time goes. Call it with start, then run, then with report.")]
    public Task<string> Profile(
        [Description("start (from zero), stop or report")] string action = "report",
        [Description("For report: routine (from label to label; local labels belong to their routine), line (of the source) or instruction")] string by = "routine",
        [Description("For report: number of entries, the slowest first")] int count = 20,
        CancellationToken cancellationToken = default) => Do(() =>
    {
        switch (action)
        {
            case "start":
                Debugger.Profiler.Clear();
                Debugger.IsProfiling = true;

                return "Measuring. Use run, then report.";
            case "stop":
                Debugger.IsProfiling = false;

                return "Stopped. The numbers stay for report.";
            case "report":
                CheckRange(count, 1, MaxListedItems, nameof(count));
                if (!Enum.TryParse(by, ignoreCase: true, out ProfileGrouping grouping) || !Enum.IsDefined(grouping))
                {
                    throw new ArgumentException($"Unknown value '{by}'.");
                }

                return _machine.Program.DescribeProfile(grouping, count);
            default:
                throw new ArgumentException($"Unknown action '{action}'.");
        }
    }, cancellationToken);

    [McpServerTool(Name = "port_log")]
    [Description("Records every IN and OUT with its time, raster position, instruction and meaning. Call it with start, then run, then with report. An access that an instruction repeats without change is one entry.")]
    public Task<string> PortLog(
        [Description("start (from empty), stop or report")] string action = "report",
        [Description("For report: hexadecimal ports, such as \"60-63 70\", or \"!58\" for all but one. Default: all")] string? ports = null,
        [Description("For report: all, read or write")] string access = "all",
        [Description("For report: number of entries, the newest ones, oldest first")] int count = 50,
        CancellationToken cancellationToken = default) => Do(() =>
    {
        switch (action)
        {
            case "start":
                Debugger.PortLog.Clear();
                Debugger.IsLoggingPorts = true;

                return "Recording. Use run, then report.";
            case "stop":
                Debugger.IsLoggingPorts = false;

                return "Stopped. The entries stay for report.";
            case "report":
                CheckRange(count, 1, MaxListedItems, nameof(count));
                bool? isWrite = access switch
                {
                    "all" => null,
                    "read" => false,
                    "write" => true,
                    _ => throw new ArgumentException($"Unknown value '{access}'.")
                };

                return _machine.Program.DescribePorts(new PortFilter(ports, isWrite), count);
            default:
                throw new ArgumentException($"Unknown action '{action}'.");
        }
    }, cancellationToken);

    [McpServerTool(Name = "tape", Destructive = true)]
    [Description("The tape recorder, with the real signal. Not needed for normal programs: load_program is faster. To load, insert a tape, type LOAD and run about 5 seconds per kilobyte. To record, use record, type SAVE \"NAME\", run, then save.")]
    public Task<string> Tape(
        [Description("info, insert (at its start, ready to play), play, stop, rewind, eject, record (on an empty tape) or save (the recording)")] string action = "info",
        [Description("For insert: a .cas, .ttp or .wav file. For save: a .wav file")] string? path = null,
        CancellationToken cancellationToken = default) => Do(() =>
    {
        PortableTvcTape tape = _machine.Core.Tape;
        switch (action)
        {
            case "info":
                break;
            case "insert":
                tape.Insert(PortableTvcTapeFile.Load(_workspace.Resolve(path ?? throw new ArgumentException("path is missing."))));
                break;
            case "play":
                tape.Play();
                break;
            case "stop":
                tape.Stop();
                break;
            case "rewind":
                tape.Rewind();
                break;
            case "eject":
                tape.Eject();
                break;
            case "record":
                tape.Record();
                break;
            case "save":
                string file = path ?? throw new ArgumentException("path is missing.");
                TapeSignal recording = tape.GetRecording(Path.GetFileNameWithoutExtension(file))
                    ?? throw new InvalidOperationException("Nothing has been recorded.");
                Save(file, ".wav", PortableTvcTapeFile.ToWav(recording));
                break;
            default:
                throw new ArgumentException($"Unknown action '{action}'.");
        }

        return DescribeTape(tape);
    }, cancellationToken);

    private static string DescribeTape(PortableTvcTape tape)
    {
        string motor = tape.IsMotorOn ? "the motor is on" : "the motor is off";
        if (tape.IsRecording)
        {
            return $"Recording, {motor}.";
        }

        return tape.Signal is not { } signal
            ? "There is no tape."
            : string.Create(
                CultureInfo.InvariantCulture,
                $"{signal.Name}: {(tape.IsPlaying ? "PLAY is pressed" : "stopped")}, {motor}, at {(double)tape.Position / PortableTvcCore.CpuClock:0.0} of {signal.Duration.TotalSeconds:0.0} seconds.");
    }
}
