using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using YATE.Automation;
using YATE.Automation.Debugging;
using YATE.Basic;
using YATE.Core.Emulation;
using YATE.Core.Emulation.Debugging;

namespace YATE.AvaloniaHost.Debugging;

/// <param name="Share">For the bar, 0 to 100.</param>
public sealed record ProfilerItem(
    string Name, string Self, double Share, string Total, string Count, string Average, string Longest, string Source, ProfileEntry Entry);

/// <summary>A routine that calls the selected one, or is called by it.</summary>
public sealed record ProfilerCallItem(string Name, string Percent, string Count);

public sealed record ProfileGroupingChoice(string Name, ProfileGrouping Grouping, string CountTitle);

public sealed record ProfileOrderChoice(string Name, ProfileOrder Order);

/// <summary>
/// Where the time goes: measuring can be switched on and off while the machine runs. The editors show the times of their
/// lines, too, through <see cref="DebuggerController.UpdateProfileMarks"/>.
/// </summary>
public sealed class ProfilerPaneViewModel : DebugPaneViewModel
{
    private const int MaxItems = 200;
    private const int MaxCalls = 30;
    private const string WithoutMarks = "NoMarks";

    private IReadOnlyList<ProfilerItem> _items = [];
    private ProfilerItem? _selectedItem;
    private ProfileReport? _report;
    private double _frames; // when the items were measured
    private ProfileGroupingChoice _grouping;
    private ProfileOrderChoice _order;
    private bool _marksEditors = true;
    private string _statusText = string.Empty;

    public ProfilerPaneViewModel(DebuggerController debugger)
        : base(debugger, "Profiler", "Profiler")
    {
        _grouping = Groupings[0];
        _order = Orders[0];
    }

    public IReadOnlyList<ProfileGroupingChoice> Groupings { get; } =
    [
        new("Routines", ProfileGrouping.Routine, "Calls"),
        new("Source lines", ProfileGrouping.Line, "Executed"),
        new("BASIC lines", ProfileGrouping.Basic, "Executed"),
        new("Instructions", ProfileGrouping.Instruction, "Executed")
    ];

    public IReadOnlyList<ProfileOrderChoice> Orders { get; } = [new("Own time", ProfileOrder.Self), new("Time with calls", ProfileOrder.Total)];

    public ProfileGroupingChoice Grouping
    {
        get => _grouping;
        set
        {
            if (value is not null && SetProperty(ref _grouping, value))
            {
                OnPropertyChanged(nameof(IsRoutine));
                RefreshIfShown();
            }
        }
    }

    public ProfileOrderChoice Order
    {
        get => _order;
        set
        {
            if (value is not null && SetProperty(ref _order, value))
            {
                RefreshIfShown();
                Debugger.UpdateProfileMarks();
            }
        }
    }

    public bool IsRoutine => Grouping.Grouping == ProfileGrouping.Routine;

