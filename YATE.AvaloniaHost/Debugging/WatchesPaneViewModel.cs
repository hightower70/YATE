using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using YATE.AvaloniaHost.ViewModels;
using YATE.Basic;
using YATE.Core.Emulation.Basic;

namespace YATE.AvaloniaHost.Debugging;

public sealed class WatchItem(string expression) : ViewModelBase
{
    private string _value = string.Empty;
    private bool _isChanged;

    public string Expression { get; } = expression;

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
/// Values of expressions such as <c>HL</c>, <c>[score]</c> or <c>w[1A00h]</c>. For a compiled BASIC program its variables
/// show their BASIC values (<c>A</c>, <c>N$</c>, <c>T(2)</c>), and <c>expression,basic</c> reads the 6 bytes at an address
/// as a BASIC number.
/// </summary>
public sealed class WatchesPaneViewModel : DebugPaneViewModel
{
    private string _newExpression = string.Empty;
    private ulong _time;

    public WatchesPaneViewModel(DebuggerController debugger)
        : base(debugger, "Watches", "Watches")
    {
    }

    public ObservableCollection<WatchItem> Items { get; } = new();

    public string NewExpression
    {
        get => _newExpression;
        set => SetProperty(ref _newExpression, value);
    }

    /// <summary>The expressions, one in each line.</summary>
    public override string? State
    {
        get => string.Join('\n', Items.Select(item => item.Expression));
        set
        {
            Items.Clear();
            foreach (string expression in value?.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) ?? [])
            {
                Items.Add(new WatchItem(expression));
            }
        }
    }

    public void Add()
    {
        if (string.IsNullOrWhiteSpace(_newExpression))
        {
            return;
        }

        Items.Add(new WatchItem(_newExpression.Trim()));
        NewExpression = string.Empty;
        Refresh();
    }

    public void Remove(IEnumerable<WatchItem> items)
    {
        foreach (WatchItem item in items.ToArray())
        {
            Items.Remove(item);
        }
    }

    protected override void Refresh()
    {
        lock (Debugger.Session.SyncRoot)
        {
            ulong time = Debugger.Session.Core.TotalTStates;
            foreach (WatchItem item in Items)
            {
                item.Update(Evaluate(item.Expression), time != _time);
            }

            _time = time;
        }
    }

    private const string BasicNumberSuffix = ",basic";

    private string Evaluate(string expression)
    {
        try
        {
            Func<ushort, byte> peek = TvcBasicVariables.RamReader(Debugger.Session.Core.Memory);
            if (expression.EndsWith(BasicNumberSuffix, StringComparison.OrdinalIgnoreCase))
            {
                long address = Debugger.Session.Debugger.Evaluate(expression[..^BasicNumberSuffix.Length]);
                return TvcBasicVariables.FormatNumber(TvcBasicVariables.ReadNumber(peek, (ushort)address));
            }

            if (Debugger.Program.DebugInfo is BasicDebugInfo basic && IsBasicVariable(basic, expression))
            {
                return TvcBasicVariables.Evaluate(peek, basic.ReadVariables(peek), expression);
            }

            long value = Debugger.Session.Debugger.Evaluate(expression);
            string character = value is >= 32 and < 127 ? $"  '{(char)value}'" : string.Empty;

            return value < 0 ? value.ToString() : $"{value.ToString(value > 0xff ? "X4" : "X2")}  {value}{character}";
        }
        catch (FormatException ex)
        {
            return ex.Message;
        }
    }

    private static bool IsBasicVariable(BasicDebugInfo basic, string expression)
    {
        int open = expression.IndexOf('(');
        string name = (open < 0 ? expression : expression[..open]).Trim();
        return basic.Variables.Any(v => string.Equals(v.Name, name, StringComparison.OrdinalIgnoreCase) && v.IsArray == open >= 0);
    }
}
