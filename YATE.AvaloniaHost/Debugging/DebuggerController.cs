using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Threading;
using YATE.Automation.Building;
using YATE.Automation.Debugging;
using YATE.AvaloniaHost.Ide;
using YATE.Core.Emulation;
using YATE.Core.Emulation.Debugging;
using YATE.Ide.Contracts;

namespace YATE.AvaloniaHost.Debugging;

/// <summary>What the debugger needs from the main window.</summary>
public interface IDebuggerHost
{
    bool IsRunning { get; }

    /// <summary>Shows the machine as running and calls <paramref name="start"/>, which starts it.</summary>
    void Run(Action start, string status);

    /// <summary>Stops the machine if it runs.</summary>
    void Pause();

    /// <summary>The machine has stopped: show its picture and <paramref name="status"/>.</summary>
    void ShowStopped(string status);

    void ShowPane(DebugPaneViewModel pane);
    void ShowEditor();
    void ShowDisplay();
}

/// <summary>
/// Coordinates the windows of the debugger, the source editor and the running machine. All methods are for the user
/// interface thread.
/// </summary>
public sealed class DebuggerController
{
    private const int DisassemblyCount = 2;
    private const int MemoryCount = 3;
    private static readonly TimeSpan LiveInterval = TimeSpan.FromMilliseconds(250);
    private const int ProfileTicks = 4; // it is much to add up, so once a second
    private static readonly string[] RegisterNames = ["AF", "BC", "DE", "HL", "IX", "IY", "SP", "PC"];

    private readonly IDebuggerHost _host;
    private readonly IdeController _ide;
    private readonly DispatcherTimer _liveTimer;
    private readonly DebugPaneViewModel[] _livePanes;
    private readonly ProfilerPaneViewModel _profiler;
    private int _ticks;

    public DebuggerController(EmulatorSession session, IdeController ide, IDebuggerHost host)
    {
        Session = session;
        _ide = ide;
        _host = host;
        Program = new ProgramDebugger(session);
        DisassemblyPaneViewModel[] disassemblies = Enumerable.Range(1, DisassemblyCount)
            .Select(i => new DisassemblyPaneViewModel(this, $"Disassembly{i}", $"Disassembly {i}")).ToArray();
        MemoryPaneViewModel[] memories = Enumerable.Range(1, MemoryCount)
            .Select(i => new MemoryPaneViewModel(this, $"Memory{i}", $"Memory {i}")).ToArray();
        var breakpoints = new BreakpointsPaneViewModel(this);
        var watches = new WatchesPaneViewModel(this);
        _profiler = new ProfilerPaneViewModel(this);
        var portLog = new PortLogPaneViewModel(this);
        var videoMemory = new VideoMemoryPaneViewModel(this);
        Panes =
        [
            .. disassemblies, new ListingPaneViewModel(this), .. memories, videoMemory,
            breakpoints, new CallStackPaneViewModel(this), watches, new SymbolsPaneViewModel(this), _profiler, portLog,
            new HistoryPaneViewModel(this)
        ];

        _livePanes = [.. memories, videoMemory, watches, breakpoints, portLog];
        _liveTimer = new DispatcherTimer { Interval = LiveInterval };
        _liveTimer.Tick += (_, _) => RefreshLivePanes();

        ide.EditorViewModel.BreakpointToggleRequested += ToggleSourceBreakpoint;
        ide.EditorViewModel.RunToLineRequested += RunToSourceLine;
        ide.EditorViewModel.LinesMoved += OnLinesMoved;
        ide.EditorViewModel.FileChanged += UpdateEditorMarks;
        ide.EditorViewModel.FileChanged += UpdateProfileMarks;
        ide.FileMoved += (oldFile, newFile) => Program.SourceBreakpoints.RenameFile(oldFile, newFile);
    }

    public EmulatorSession Session { get; }
    public ProgramDebugger Program { get; }
    public IReadOnlyList<DebugPaneViewModel> Panes { get; }
    public bool IsRunning => _host.IsRunning;

    /// <summary>The panes were refreshed: the machine has stopped or started, or breakpoints, names or the memory have changed.</summary>
    public event Action? Refreshed;

    /// <summary>
    /// Knows some stops better, such as those at a BASIC line: returns the status text for one, and then the code is not
    /// shown; or null.
    /// </summary>
    public Func<DebugStop, string?>? ExplainStop { get; set; }

    /// <summary>Shows a line of a BASIC program, by its number, in the BASIC editor.</summary>
    public Action<int>? ShowBasicLine { get; set; }

    /// <summary>The program in the BASIC editor, for one that was compiled there without being saved.</summary>
    public Func<string>? ReadBasicEditor { get; set; }

    /// <summary>The times of the BASIC lines for the BASIC editor, by number, and whether to show those with calls.</summary>
    public event Action<IReadOnlyDictionary<int, ProfileEntry>, bool>? BasicTimesChanged;

