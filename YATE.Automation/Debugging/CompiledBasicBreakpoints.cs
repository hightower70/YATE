using YATE.Basic;
using YATE.Core.Emulation.Basic;
using YATE.Core.Emulation.Debugging;

namespace YATE.Automation.Debugging;

/// <summary>
/// Makes the breakpoints on BASIC lines (<see cref="TvcBasicLines"/>), which stop the interpreter, stop a compiled program
/// too: while a program compiled from text without a file is loaded, each has a second breakpoint at the code of its line.
/// The two are one for the user: what happens to one of them happens to the other. A program with a file has the
/// breakpoints of <see cref="SourceBreakpoints"/> instead.
/// </summary>
public sealed class CompiledBasicBreakpoints
{
    private sealed record Pair(int LineId, int CodeId, bool Enabled);

    private readonly ProgramDebugger _program;
    private readonly TvcDebugger _debugger;
    private readonly Dictionary<int, Pair> _pairs = new();

    internal CompiledBasicBreakpoints(ProgramDebugger program, TvcDebugger debugger)
    {
        _program = program;
        _debugger = debugger;
    }

    /// <summary>The loaded program, if it was compiled from BASIC text without a file.</summary>
    public BasicDebugInfo? Compiled => _program.DebugInfo as BasicDebugInfo is { File: null } compiled ? compiled : null;

    /// <summary>The BASIC line of a breakpoint made here, or null.</summary>
    public int? GetLine(Breakpoint breakpoint)
    {
        foreach ((int line, Pair pair) in _pairs)
        {
            if (pair.CodeId == breakpoint.Id)
            {
                return line;
            }
        }

        return null;
    }

    /// <summary>Call this when breakpoints may have changed. Loading and unloading a program does it.</summary>
    public void Synchronize()
    {
        IReadOnlyDictionary<int, Breakpoint> lines = TvcBasicLines.GetLineBreakpoints(_debugger);
        foreach ((int line, Pair pair) in _pairs.ToArray())
        {
            Breakpoint? code = _debugger.Breakpoints.FirstOrDefault(b => b.Id == pair.CodeId);
            if (code is null || !lines.TryGetValue(line, out Breakpoint? own) || own.Id != pair.LineId)
            {
                if (code is null)
                {
                    _debugger.Remove(pair.LineId);
                }

                _debugger.Remove(pair.CodeId);
                _pairs.Remove(line);
            }
            else if (code.Enabled != pair.Enabled || own.Enabled != pair.Enabled)
            {
                _debugger.SetEnabled(pair.CodeId, !pair.Enabled);
                _debugger.SetEnabled(pair.LineId, !pair.Enabled);
                _pairs[line] = pair with { Enabled = !pair.Enabled };
            }
        }

        if (Compiled is not { } compiled)
        {
            return;
        }

        foreach ((int line, Breakpoint own) in TvcBasicLines.GetLineBreakpoints(_debugger))
        {
            if (!_pairs.ContainsKey(line) && compiled.Lines.FirstOrDefault(l => l.Number == line) is { } code)
            {
                int id = _debugger.AddExecute(new TvcAddress((ushort)code.Address)).Id;
                _debugger.SetEnabled(id, own.Enabled);
                _pairs[line] = new Pair(own.Id, id, own.Enabled);
            }
        }
    }

    /// <summary>The program goes: only the interpreter's breakpoints stay.</summary>
    internal void Unresolve()
    {
        Synchronize();
        foreach (Pair pair in _pairs.Values)
        {
            _debugger.Remove(pair.CodeId);
        }

        _pairs.Clear();
    }
}
