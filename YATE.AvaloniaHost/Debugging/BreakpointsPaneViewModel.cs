using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using YATE.AvaloniaHost.ViewModels;
using YATE.Core.Emulation.Debugging;

namespace YATE.AvaloniaHost.Debugging;

public sealed record BreakpointKindChoice(string Name, BreakpointKind Kind)
{
    public bool HasAddress => Kind is BreakpointKind.Execute or BreakpointKind.MemoryRead or BreakpointKind.MemoryWrite or BreakpointKind.MemoryAccess;
    public bool HasNumber => Kind is BreakpointKind.PortRead or BreakpointKind.PortWrite or BreakpointKind.RasterLine;
}

public sealed class BreakpointItem : ViewModelBase
{
    private readonly BreakpointsPaneViewModel _owner;

    public BreakpointItem(BreakpointsPaneViewModel owner, Breakpoint breakpoint, string place)
    {
        _owner = owner;
        Breakpoint = breakpoint;
        Place = place;
        Details = Describe(breakpoint);
    }

    public Breakpoint Breakpoint { get; }
    public string Place { get; }
    public string Details { get; }
    public string Hits => Breakpoint.HitCount == 0 ? string.Empty : $"{Breakpoint.HitCount}×";

    public bool IsEnabled
    {
        get => Breakpoint.Enabled;
        set => _owner.SetEnabled(Breakpoint, value);
    }

    public void Update()
    {
        OnPropertyChanged(nameof(Hits));
        OnPropertyChanged(nameof(IsEnabled));
    }

    private static string Describe(Breakpoint breakpoint)
    {
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(breakpoint.Condition))
        {
            parts.Add($"if {breakpoint.Condition}");
        }

        if (breakpoint.IgnoreCount > 0)
        {
            parts.Add($"skip {breakpoint.IgnoreCount}");
        }

        if (breakpoint.LogMessage is not null)
        {
            parts.Add($"log \"{breakpoint.LogMessage}\"");
        }
        else if (breakpoint.Trace)
        {
            parts.Add("trace");
        }

        return string.Join(", ", parts);
    }
}

public sealed class BreakpointsPaneViewModel : DebugPaneViewModel
{
    private BreakpointItem? _selectedItem;
    private BreakpointKindChoice _kind;
    private string _where = string.Empty;
    private string _condition = string.Empty;
    private string _ignoreCount = string.Empty;
    private string _logMessage = string.Empty;
    private bool _isTrace;
    private string _statusText = string.Empty;
    private string _logText = string.Empty;

    public BreakpointsPaneViewModel(DebuggerController debugger)
        : base(debugger, "Breakpoints", "Breakpoints")
    {
        _kind = Kinds[0];
    }

    public IReadOnlyList<BreakpointKindChoice> Kinds { get; } =
    [
        new("Execute", BreakpointKind.Execute),
        new("Memory read", BreakpointKind.MemoryRead),
        new("Memory write", BreakpointKind.MemoryWrite),
        new("Memory read or write", BreakpointKind.MemoryAccess),
        new("Port read", BreakpointKind.PortRead),
        new("Port write", BreakpointKind.PortWrite),
        new("Interrupt", BreakpointKind.Interrupt),
        new("Raster line", BreakpointKind.RasterLine)
    ];

    public ObservableCollection<BreakpointItem> Items { get; } = new();

    /// <summary>Its values are copied to the fields below, to change them.</summary>
    public BreakpointItem? SelectedItem
    {
        get => _selectedItem;
        set
        {
            if (!SetProperty(ref _selectedItem, value))
            {
                return;
            }

            OnPropertyChanged(nameof(HasSelection));
            if (value?.Breakpoint is { } breakpoint)
            {
                Kind = GetKind(breakpoint);
                Where = Kind.HasNumber ? FormatNumber(breakpoint)
                    : Kind.HasAddress ? $"{breakpoint.Address}{FormatLength(breakpoint)}"
                    : string.Empty;
                Condition = breakpoint.Condition ?? string.Empty;
                IgnoreCount = breakpoint.IgnoreCount == 0 ? string.Empty : breakpoint.IgnoreCount.ToString(CultureInfo.InvariantCulture);
                LogMessage = breakpoint.LogMessage ?? string.Empty;
                IsTrace = breakpoint.Trace;
            }
        }
    }

