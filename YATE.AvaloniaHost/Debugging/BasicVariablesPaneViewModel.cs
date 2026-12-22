using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using YATE.AvaloniaHost.ViewModels;
using YATE.Basic;
using YATE.Core.Emulation.Basic;

namespace YATE.AvaloniaHost.Debugging;

/// <summary>A variable or a watch of an interpreted BASIC program, with its value when the machine stopped.</summary>
public sealed class BasicVariableItem(string name) : ViewModelBase
{
    private string _value = string.Empty;
    private bool _isChanged;

    public string Name { get; } = name;

    public string Value
    {
        get => _value;
        private set => SetProperty(ref _value, value);
    }

    /// <summary>The value was another one when the machine stopped before.</summary>
    public bool IsChanged
    {
        get => _isChanged;
        private set => SetProperty(ref _isChanged, value);
    }

    public void Update(string value, bool machineHasRun)
    {
        if (machineHasRun)
        {
            IsChanged = _value.Length > 0 && value != _value;
        }

        Value = value;
    }
}

/// <summary>
/// The variables of the BASIC 1.2 program in memory, read from the interpreter's symbol table, and watches such as
/// <c>A</c>, <c>N$</c> or <c>B(2,3)</c>. For a compiled program it also reads the arrays, which the compiler keeps
/// outside the symbol table. It reads when the machine stops and never writes.
/// </summary>
public sealed class BasicVariablesPaneViewModel : DebugPaneViewModel
{
    private string _newWatch = string.Empty;
    private string _status = string.Empty;
    private ulong _time;

    public BasicVariablesPaneViewModel(DebuggerController debugger)
        : base(debugger, "BasicVariables", "BASIC Variables")
    {
    }

    public ObservableCollection<BasicVariableItem> Watches { get; } = new();
    public ObservableCollection<BasicVariableItem> Variables { get; } = new();

    public string NewWatch
    {
        get => _newWatch;
        set => SetProperty(ref _newWatch, value);
    }

    /// <summary>Why there is nothing to show, or the line the program runs.</summary>
    public string Status
    {
        get => _status;
        private set => SetProperty(ref _status, value);
    }

    /// <summary>The watches, one in each line.</summary>
    public override string? State
    {
        get => string.Join('\n', Watches.Select(item => item.Name));
        set
        {
            Watches.Clear();
            foreach (string watch in value?.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) ?? [])
            {
                Watches.Add(new BasicVariableItem(watch));
            }
        }
    }

    public void Add()
    {
        if (string.IsNullOrWhiteSpace(_newWatch))
        {
            return;
        }

        Watches.Add(new BasicVariableItem(_newWatch.Trim().ToUpperInvariant()));
        NewWatch = string.Empty;
        Refresh();
    }

    /// <summary>Adds a variable of the list to the watches.</summary>
    public void Watch(BasicVariableItem variable)
    {
        if (Watches.All(w => w.Name != variable.Name))
        {
            Watches.Add(new BasicVariableItem(variable.Name));
            Refresh();
        }
    }

    public void Remove(IEnumerable<BasicVariableItem> items)
    {
        foreach (BasicVariableItem item in items.ToArray())
        {
            Watches.Remove(item);
        }
    }

    protected override void Refresh()
    {
        if (Debugger.IsRunning)
        {
            return; // read when it stops
        }

        IReadOnlyList<TvcBasicVariable> variables;
        string[] values;
        string status;
        bool hasRun;
        string[] watchValues;
        lock (Debugger.Session.SyncRoot)
        {
            var memory = Debugger.Session.Core.Memory;
            ulong time = Debugger.Session.Core.TotalTStates;
            hasRun = time != _time;
            _time = time;
            if (!TvcBasicLines.IsSupported(memory))
            {
                Status = "Only for BASIC 1.2: switch the TVC to the ROM of BASIC 1.2";
                Variables.Clear();
                return;
            }

            Func<ushort, byte> peek = TvcBasicVariables.RamReader(memory);
            BasicDebugInfo? compiled = Debugger.Program.DebugInfo as BasicDebugInfo;
            variables = compiled?.ReadVariables(peek) ?? TvcBasicVariables.Read(peek);
            values = variables.Select(v => TvcBasicVariables.Format(peek, v)).ToArray();
            watchValues = Watches.Select(w => TvcBasicVariables.Evaluate(peek, variables, w.Name)).ToArray();
            int? interpretedLine = compiled?.OwnsVariables(peek) == true ? null : TvcBasicLines.GetCurrentLine(memory);
            status = interpretedLine is not null ? $"The program runs line {interpretedLine}"
                : compiled is not null ? compiled.FindLine(Debugger.Session.Core.Cpu.Registers.PC) is { } compiledLine ? $"The compiled program is in line {compiledLine.Number}" : "Compiled program"
                : "No program runs";
        }

        Status = $"{status}; {variables.Count} variables";
        for (int i = 0; i < Watches.Count; i++)
        {
            Watches[i].Update(watchValues[i], hasRun);
        }

        // Keep the items of variables that are still there, so that a change can be marked
        var old = new Dictionary<string, BasicVariableItem>(StringComparer.Ordinal);
        foreach (BasicVariableItem item in Variables)
        {
            old.TryAdd(item.Name, item); // memory may hold a name twice
        }

        Variables.Clear();
        for (int i = 0; i < variables.Count; i++)
        {
            BasicVariableItem item = old.GetValueOrDefault(variables[i].Name) ?? new BasicVariableItem(variables[i].Name);
            old.Remove(item.Name);
            item.Update(values[i], hasRun);
            Variables.Add(item);
        }
    }
}
