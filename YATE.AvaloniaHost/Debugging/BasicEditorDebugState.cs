using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using AvaloniaEdit.Document;
using YATE.Core.Emulation.Debugging;

namespace YATE.AvaloniaHost.Debugging;

/// <summary>
/// What the BASIC editor shows of the debugger: the line breakpoints and the line the interpreter runs, by BASIC line
/// number, and what the user asks of it. A text line belongs to the BASIC line whose number starts it.
/// </summary>
public sealed class BasicEditorDebugState : IProfiledLines
{
    private int? _wantedLine;
    private HashSet<int> _breakpoints = [];
    private HashSet<int> _disabledBreakpoints = [];
    private IReadOnlyDictionary<int, ProfileEntry> _times = new Dictionary<int, ProfileEntry>();

    /// <summary>The number of the line the stopped program runs, or null.</summary>
    public int? ExecutionLine { get; private set; }

    /// <summary>Lines and marks have changed; the view draws them again.</summary>
    public event Action? Changed;

    /// <summary>The times of the profiler have changed.</summary>
    public event Action? TimesChanged;

    /// <summary>Another part of the program wants a line on the screen; see <see cref="TakeWantedLine"/>.</summary>
    public event Action? LineWanted;

    /// <summary>A click in the margin, with the BASIC line number of that text line.</summary>
    public event Action<int>? ToggleRequested;

    /// <summary>Step: true by line, false by statement.</summary>
    public event Action<bool>? StepRequested;

    /// <summary>The margin was clicked at a text line without a line number.</summary>
    public event Action? ToggleWithoutNumber;

    public bool HasTimes => _times.Count > 0;
    public bool ShowsTotal { get; private set; }

    public ProfileEntry? FindTimes(TextDocument document, DocumentLine line) =>
        GetLineNumber(document.GetText(line.Offset, Math.Min(line.Length, 16))) is { } number ? _times.GetValueOrDefault(number) : null;

    public void SetTimes(IReadOnlyDictionary<int, ProfileEntry> times, bool showsTotal)
    {
        if (times.Count > 0 || HasTimes)
        {
            _times = times;
            ShowsTotal = showsTotal;
            TimesChanged?.Invoke();
        }
    }

    public void ShowLine(int line)
    {
        _wantedLine = line;
        LineWanted?.Invoke();
    }

    /// <summary>The line to show, once. A view that is created only now finds it, too.</summary>
    public int? TakeWantedLine()
    {
        int? line = _wantedLine;
        _wantedLine = null;

        return line;
    }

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