    // --- Running ------------------------------------------------------------------------------------

    /// <summary>Goes on. If a project is open and its program is not in the machine, builds and runs that.</summary>
    public async Task ContinueAsync()
    {
        if (_host.IsRunning)
        {
            return;
        }

        if (_ide.Project is not null && Program.DebugInfo is null)
        {
            await BuildAndRunAsync();
        }
        else
        {
            _host.Run(Session.Start, "Running");
        }
    }

    /// <summary>
    /// Builds the open project, switches the TVC off and on, and starts the program from BASIC. It stops at breakpoints,
    /// also at one on the first instruction.
    /// </summary>
    public async Task BuildAndRunAsync()
    {
        if (await _ide.BuildAsync() is not { Success: true } build)
        {
            return;
        }

        RunProgram(build.Segments, build.DebugInfo);
    }

    /// <summary>
    /// Switches the TVC off and on, loads machine code and starts it from BASIC, as after a build. It stops at breakpoints,
    /// also at one on the first instruction.
    /// </summary>
    public void RunProgram(IReadOnlyList<LoadSegment> segments, IDebugInfo? debugInfo)
    {
        _host.Pause();
        DebugStop stop;
        try
        {
            stop = Program.Restart(segments, debugInfo);
        }
        catch (InvalidOperationException ex)
        {
            _ide.ErrorsViewModel.Add(ex.Message, DiagnosticSeverity.Error);
            _host.ShowStopped("The program was not started");
            OnPaused();
            return;
        }

        if (stop.Reason == DebugStopReason.AddressReached && !HasBreakpoint(stop.ProgramCounter))
        {
            _host.ShowDisplay();
            _host.Run(Session.Start, "Running");
            return;
        }

        if (stop.Reason == DebugStopReason.LimitReached)
        {
            _ide.ErrorsViewModel.Add(
                "The program is loaded but did not start, because the TVC did not come to BASIC. A cartridge or card may have taken over.",
                DiagnosticSeverity.Warning);
        }

        OnStopped(stop);
    }

    /// <param name="byInstruction">Not by source line, even if the program has one here.</param>
    public void Step(StepKind kind, bool byInstruction) => Step(kind, byInstruction ? null : Program.FindSource, showCode: !byInstruction);

    /// <param name="getLine">The source line of an address, see <see cref="TvcDebugger.StartStep"/>.</param>
    /// <param name="showCode">Bring the source to the front, or the disassembly if there is none.</param>
    public void Step(StepKind kind, Func<ushort, object?>? getLine, bool showCode)
    {
        if (_host.IsRunning)
        {
            return;
        }

        DebugStop? stop = Session.StartStep(kind, getLine);
        if (stop is null)
        {
            _host.Run(() => { }, "Stepping"); // the session has started itself
        }
        else
        {
            OnStopped(stop, showCode);
        }
    }

    /// <param name="over">Go back over a call that has returned, not into it.</param>
    /// <param name="byInstruction">Not by source line, even if the program has one here.</param>
    public void StepBack(bool over, bool byInstruction) =>
        GoBack(() => byInstruction ? Session.StepBack(over) : Program.StepBackLine(over), showCode: !byInstruction);

    /// <summary>Goes back to the last place where a breakpoint stops the machine.</summary>
    public void RunBack() => GoBack(() => Session.RunBack(), showCode: true);

    private void GoBack(Func<DebugStop> move, bool showCode)
    {
        if (_host.IsRunning)
        {
            return;
        }

        if (Session.History.Obstacle is { } obstacle)
        {
            _host.ShowStopped(obstacle);
            return;
        }

        OnStopped(move(), showCode);
    }

    /// <summary>Goes on as it is, with the breakpoints it has.</summary>
    public void Resume(string status)
    {
        if (!_host.IsRunning)
        {
            _host.Run(Session.Start, status);
        }
    }

    public void RunTo(TvcAddress address)
    {
        _host.Pause();
        _host.Run(() => Session.StartRunTo(address), $"Running to {address}");
    }

    public void OnRunning()
    {
        RefreshPanes();
        _liveTimer.Start();
    }

    /// <summary>The user has stopped the machine, or it was changed while it stood still.</summary>
    public void OnPaused()
    {
        _liveTimer.Stop();
        RefreshPanes();
        foreach (CodePaneViewModel pane in Panes.OfType<CodePaneViewModel>())
        {
            pane.FollowProgramCounter();
        }
    }

