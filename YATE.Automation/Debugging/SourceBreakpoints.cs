using YATE.Core.Emulation.Debugging;

namespace YATE.Automation.Debugging;

/// <param name="IsActive">The program is loaded and has code for the line, so the breakpoint can stop it.</param>
public sealed record SourceBreakpoint(string File, int Line, bool IsEnabled, bool IsActive);

/// <summary>
/// Breakpoints on source lines. They are kept while no program is loaded, and get an address in the debugger as soon as
/// one is. Lines are compared with the files as they were built.
/// </summary>
public sealed class SourceBreakpoints
{
    private sealed class Entry
    {
        public required string File { get; set; }
        public required int Line { get; set; }
        public bool Enabled { get; set; } = true;
        public int? EngineId { get; set; }
    }

    private readonly ProgramDebugger _program;
    private readonly TvcDebugger _debugger;
    private readonly List<Entry> _entries = new();

    internal SourceBreakpoints(ProgramDebugger program, TvcDebugger debugger)
    {
        _program = program;
        _debugger = debugger;
    }

    /// <summary>All breakpoints that belong to a source line, also those set by address.</summary>
    public IReadOnlyList<SourceBreakpoint> GetAll()
    {
        Synchronize();
        var result = _entries.Select(e => new SourceBreakpoint(e.File, e.Line, e.Enabled, e.EngineId is not null)).ToList();
        foreach (Breakpoint breakpoint in _debugger.Breakpoints)
        {
            if (breakpoint.Kind == BreakpointKind.Execute && _entries.TrueForAll(e => e.EngineId != breakpoint.Id) && FindLine(breakpoint) is { } line)
            {
                result.Add(new SourceBreakpoint(line.File, line.Line, breakpoint.Enabled, true));
            }
        }

        return result;
    }

    /// <summary>Sets a breakpoint on a line, or on the next line with code if a program is loaded; removes it if there is one.</summary>
    public void Toggle(string file, int line)
    {
        file = Path.GetFullPath(file);
        Synchronize();
        int target = _program.FindCode(file, line)?.Line ?? line;
        if (_entries.Find(e => IsAt(e, file, target) || IsAt(e, file, line)) is { } entry)
        {
            Remove(entry);
            return;
        }

        if (_debugger.Breakpoints.FirstOrDefault(b => b.Kind == BreakpointKind.Execute && FindLine(b) is { } at &&
                at.Line == target && string.Equals(at.File, file, StringComparison.OrdinalIgnoreCase)) is { } byAddress)
        {
            _debugger.Remove(byAddress.Id);
            return;
        }

        entry = new Entry { File = file, Line = target };
        _entries.Add(entry);
        Resolve(entry);
    }

    /// <summary>
    /// Follows an edit: a breakpoint on <paramref name="line"/> or below moves by <paramref name="count"/> lines. If lines
    /// were removed, the breakpoints in them move to <paramref name="line"/>.
    /// </summary>
    public void MoveLines(string file, int line, int count)
    {
        file = Path.GetFullPath(file);
        foreach (Entry entry in _entries.Where(e => e.Line >= line && string.Equals(e.File, file, StringComparison.OrdinalIgnoreCase)))
        {
            entry.Line = Math.Max(line, entry.Line + count);
        }

        for (int i = _entries.Count - 1; i > 0; i--)
        {
            if (_entries.FindIndex(e => IsAt(e, _entries[i].File, _entries[i].Line)) < i)
            {
                Remove(_entries[i]);
            }
        }
    }

    public void RenameFile(string oldFile, string newFile)
    {
        oldFile = Path.GetFullPath(oldFile);
        foreach (Entry entry in _entries.Where(e => string.Equals(e.File, oldFile, StringComparison.OrdinalIgnoreCase)))
        {
            entry.File = Path.GetFullPath(newFile);
        }
    }

    internal void Resolve()
    {
        foreach (Entry entry in _entries)
        {
            Resolve(entry);
        }
    }

    internal void Unresolve()
    {
        Synchronize();
        foreach (Entry entry in _entries.Where(e => e.EngineId is not null))
        {
            _debugger.Remove(entry.EngineId!.Value);
            entry.EngineId = null;
        }
    }

    private void Resolve(Entry entry)
    {
        if (_program.FindCode(entry.File, entry.Line) is not { } code)
        {
            return;
        }

        entry.Line = code.Line;
        entry.EngineId = _debugger.AddExecute(new TvcAddress(code.Address)).Id;
        _debugger.SetEnabled(entry.EngineId.Value, entry.Enabled);
    }

    private void Remove(Entry entry)
    {
        _entries.Remove(entry);
        if (entry.EngineId is { } id)
        {
            _debugger.Remove(id);
        }
    }

    /// <summary>The debugger's own list may have been changed in the meantime.</summary>
    private void Synchronize()
    {
        for (int i = _entries.Count - 1; i >= 0; i--)
        {
            if (_entries[i].EngineId is not { } id)
            {
                continue;
            }

            if (_debugger.Breakpoints.FirstOrDefault(b => b.Id == id) is { } breakpoint)
            {
                _entries[i].Enabled = breakpoint.Enabled;
            }
            else
            {
                _entries.RemoveAt(i);
            }
        }
    }

    private SourceLine? FindLine(Breakpoint breakpoint) =>
        breakpoint.Address.Bank is null && _program.FindSource(breakpoint.Address.Address) is { } line &&
        _program.DebugInfo!.TryGetAddress(line.File, line.Line, out int address) && address == breakpoint.Address.Address
            ? line
            : null;

    private static bool IsAt(Entry entry, string file, int line) =>
        entry.Line == line && string.Equals(entry.File, file, StringComparison.OrdinalIgnoreCase);
}