    public bool HasSelection => _selectedItem is not null;

    public BreakpointKindChoice Kind
    {
        get => _kind;
        set
        {
            if (value is not null && SetProperty(ref _kind, value))
            {
                OnPropertyChanged(nameof(NeedsPlace));
            }
        }
    }

    public bool NeedsPlace => _kind.HasAddress || _kind.HasNumber;

    /// <summary>An address, <c>address+length</c> with the length in hex, a port or a raster line.</summary>
    public string Where
    {
        get => _where;
        set => SetProperty(ref _where, value);
    }

    public string Condition
    {
        get => _condition;
        set => SetProperty(ref _condition, value);
    }

    public string IgnoreCount
    {
        get => _ignoreCount;
        set => SetProperty(ref _ignoreCount, value);
    }

    public string LogMessage
    {
        get => _logMessage;
        set => SetProperty(ref _logMessage, value);
    }

    /// <summary>Write each hit to the log and run on.</summary>
    public bool IsTrace
    {
        get => _isTrace;
        set => SetProperty(ref _isTrace, value);
    }

    public string StatusText
    {
        get => _statusText;
        private set => SetProperty(ref _statusText, value);
    }

    /// <summary>The last messages of breakpoints that log.</summary>
    public string LogText
    {
        get => _logText;
        private set
        {
            if (SetProperty(ref _logText, value))
            {
                OnPropertyChanged(nameof(HasLog));
            }
        }
    }

    public bool HasLog => _logText.Length > 0;

    public void Add()
    {
        if (TryCreate() is { } breakpoint)
        {
            AddToEngine(breakpoint, null);
        }
    }

    /// <summary>Replaces the selected breakpoint by one with the values of the fields.</summary>
    public void Change()
    {
        if (_selectedItem is { } item && TryCreate() is { } breakpoint)
        {
            AddToEngine(breakpoint, item.Breakpoint);
        }
    }

    public void Remove()
    {
        if (_selectedItem is { } item)
        {
            ChangeEngine(engine => engine.Remove(item.Breakpoint.Id));
        }
    }

    public void RemoveAll() => ChangeEngine(engine => engine.RemoveAll());

    public void ClearLog() => ChangeEngine(engine => engine.ClearLog());

    public void ShowSelected()
    {
        if (_selectedItem?.Breakpoint is { } breakpoint && GetKind(breakpoint).HasAddress)
        {
            Debugger.ShowCode(breakpoint.Address);
        }
    }

    internal void SetEnabled(Breakpoint breakpoint, bool enabled)
    {
        if (breakpoint.Enabled != enabled)
        {
            ChangeEngine(engine => engine.SetEnabled(breakpoint.Id, enabled));
        }
    }

    protected override void Refresh()
    {
        lock (Debugger.Session.SyncRoot)
        {
            TvcDebugger engine = Debugger.Session.Debugger;
            if (!Items.Select(item => item.Breakpoint).SequenceEqual(engine.Breakpoints))
            {
                int? selected = _selectedItem?.Breakpoint.Id;
                Items.Clear();
                foreach (Breakpoint breakpoint in engine.Breakpoints)
                {
                    Items.Add(new BreakpointItem(this, breakpoint, Describe(breakpoint)));
                }

                SelectedItem = Items.FirstOrDefault(item => item.Breakpoint.Id == selected);
            }

            LogText = string.Join(Environment.NewLine, engine.Log);
        }

        foreach (BreakpointItem item in Items)
        {
            item.Update();
        }
    }

