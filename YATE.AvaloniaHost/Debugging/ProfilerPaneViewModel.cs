using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using YATE.Automation.Debugging;
using YATE.Core.Emulation.Debugging;

namespace YATE.AvaloniaHost.Debugging;

/// <param name="Share">For the bar, 0 to 100.</param>
public sealed record ProfilerItem(string Name, string PercentText, double Share, string Details, string Source, TvcAddress Location);

/// <summary>Where the time goes: measuring can be switched on and off while the machine runs.</summary>
public sealed class ProfilerPaneViewModel : DebugPaneViewModel
{
    private const int MaxItems = 200;

    private IReadOnlyList<ProfilerItem> _items = [];
    private ProfileGrouping _grouping;
    private string _statusText = string.Empty;

    public ProfilerPaneViewModel(DebuggerController debugger)
        : base(debugger, "Profiler", "Profiler")
    {
    }

    public IReadOnlyList<ProfileGrouping> Groupings { get; } = [ProfileGrouping.Routine, ProfileGrouping.Line, ProfileGrouping.Instruction];

    public ProfileGrouping Grouping
    {
        get => _grouping;
        set
        {
            if (SetProperty(ref _grouping, value))
            {
                RefreshIfShown();
            }
        }
    }

    public bool IsMeasuring
    {
        get => Engine.IsProfiling;
        set
        {
            lock (Debugger.Session.SyncRoot)
            {
                Engine.IsProfiling = value;
            }

            Refresh();
        }
    }

    public IReadOnlyList<ProfilerItem> Items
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
        get => Grouping.ToString();
        set => Grouping = Groupings.FirstOrDefault(grouping => grouping.ToString() == value);
    }

    private TvcDebugger Engine => Debugger.Session.Debugger;

    public void Clear()
    {
        lock (Debugger.Session.SyncRoot)
        {
            Engine.Profiler.Clear();
        }

        Refresh();
    }

    public void Show(ProfilerItem item)
    {
        TvcAddress address;
        lock (Debugger.Session.SyncRoot)
        {
            // The source belongs to the address the CPU sees.
            address = new MemoryView(Debugger.Session.Core.Memory).Find(item.Location) is { } visible ? new TvcAddress(visible) : item.Location;
        }

        Debugger.ShowCode(address);
    }

    protected override void Refresh()
    {
        lock (Debugger.Session.SyncRoot)
        {
            Profiler profiler = Engine.Profiler;
            Items = Debugger.Program.GetProfile(Grouping, MaxItems).Select(entry => new ProfilerItem(
                entry.Name,
                entry.Percent.ToString("0.0", CultureInfo.CurrentCulture) + " %",
                entry.Percent,
                $"{entry.TStates:N0} T, {entry.Instructions:N0} instructions",
                GetSource(entry),
                entry.Location)).ToArray();
            StatusText = profiler.TotalInstructions == 0
                ? "Switch on Measure and run the program"
                : $"{(double)profiler.TotalTStates / Core.Emulation.PortableTvcCore.CpuClock:0.00} s measured";
        }

        OnPropertyChanged(nameof(IsMeasuring));
    }

    private string GetSource(ProfileEntry entry)
    {
        SourceLine? source = Debugger.Program.FindSource(entry.Location);

        return Grouping == ProfileGrouping.Line ? source?.ReadText() ?? string.Empty : source?.ToString() ?? string.Empty;
    }
}
