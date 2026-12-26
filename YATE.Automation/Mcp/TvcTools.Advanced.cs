using System.ComponentModel;
using System.Globalization;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using YATE.Automation.Capture;
using YATE.Automation.Debugging;
using YATE.Core.Emulation;
using YATE.Core.Emulation.Debugging;
using YATE.Core.Emulation.Files;
using YATE.Core.Emulation.States;

namespace YATE.Automation.Mcp;

/// <summary>The tools for going back in time, saved states, the profiler, the port log, pictures of the memory and the tape.</summary>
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
    [Description("Saves the whole machine into a .tvcstate file, or continues from one. A state fits only the same ROM, model and cards. Also loads WinTVC's snapshots (.tvs): CPU, RAM, video memory and ports on this machine's model and ROM, switched off and on.")]
    public Task<string> State(
        [Description("save or load")] string action,
        [Description("Path of the .tvcstate file, or a .tvs file to load")] string path,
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
                    if (Path.GetExtension(path).Equals(WinTvcSnapshot.Extension, StringComparison.OrdinalIgnoreCase))
                    {
                        _machine.Session.LoadWinTvcSnapshot(state);
                    }
                    else
                    {
                        _machine.Session.LoadState(state);
                    }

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
    [Description("Measures where the time goes. Call it with start, then run, then with report. Self is the time of a place itself, total is with everything it has called; interrupts count for themselves. After load_program it begins anew with the program.")]
    public Task<string> Profile(
        [Description("start (from zero), stop, report, or calls (who calls a routine, and what it calls)")] string action = "report",
        [Description("For report: routine (from label to label; local labels belong to their routine; also C functions), line (of the source), basic (lines of a BASIC program, interpreted with BASIC 1.2 or compiled) or instruction")] string by = "routine",
        [Description("For report: number of entries, the slowest first")] int count = 20,
        [Description("For report: self or total, what to sort by")] string order = "self",
        [Description("For calls: the name of the routine as in the report")] string? routine = null,
        [Description("For report: also save all entries to this file as CSV")] string? path = null,
        CancellationToken cancellationToken = default) => Do(() =>
    {
        switch (action)
        {
            case "start":
                Debugger.ClearProfile();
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

                if (!Enum.TryParse(order, ignoreCase: true, out ProfileOrder sorted) || !Enum.IsDefined(sorted))
                {
                    throw new ArgumentException($"Unknown value '{order}'. order is self or total.");
                }

                if (path is not null)
                {
                    Save(path, ".csv", System.Text.Encoding.UTF8.GetBytes(_machine.Program.Profile.ToCsv(grouping)));
                }

                return _machine.Program.Profile.Describe(grouping, count, sorted);
            case "calls":
                return _machine.Program.Profile.DescribeCalls(routine ?? throw new ArgumentException("calls needs the name of a routine."));
            default:
                throw new ArgumentException($"Unknown action '{action}'.");
        }
    }, cancellationToken);

    [McpServerTool(Name = "memory_picture")]
    [Description("Memory drawn as graphics: a video page that is not on the screen, or sprites and character sets anywhere. A byte is 8 dots wide in every graphics mode. Small pictures are enlarged.")]
    public Task<IEnumerable<ContentBlock>> DrawMemory(
        [Description("The upper left byte: address, symbol or bank, such as VID1:0000. Default: the start of the screen")] string? address = null,
        [Description("Bytes per line: 64 on the screen, the width of a sprite for sprites")] int width = MemoryPicture.ScreenBytesPerLine,
        [Description("Number of lines; the screen has 240")] int lines = 240,
        [Description("2, 4 or 16, or 0 for the current graphics mode")] int colors = 0,
        [Description("Greys instead of the current palette, for 2 and 4 colours")] bool grey = false,
        [Description("Also save the PNG to this file")] string? path = null,
        CancellationToken cancellationToken = default) => Do<IEnumerable<ContentBlock>>(() =>
    {
        CheckRange(width, 1, MemoryPicture.MaxBytesPerLine, nameof(width));
        CheckRange(lines, 1, MemoryPicture.MaxLines, nameof(lines));
        int? mode = colors switch
        {
            0 => null,
            2 => 0,
            4 => 1,
            16 => 2,
            _ => throw new ArgumentException("colors is 0, 2, 4 or 16.")
        };
        PortableTvcCore core = _machine.Core;
        TvcAddress place = address is null
            ? new TvcAddress((ushort)core.Video.StartOffset, TvcBank.Vid0 + core.Memory.VisibleVideoPage)
            : _machine.Program.ParseAddress(address);
        var view = new MemoryView(core.Memory, place.Bank, place.Page);
        ushort first = view.Find(place) ?? throw new ArgumentException($"There is no memory at {place}.");
        MemoryPicture picture = MemoryPicture.Take(core, view, first, width, lines, mode, grey);

        int scale = Math.Clamp(Math.Min(512 / picture.Width, 1024 / picture.Lines), 1, 8);
        byte[] png = PngWriter.Write(PngWriter.Enlarge(picture.Pixels, picture.Width, scale), picture.Width * scale, picture.Lines * scale);
        Save(path, ".png", png);
        string text = $"{place}, {picture.BytesPerLine} bytes per line, {picture.Lines} lines, {2 << picture.Mode switch { 0 => 0, 1 => 1, _ => 3 }} colours, " +
            $"enlarged {scale} times. On the screen: VID{core.Memory.VisibleVideoPage}:{core.Video.StartOffset:X4}.";

        return [new TextContentBlock { Text = text }, ImageContentBlock.FromBytes(png, "image/png")];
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