    /// <summary>The debugger has stopped the machine.</summary>
    /// <param name="showCode">Bring the source to the front, or the disassembly if there is none.</param>
    public void OnStopped(DebugStop stop, bool showCode = true)
    {
        string? explained = ExplainStop?.Invoke(stop);
        _host.ShowStopped(explained ?? Describe(stop));
        OnPaused();
        if (!showCode || explained is not null)
        {
            return;
        }

        // Who debugs with the disassembly or a listing has the line in front already.
        var address = new TvcAddress(stop.ProgramCounter);
        if (Program.FindSource(stop.ProgramCounter) is not null || !Panes.OfType<CodePaneViewModel>().Any(pane => pane.IsShown))
        {
            ShowCode(address);
        }
    }

    /// <summary>The TVC was switched off and on by something else than <see cref="BuildAndRunAsync"/>.</summary>
    public void OnColdReset()
    {
        lock (Session.SyncRoot)
        {
            Program.Unload();
        }

        RefreshPanes();
    }

    public void SetProgramCounter(MemoryView view, ushort address)
    {
        if (_host.IsRunning)
        {
            return;
        }

        lock (Session.SyncRoot)
        {
            // Only what the CPU sees now can be executed.
            if (new MemoryView(Session.Core.Memory).Find(view.GetPlace(address)) is not { } visible)
            {
                return;
            }

            Session.Core.Cpu.Registers.PC = visible;
        }

        _host.ShowStopped($"PC set to {address:X4}");
        OnPaused();
    }

    // --- Breakpoints --------------------------------------------------------------------------------

    public void ToggleBreakpoint(MemoryView view, ushort address)
    {
        lock (Session.SyncRoot)
        {
            TvcDebugger engine = Session.Debugger;
            Breakpoint? existing = engine.Breakpoints.FirstOrDefault(b => b.Kind == BreakpointKind.Execute && view.Find(b.Address) == address);
            if (existing is not null)
            {
                engine.Remove(existing.Id);
            }
            else
            {
                engine.AddExecute(view.GetPlace(address));
            }
        }

        RefreshPanes();
    }

    private void ToggleSourceBreakpoint(int line)
    {
        if (_ide.EditorViewModel.CurrentFile is not { } file)
        {
            return;
        }

        lock (Session.SyncRoot)
        {
            Program.SourceBreakpoints.Toggle(file, line);
        }

        RefreshPanes();
    }

    private void RunToSourceLine(int line)
    {
        if (_ide.EditorViewModel.CurrentFile is { } file && Program.FindCode(file, line) is { } code)
        {
            RunTo(new TvcAddress(code.Address));
        }
    }

    private void OnLinesMoved(int line, int count)
    {
        if (_ide.EditorViewModel.CurrentFile is not { } file)
        {
            return;
        }

        lock (Session.SyncRoot)
        {
            Program.SourceBreakpoints.MoveLines(file, line, count);
        }

        UpdateEditorMarks();
    }

    private bool HasBreakpoint(ushort address)
    {
        lock (Session.SyncRoot)
        {
            var view = new MemoryView(Session.Core.Memory);

            return Session.Debugger.Breakpoints.Any(
                b => b is { Enabled: true, Kind: BreakpointKind.Execute, Condition: null, IgnoreCount: 0, LogMessage: null } && view.Find(b.Address) == address);
        }
    }

    // --- Showing ------------------------------------------------------------------------------------

    /// <summary>Reads an address, a name, a source line, a register or an expression.</summary>
    /// <exception cref="FormatException">It is none of these.</exception>
    public TvcAddress ParseAddress(string text)
    {
        lock (Session.SyncRoot)
        {
            if (!RegisterNames.Contains(text, StringComparer.OrdinalIgnoreCase))
            {
                try
                {
                    return Program.ParseAddress(text);
                }
                catch (FormatException)
                {
                    // It may be an expression.
                }
            }

            try
            {
                return new TvcAddress((ushort)Session.Debugger.Evaluate(text));
            }
            catch (FormatException)
            {
                throw new FormatException($"'{text}' is not an address, a name, a register or an expression.");
            }
        }
    }

    /// <summary>The same for a window that shows <paramref name="view"/>: a plain number stays in that memory if it is there.</summary>
    /// <exception cref="FormatException">It is none of these.</exception>
    public TvcAddress ParseAddress(string text, MemoryView view)
    {
        TvcAddress address = ParseAddress(text);
        bool isNumber = TvcAddress.TryParse(text, out TvcAddress number) && number == address;

        return isNumber && address.Bank is null && view.Contains(address.Address) ? view.GetPlace(address.Address) : address;
    }

    /// <summary>Shows the source of an address, or else its disassembly.</summary>
    public void ShowCode(TvcAddress address)
    {
        if (address.Bank is null && Program.FindSource(address.Address) is { } source && File.Exists(source.File))
        {
            _ = ShowSourceAsync(source);
        }
        else
        {
            ShowDisassembly(address);
        }
    }