    private string Describe(Breakpoint breakpoint)
    {
        BreakpointKindChoice kind = GetKind(breakpoint);
        if (!kind.HasAddress)
        {
            return $"{kind.Name} {(kind.HasNumber ? FormatNumber(breakpoint) : string.Empty)}";
        }

        TvcAddress address = breakpoint.Address;
        string? name = Debugger.Session.Debugger.Symbols.At(address.Address, address with { Page = null })?.Name;
        string? line = address.Bank is null ? Debugger.Program.FindSource(address.Address)?.ToString() : null;
        string place = string.Join("  ", new[] { $"{address}{FormatLength(breakpoint)}", name, line }.Where(text => text is not null));

        return breakpoint.Kind == BreakpointKind.Execute ? place : $"{kind.Name} {place}";
    }

    private Breakpoint? TryCreate()
    {
        try
        {
            TvcAddress address = default;
            int length = 1;
            int number = 0;
            if (_kind.HasAddress)
            {
                (address, length) = ParseRange(_where.Trim());
            }
            else if (_kind.HasNumber)
            {
                number = ParseNumber(_where.Trim());
            }

            int ignoreCount = 0;
            if (!string.IsNullOrWhiteSpace(_ignoreCount) &&
                !int.TryParse(_ignoreCount.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out ignoreCount))
            {
                throw new FormatException("The number of hits to skip is not a number.");
            }

            return new Breakpoint
            {
                Kind = _kind.Kind,
                Address = address,
                Length = length,
                Number = number,
                Condition = string.IsNullOrWhiteSpace(_condition) ? null : _condition.Trim(),
                IgnoreCount = ignoreCount,
                LogMessage = string.IsNullOrWhiteSpace(_logMessage) ? null : _logMessage,
                Trace = _isTrace
            };
        }
        catch (FormatException ex)
        {
            StatusText = ex.Message;
            return null;
        }
    }

    private void AddToEngine(Breakpoint breakpoint, Breakpoint? replaced)
    {
        try
        {
            ChangeEngine(engine =>
            {
                engine.Add(breakpoint);
                if (replaced is not null)
                {
                    engine.SetEnabled(breakpoint.Id, replaced.Enabled);
                    engine.Remove(replaced.Id);
                }
            });
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException)
        {
            StatusText = ex.Message;
            return;
        }

        SelectedItem = Items.FirstOrDefault(item => item.Breakpoint.Id == breakpoint.Id);
    }

    private void ChangeEngine(Action<TvcDebugger> change)
    {
        lock (Debugger.Session.SyncRoot)
        {
            change(Debugger.Session.Debugger);
        }

        StatusText = string.Empty;
        Debugger.RefreshPanes();
    }

    private (TvcAddress Address, int Length) ParseRange(string text)
    {
        int plus = text.LastIndexOf('+');
        if (plus > 0 && int.TryParse(text[(plus + 1)..], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out int length) && length > 0)
        {
            return (Debugger.ParseAddress(text[..plus].Trim()), length);
        }

        return (Debugger.ParseAddress(text), 1);
    }

    /// <summary>Ports are written in hex, raster lines in decimal.</summary>
    private int ParseNumber(string text)
    {
        bool isLine = _kind.Kind == BreakpointKind.RasterLine;

        return int.TryParse(text, isLine ? NumberStyles.None : NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out int number)
            ? number
            : throw new FormatException(isLine ? "Give the raster line as a decimal number." : "Give the port in hex, 0 to FF.");
    }

    private BreakpointKindChoice GetKind(Breakpoint breakpoint) => Kinds.First(choice => choice.Kind == breakpoint.Kind);

    private static string FormatLength(Breakpoint breakpoint) => breakpoint.Length > 1 ? $"+{breakpoint.Length:X}" : string.Empty;

    private static string FormatNumber(Breakpoint breakpoint) =>
        breakpoint.Number.ToString(breakpoint.Kind == BreakpointKind.RasterLine ? "D" : "X2", CultureInfo.InvariantCulture);
}
