using System.Linq;
using YATE.AvaloniaHost.ViewModels;
using YATE.Core.Emulation;
using YATE.Core.Emulation.Basic;
using YATE.Core.Emulation.Debugging;

namespace YATE.AvaloniaHost.Debugging;

/// <summary>
/// Debugs an interpreted BASIC 1.2 program by its lines: breakpoints from the BASIC editor's margin, steps by line and by
/// statement, the line the program runs in the editor, and the variables pane. The breakpoints are the CPU breakpoints of
/// <see cref="TvcBasicLines"/>, so the Breakpoints window lists them too. For the user interface thread.
/// </summary>
public sealed class BasicLineDebugger
{
    private readonly DebuggerController _debugger;
    private readonly BasicEditorPaneViewModel _editor;
    private int? _stepId;

    public BasicLineDebugger(DebuggerController debugger, BasicEditorPaneViewModel editor)
    {
        _debugger = debugger;
        _editor = editor;
        VariablesPane = new BasicVariablesPaneViewModel(debugger);
        editor.Debug.ToggleRequested += ToggleBreakpoint;
        editor.Debug.ToggleWithoutNumber += () => editor.StatusText = "A breakpoint needs a line that starts with its number";
        editor.Debug.StepRequested += Step;
        debugger.Refreshed += Update;
        debugger.ExplainStop = Explain;
    }

    public BasicVariablesPaneViewModel VariablesPane { get; }

    private PortableTvcMemory Memory => _debugger.Session.Core.Memory;

    public void ToggleBreakpoint(int line)
    {
        bool isSet;
        lock (_debugger.Session.SyncRoot)
        {
            if (!TvcBasicLines.IsSupported(Memory))
            {
                _editor.StatusText = "Breakpoints on BASIC lines need the ROM of BASIC 1.2";
                return;
            }

            isSet = TvcBasicLines.ToggleLineBreakpoint(_debugger.Session.Debugger, line);
        }

        _editor.StatusText = isSet ? $"Breakpoint on line {line}" : $"No breakpoint on line {line}";
        _debugger.RefreshPanes();
    }

    /// <param name="byLine">Until another line runs; else until the next statement.</param>
    public void Step(bool byLine)
    {
        if (_debugger.IsRunning)
        {
            return;
        }

        lock (_debugger.Session.SyncRoot)
        {
            if (!TvcBasicLines.IsProgramRunning(Memory))
            {
                _editor.StatusText = "No BASIC program runs: RUN it and stop it on a line breakpoint first";
                return;
            }

            RemoveStepBreakpoint();
            _stepId = TvcBasicLines.AddStepBreakpoint(_debugger.Session.Debugger, Memory, byLine).Id;
        }

        _debugger.Resume(byLine ? "Stepping a BASIC line" : "Stepping a BASIC statement");
    }

    /// <summary>The machine has stopped, started, or its breakpoints have changed.</summary>
    private void Update()
    {
        int? line = null;
        (int, bool)[] breakpoints;
        lock (_debugger.Session.SyncRoot)
        {
            if (!_debugger.IsRunning)
            {
                RemoveStepBreakpoint();
                line = TvcBasicLines.GetCurrentLine(Memory);
            }

            breakpoints = TvcBasicLines.GetLineBreakpoints(_debugger.Session.Debugger).Select(b => (b.Key, b.Value.Enabled)).ToArray();
        }

        _editor.Debug.Update(line, breakpoints);
        VariablesPane.RefreshIfShown();
    }

    /// <summary>A stop at a BASIC line is shown in the BASIC editor, not in the disassembly of the interpreter.</summary>
    private string? Explain(DebugStop stop)
    {
        if (stop.Breakpoint is not { } breakpoint || (breakpoint.Id != _stepId && TvcBasicLines.GetLine(breakpoint) is null))
        {
            return null;
        }

        int? line;
        lock (_debugger.Session.SyncRoot)
        {
            line = TvcBasicLines.GetCurrentLine(Memory);
        }

        string text = breakpoint.Id == _stepId ? $"Step to BASIC line {line}" : $"Breakpoint at BASIC line {line}";
        _editor.StatusText = text;
        return text;
    }

    private void RemoveStepBreakpoint()
    {
        if (_stepId is { } id)
        {
            _debugger.Session.Debugger.Remove(id);
            _stepId = null;
        }
    }
}