    /// <summary>Show the times beside the lines in the editors.</summary>
    public bool MarksEditors
    {
        get => _marksEditors;
        set
        {
            if (SetProperty(ref _marksEditors, value))
            {
                Debugger.UpdateProfileMarks();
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

    public ProfilerItem? SelectedItem
    {
        get => _selectedItem;
        set
        {
            if (SetProperty(ref _selectedItem, value))
            {
                ShowDetails();
            }
        }
    }

    public string StatusText
    {
        get => _statusText;
        private set => SetProperty(ref _statusText, value);
    }

    public string Details { get; private set; } = string.Empty;
    public IReadOnlyList<ProfilerCallItem> Callers { get; private set; } = [];
    public IReadOnlyList<ProfilerCallItem> Callees { get; private set; } = [];
    public bool HasDetails => Details.Length > 0;
    public bool HasCalls => Callers.Count + Callees.Count > 0;

    public override string? State
    {
        get => $"{Grouping.Grouping};{Order.Order}{(MarksEditors ? string.Empty : ";" + WithoutMarks)}";
        set
        {
            string[] parts = (value ?? string.Empty).Split(';');
            Grouping = Groupings.FirstOrDefault(choice => choice.Grouping.ToString() == parts[0]) ?? Groupings[0];
            Order = Orders.FirstOrDefault(choice => parts.Contains(choice.Order.ToString())) ?? Orders[0];
            MarksEditors = !parts.Contains(WithoutMarks);
        }
    }

    private TvcDebugger Engine => Debugger.Session.Debugger;

    public void Clear()
    {
        lock (Debugger.Session.SyncRoot)
        {
            Engine.ClearProfile();
        }

        Refresh();
        Debugger.UpdateProfileMarks();
    }

    /// <summary>Shows the code of an entry, or its line in the BASIC editor.</summary>
    public void Show(ProfilerItem item)
    {
        if (Grouping.Grouping == ProfileGrouping.Basic)
        {
            Debugger.ShowBasicLine?.Invoke(int.Parse(item.Name, CultureInfo.InvariantCulture));
            return;
        }

        TvcAddress address;
        lock (Debugger.Session.SyncRoot)
        {
            // The source belongs to the address the CPU sees.
            address = new MemoryView(Debugger.Session.Core.Memory).Find(item.Entry.Location) is { } visible
                ? new TvcAddress(visible)
                : item.Entry.Location;
        }

        Debugger.ShowCode(address);
    }

    public void ShowRoutine(ProfilerCallItem call) => SelectedItem = Items.FirstOrDefault(item => item.Name == call.Name) ?? SelectedItem;

    public void SaveCsv(string path)
    {
        try
        {
            string csv;
            lock (Debugger.Session.SyncRoot)
            {
                csv = Debugger.Program.Profile.ToCsv(Grouping.Grouping);
            }

            File.WriteAllText(path, csv, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true)); // Excel needs the mark for Hungarian
            StatusText = $"Saved {Path.GetFileName(path)}";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            StatusText = $"Not saved: {ex.Message}";
        }
    }

    protected override void Refresh()
    {
        string? selected = SelectedItem?.Name;
        lock (Debugger.Session.SyncRoot)
        {
            ProgramProfile profile = Debugger.Program.Profile;
            ProfileGrouping grouping = Grouping.Grouping;
            _frames = profile.Frames;
            _report = grouping == ProfileGrouping.Basic ? null : profile.CreateReport(grouping);
            IReadOnlyList<ProfileEntry> entries = _report?.GetEntries(MaxItems, Order.Order) ?? profile.GetEntries(grouping, MaxItems, Order.Order);
            Func<ProfileEntry, string> getSource = grouping == ProfileGrouping.Basic && Debugger.Program.DebugInfo is BasicDebugInfo { File: null }
                ? ReadFromBasicEditor()
                : profile.CreateSourceReader(grouping);
            Items = entries.Select(entry => new ProfilerItem(
                entry.Name, Percent(entry.Percent), Order.Order == ProfileOrder.Total ? entry.TotalPercent : entry.Percent, Percent(entry.TotalPercent),
                entry.Count == 0 ? string.Empty : entry.Count.ToString("N0", CultureInfo.CurrentCulture),
                entry.Calls?.Average.ToString("N0", CultureInfo.CurrentCulture) ?? string.Empty,
                entry.Calls?.Longest.ToString("N0", CultureInfo.CurrentCulture) ?? string.Empty,
                getSource(entry), entry)).ToArray();
            StatusText = DescribeStatus(profile, entries.Count);
        }

        _selectedItem = Items.FirstOrDefault(item => item.Name == selected);
        OnPropertyChanged(nameof(SelectedItem));
        ShowDetails();
        OnPropertyChanged(nameof(IsMeasuring));
    }

    private Func<ProfileEntry, string> ReadFromBasicEditor()
    {
        var lines = new Dictionary<string, string>();
        foreach (string line in (Debugger.ReadBasicEditor?.Invoke() ?? string.Empty).Split('\n'))
        {
            string text = line.Trim();
            int digits = text.TakeWhile(char.IsAsciiDigit).Count();
            lines.TryAdd(text[..digits], text[digits..].TrimStart());
        }

        return entry => lines.GetValueOrDefault(entry.Name, string.Empty);
    }

    private string DescribeStatus(ProgramProfile profile, int count)
    {
        Profiler profiler = Engine.Profiler;
        if (profile.IsEmpty)
        {
            return IsMeasuring ? "Run the program" : "Switch on Measure and run the program";
        }

        if (count == 0)
        {
            return profile.ExplainNoBasic();
        }

        double all = profiler.TotalTStates;
        ulong interrupts = profiler.GetInterruptTStates();

        return $"{all / PortableTvcCore.CpuClock:0.00} s measured" +
            (interrupts > 0 ? $", {100 * interrupts / all:0.0} % in interrupts" : string.Empty) +
            (profiler.WaitingTStates > 0 ? $", {100 * profiler.WaitingTStates / all:0.0} % waiting in HALT" : string.Empty) +
            (profiler.IsCallTreeFull ? ". Too many ways through the calls: the times with calls are too small" : string.Empty);
    }

    private void ShowDetails()
    {
        Details = string.Empty;
        Callers = Callees = [];
        if (SelectedItem is { } item)
        {
            double perFrame = item.Entry.TotalTStates / Math.Max(_frames, 1e-9);
            Details = $"{item.Name}: {perFrame:N0} T-states in each frame, {100 * perFrame / TvcMachine.TStatesPerFrame:0.0} % of it" +
                (item.Entry.Calls is not { } calls ? string.Empty
                    : calls.Shortest == calls.Longest ? $". Each call takes {calls.Shortest:N0}"
                    : $". One call takes {calls.Shortest:N0} to {calls.Longest:N0}, {calls.Average:N0} on average");
            if (_report is { } report && Grouping.Grouping is ProfileGrouping.Routine or ProfileGrouping.Line)
            {
                Callers = IsRoutine ? Describe(report.GetCallers(item.Name)) : [];
                Callees = Describe(report.GetCallees(item.Name));
            }
        }

        OnPropertyChanged(nameof(Details));
        OnPropertyChanged(nameof(HasDetails));
        OnPropertyChanged(nameof(Callers));
        OnPropertyChanged(nameof(Callees));
        OnPropertyChanged(nameof(HasCalls));
    }

    private static ProfilerCallItem[] Describe(IReadOnlyList<ProfileCall> calls) => calls
        .Take(MaxCalls)
        .Select(call => new ProfilerCallItem(call.Name, Percent(call.Percent), $"{call.Count:N0} ×"))
        .ToArray();

    private static string Percent(double percent) => percent.ToString("0.0", CultureInfo.CurrentCulture) + " %";
}
