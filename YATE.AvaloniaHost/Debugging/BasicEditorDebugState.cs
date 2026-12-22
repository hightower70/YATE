using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace YATE.AvaloniaHost.Debugging;

/// <summary>
/// What the BASIC editor shows of the debugger: the line breakpoints and the line the interpreter runs, by BASIC line
/// number, and what the user asks of it. A text line belongs to the BASIC line whose number starts it.
/// </summary>
public sealed class BasicEditorDebugState
{
    private HashSet<int> _breakpoints = [];
    private HashSet<int> _disabledBreakpoints = [];

    /// <summary>The number of the line the stopped program runs, or null.</summary>
    public int? ExecutionLine { get; private set; }

    /// <summary>Lines and marks have changed; the view draws them again.</summary>
    public event Action? Changed;

    /// <summary>A click in the margin, with the BASIC line number of that text line.</summary>
    public event Action<int>? ToggleRequested;

    /// <summary>Step: true by line, false by statement.</summary>
    public event Action<bool>? StepRequested;

    /// <summary>The margin was clicked at a text line without a line number.</summary>
    public event Action? ToggleWithoutNumber;

    public bool HasBreakpoint(int line) => _breakpoints.Contains(line);

    public bool IsBreakpointEnabled(int line) => !_disabledBreakpoints.Contains(line);

    public void Update(int? executionLine, IEnumerable<(int Line, bool Enabled)> breakpoints)
    {
        (int Line, bool Enabled)[] all = breakpoints.ToArray();
        var lines = all.Select(b => b.Line).ToHashSet();
        var disabled = all.Where(b => !b.Enabled).Select(b => b.Line).ToHashSet();
        if (executionLine == ExecutionLine && lines.SetEquals(_breakpoints) && disabled.SetEquals(_disabledBreakpoints))
        {
            return;
        }

        ExecutionLine = executionLine;
        _breakpoints = lines;
        _disabledBreakpoints = disabled;
        Changed?.Invoke();
    }

    public void RequestToggle(string textLine)
    {
        if (GetLineNumber(textLine) is { } line)
        {
            ToggleRequested?.Invoke(line);
        }
        else
        {
            ToggleWithoutNumber?.Invoke();
        }
    }

    public void RequestStep(bool byLine) => StepRequested?.Invoke(byLine);

    /// <summary>The BASIC line number at the start of a text line, after spaces, or null.</summary>
    public static int? GetLineNumber(string textLine)
    {
        ReadOnlySpan<char> text = textLine.AsSpan().TrimStart();
        int length = 0;
        while (length < text.Length && char.IsAsciiDigit(text[length]))
        {
            length++;
        }

        return length is > 0 and <= 5 && int.TryParse(text[..length], NumberStyles.None, CultureInfo.InvariantCulture, out int line) && line <= 0xffff
            ? line
            : null;
    }
}