    public void ShowDisassembly(TvcAddress address)
    {
        DisassemblyPaneViewModel pane = ShowFirst<DisassemblyPaneViewModel>();
        Dispatcher.UIThread.Post(() => pane.GoTo(address), DispatcherPriority.Background); // the view may be new
    }

    public void ShowMemory(TvcAddress address)
    {
        MemoryPaneViewModel pane = ShowFirst<MemoryPaneViewModel>();
        Dispatcher.UIThread.Post(() => pane.GoTo(address), DispatcherPriority.Background);
    }

    /// <summary>Takes source lines and symbols for the program in memory from a debug file, and shows the PC's line.</summary>
    /// <returns>What was loaded, for the status bar.</returns>
    /// <exception cref="FormatException">The file is not a debug file YATE can read.</exception>
    public string AttachDebugFile(string path)
    {
        IDebugInfo info = DebugFile.Load(path);
        lock (Session.SyncRoot)
        {
            Program.Attach(info);
        }

        RefreshPanes();
        if (!_host.IsRunning && Program.FindSource(Session.Core.Cpu.Registers.PC) is { } source && File.Exists(source.File))
        {
            _ = ShowSourceAsync(source);
        }

        return $"{Path.GetFileName(path)}: {info.Symbols.Count} labels and the lines of {Program.SourceFiles.Count} source files";
    }

    /// <summary>Breakpoints, names or the memory have changed.</summary>
    public void RefreshPanes()
    {
        foreach (DebugPaneViewModel pane in Panes)
        {
            pane.RefreshIfShown();
        }

        UpdateEditorMarks();
        UpdateProfileMarks();
        Refreshed?.Invoke();
    }

    /// <summary>Shows the times of the profiler beside the lines in the editors.</summary>
    public void UpdateProfileMarks()
    {
        IReadOnlyDictionary<int, ProfileEntry> lines = new Dictionary<int, ProfileEntry>();
        IReadOnlyDictionary<int, ProfileEntry> basicLines = lines;
        if (_profiler.MarksEditors)
        {
            lock (Session.SyncRoot)
            {
                if (_ide.EditorViewModel.CurrentFile is { } file)
                {
                    lines = Program.Profile.GetFileLines(file);
                }

                basicLines = Session.Debugger.BasicProfiler.GetEntries(int.MaxValue, ProfileOrder.Self, _ => 0)
                    .ToDictionary(entry => int.Parse(entry.Name, System.Globalization.CultureInfo.InvariantCulture));
            }
        }

        bool showsTotal = _profiler.Order.Order == ProfileOrder.Total;
        _ide.EditorViewModel.SetTimes(lines, showsTotal);
        BasicTimesChanged?.Invoke(basicLines, showsTotal);
    }

    private void RefreshLivePanes()
    {
        foreach (DebugPaneViewModel pane in _livePanes)
        {
            pane.RefreshIfShown();
        }

        if (Session.Debugger.IsProfiling && ++_ticks % ProfileTicks == 0)
        {
            _profiler.RefreshIfShown();
            UpdateProfileMarks();
        }
    }

    private T ShowFirst<T>()
        where T : DebugPaneViewModel
    {
        T pane = Panes.OfType<T>().FirstOrDefault(p => p.IsShown) ?? Panes.OfType<T>().First();
        _host.ShowPane(pane);

        return pane;
    }

    private async Task ShowSourceAsync(SourceLine source)
    {
        _host.ShowEditor();
        await _ide.ShowFileAsync(source.File, source.Line);
        UpdateEditorMarks();
    }

    private void UpdateEditorMarks()
    {
        lock (Session.SyncRoot)
        {
            _ide.EditorViewModel.SetBreakpoints(Program.SourceBreakpoints.GetAll().Where(b => IsOpen(b.File)).ToArray());
        }

        SourceLine? source = _host.IsRunning ? null : Program.FindSource(Session.Core.Cpu.Registers.PC);
        _ide.EditorViewModel.ExecutionLine = IsOpen(source?.File) ? source!.Line : null;
    }

    private bool IsOpen(string? file) =>
        file is not null && _ide.EditorViewModel.CurrentFile is { } open &&
        string.Equals(Path.GetFullPath(file), Path.GetFullPath(open), StringComparison.OrdinalIgnoreCase);

    private string Describe(DebugStop stop)
    {
        string place = Program.FindSource(stop.ProgramCounter) is { } source ? $"{stop.ProgramCounter:X4}, {source}" : $"{stop.ProgramCounter:X4}";

        return stop.Reason switch
        {
            DebugStopReason.Breakpoint => $"{stop.Breakpoint} at {place}",
            DebugStopReason.StepCompleted => $"Step to {place}",
            DebugStopReason.AddressReached => $"Reached {place}",
            DebugStopReason.HistoryStart => $"Start of the history, {place}",
            _ => $"Stopped at {place}"
        };
    }
}
