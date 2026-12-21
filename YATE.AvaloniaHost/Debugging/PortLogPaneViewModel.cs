using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using YATE.Core.Emulation.Debugging;

namespace YATE.AvaloniaHost.Debugging;

public sealed record PortLogItem(
    string Time, string Elapsed, string Beam, string Code, string Access, string Description, string Repeats, PortAccess Source);

/// <summary>What the program reads from the ports and writes to them.</summary>
public sealed class PortLogPaneViewModel : DebugPaneViewModel
{
    private const int MaxItems = 1000;

    private IReadOnlyList<PortLogItem> _items = [];
    private string _statusText = string.Empty;
    private string _ports = string.Empty;
    private string _direction;
    private PortFilter _filter = new();
    private string? _filterError;
    private long _shownVersion = -1;

    public PortLogPaneViewModel(DebuggerController debugger)
        : base(debugger, "PortLog", "Port Log")
    {
        _direction = Directions[0];
    }

    public IReadOnlyList<string> Directions { get; } = ["All", "Reads", "Writes"];

    public string Direction
    {
        get => _direction;
        set
        {
            if (value is not null && SetProperty(ref _direction, value))
            {
                ChangeFilter();
            }
        }
    }

    /// <summary>See <see cref="PortFilter"/>.</summary>
    public string Ports
    {
        get => _ports;
        set
        {
            if (SetProperty(ref _ports, value ?? string.Empty))
            {
                ChangeFilter();
            }
        }
    }

    public bool IsRecording
    {
        get => Engine.IsLoggingPorts;
        set
        {
            lock (Debugger.Session.SyncRoot)
            {
                Engine.IsLoggingPorts = value;
            }

            Refresh();
        }
    }

    /// <summary>Oldest first.</summary>
    public IReadOnlyList<PortLogItem> Items
    {
        get => _items;
        private set => SetProperty(ref _items, value);
    }

    public string StatusText
    {
        get => _statusText;
        private set => SetProperty(ref _statusText, value);
    }

    public override string? State
    {
        get => $"{Direction}|{Ports}";
        set
        {
            string[] parts = (value ?? string.Empty).Split('|', 2);
            Direction = Directions.Contains(parts[0]) ? parts[0] : Directions[0];
            Ports = parts.Length > 1 ? parts[1] : string.Empty;
        }
    }

    private TvcDebugger Engine => Debugger.Session.Debugger;

    public void Clear()
    {
        lock (Debugger.Session.SyncRoot)
        {
            Engine.PortLog.Clear();
        }

        Refresh();
    }

    public void Show(PortLogItem item)
    {
        TvcAddress address;
        lock (Debugger.Session.SyncRoot)
        {
            // The source belongs to the address the CPU sees.
            address = new MemoryView(Debugger.Session.Core.Memory).Find(item.Source.Location) is { } visible
                ? new TvcAddress(visible)
                : item.Source.Location;
        }

        Debugger.ShowCode(address);
    }

    protected override void Refresh()
    {
        OnPropertyChanged(nameof(IsRecording));
        IReadOnlyList<PortAccess> accesses;
        Func<TvcAddress, string?> getRoutine;
        int count;
        lock (Debugger.Session.SyncRoot)
        {
            PortLog log = Engine.PortLog;
            count = log.Count;
            if (log.Version == _shownVersion)
            {
                UpdateStatus(count);
                return;
            }

            _shownVersion = log.Version;
            accesses = log.GetNewest(MaxItems, _filter);
            getRoutine = Engine.Symbols.CreateRoutineLookup();
        }

        var items = new PortLogItem[accesses.Count];
        for (int i = 0; i < items.Length; i++)
        {
            items[i] = CreateItem(accesses[i], i == 0 ? null : accesses[i - 1], getRoutine);
        }

        Items = items;
        UpdateStatus(count);
    }

    private static PortLogItem CreateItem(PortAccess access, PortAccess? previous, Func<TvcAddress, string?> getRoutine) => new(
        access.TStates.ToString("N0", CultureInfo.CurrentCulture),
        previous is { } before && access.TStates >= before.TStates
            ? "+" + (access.TStates - before.TStates).ToString("N0", CultureInfo.CurrentCulture)
            : string.Empty,
        $"{access.Line}.{access.Character:00}",
        getRoutine(access.Location) is { } name ? $"{access.Location} {name}" : access.Location.ToString(),
        $"{(access.IsWrite ? "OUT" : "IN ")} {access.Port:X2} {(access.IsWrite ? "←" : "→")} {access.Value:X2}",
        access.Description,
        access.Count > 1 ? $"× {access.Count:N0}" : string.Empty,
        access);

    private void ChangeFilter()
    {
        try
        {
            _filter = new PortFilter(Ports, Direction == Directions[0] ? null : Direction == Directions[2]);
            _filterError = null;
        }
        catch (FormatException ex)
        {
            _filterError = ex.Message; // the last good filter stays
        }

        _shownVersion = -1;
        RefreshIfShown();
    }

    private void UpdateStatus(int count) => StatusText = _filterError ??
        (count == 0 ? IsRecording ? "Nothing yet" : "Switch on Record and run the program"
        : Items.Count == MaxItems ? $"the newest {MaxItems:N0} of {count:N0} recorded"
        : $"{Items.Count:N0} of {count:N0} recorded");
}
