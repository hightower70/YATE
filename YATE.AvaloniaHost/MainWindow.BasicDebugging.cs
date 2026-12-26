using System.Collections.Generic;
using YATE.AvaloniaHost.Debugging;

namespace YATE.AvaloniaHost;

/// <summary>The part of the main window that debugs BASIC programs by their lines.</summary>
public partial class MainWindow
{
    private BasicLineDebugger? _basicLineDebugger;

    private BasicLineDebugger BasicLineDebugger
    {
        get
        {
            if (_basicLineDebugger is null)
            {
                _basicLineDebugger = new BasicLineDebugger(_debugger, _basicEditorPane);
                _debugger.ReadBasicEditor = _basicEditorPane.GetText;
                _debugger.ShowBasicLine = line =>
                {
                    ActivateDockable(_basicEditorTool);
                    _basicEditorPane.Debug.ShowLine(line);
                };
                BasicVariablesPaneViewModel pane = _basicLineDebugger.VariablesPane;
                if (_windowPlacementSettings.LoadDebuggerSettings().Panes.GetValueOrDefault(pane.Id).State is { } watches)
                {
                    pane.State = watches; // RestoreDebugPanes knows only the debugger's own windows
                }
            }

            return _basicLineDebugger;
        }
    }
}
