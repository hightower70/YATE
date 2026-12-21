using System;
using System.Collections.Generic;
using System.Globalization;
using YATE.Core.Emulation.Debugging;

namespace YATE.AvaloniaHost.Debugging;

/// <param name="Time">T-states before the stop.</param>
/// <param name="Changed">The registers the instruction changed.</param>
/// <param name="Interrupt">An interrupt was taken after the instruction.</param>
public sealed record HistoryItem(string Time, string Code, string Instruction, string Changed, string Registers, bool Interrupt, TraceEntry Source);

/// <summary>The instructions that ran before the machine stopped, and the registers each changed.</summary>
public sealed class HistoryPaneViewModel : DebugPaneViewModel
{
    /// <summary>The trace of the debugger, while Record is on.</summary>
    public const int Capacity = 65_536;

    private const int MaxItems = 5000;

    private IReadOnlyList<HistoryItem> _items = [];
    private string _statusText = string.Empty;
    private string _filter = string.Empty;
    private ulong _shownTime = ulong.MaxValue;

    public HistoryPaneViewModel(DebuggerController debugger)
        : base(debugger, "History", "History")
    {
    }

    public bool IsRecording
    {
        get => Engine.TraceCapacity > 0;
        set
        {
            lock (Debugger.Session.SyncRoot)
            {
                if (value != Engine.TraceCapacity > 0)
                {
                    Engine.TraceCapacity = value ? Capacity : 0;
                }
            }

            _shownTime = ulong.MaxValue;
            Refresh();
        }
    }

    /// <summary>Rows whose address, name or instruction hold this text.</summary>
    public string Filter
    {
        get => _filter;
        set
        {
            if (SetProperty(ref _filter, value ?? string.Empty))
            {
                _shownTime = ulong.MaxValue;
                RefreshIfShown();
            }
        }
    }

    /// <summary>Oldest first.</summary>
    public IReadOnlyList<HistoryItem> Items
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
        get => Filter;
        set => Filter = value ?? string.Empty;
    }

    private TvcDebugger Engine => Debugger.Session.Debugger;

    public void Show(HistoryItem item)
    {
        TvcAddress address;
        lock (Debugger.Session.SyncRoot)
        {
            address = new MemoryView(Debugger.Session.Core.Memory).Find(item.Source.Location) is { } visible
                ? new TvcAddress(visible)
                : item.Source.Location;
        }

        Debugger.ShowCode(address);
    }

    protected override void Refresh()
    {
        OnPropertyChanged(nameof(IsRecording));
        if (!IsRecording)
        {
            Items = [];
            StatusText = "Switch on Record and run the program; it runs slower while it is on";
            return;
        }

        if (Debugger.IsRunning)
        {
            StatusText = "Recording; the instructions show when the machine stops";
            return;
        }

        var items = new List<HistoryItem>();
        int count;
        lock (Debugger.Session.SyncRoot)
        {
            ulong now = Debugger.Session.Core.TotalTStates;
            if (now == _shownTime)
            {
                return;
            }

            _shownTime = now;
            IReadOnlyList<TraceEntry> trace = Engine.GetTrace();
            count = trace.Count;
            TraceEntry next = Engine.GetNextTraceEntry();
            Func<TvcAddress, string?> getRoutine = Engine.Symbols.CreateRoutineLookup();
            for (int i = trace.Count - 1; i >= 0 && items.Count < MaxItems; i--)
            {
                HistoryItem item = CreateItem(trace[i], i + 1 < trace.Count ? trace[i + 1] : next, now, getRoutine);
                if (Matches(item))
                {
                    items.Add(item);
                }
            }
        }

        items.Reverse();
        Items = items;
        StatusText = count == 0 ? "Nothing yet; run the program"
            : _filter.Length > 0 ? $"{items.Count:N0} of the {count:N0} instructions recorded"
            : items.Count < count ? $"the newest {items.Count:N0} of {count:N0} instructions recorded"
            : $"{count:N0} instructions recorded";
    }

    private HistoryItem CreateItem(TraceEntry entry, TraceEntry after, ulong now, Func<TvcAddress, string?> getRoutine)
    {
        // The memory may hold something else now.
        DisassemblyLine line = Engine.Disassembler.Disassemble(entry.PC);
        byte[] bytes = BitConverter.GetBytes(entry.Bytes);
        int compared = Math.Min(bytes.Length, line.Bytes.Length);
        bool same = Debugger.Session.Core.Memory.Locate(entry.PC) == entry.Location &&
                    line.Bytes.AsSpan(0, compared).SequenceEqual(bytes.AsSpan(0, compared));
        string instruction = same ? line.Text + (line.Comment.Length > 0 ? "  ; " + line.Comment : string.Empty) : $"{Convert.ToHexString(bytes)} (replaced since)";

        return new HistoryItem(
            "-" + (now - entry.TStates).ToString("N0", CultureInfo.CurrentCulture),
            getRoutine(entry.Location) is { } name ? $"{entry.Location} {name}" : entry.Location.ToString(),
            instruction,
            string.Join(' ', TraceEntry.GetChanges(entry, after)),
            $"After it: AF {after.AF:X4}  BC {after.BC:X4}  DE {after.DE:X4}  HL {after.HL:X4}  IX {after.IX:X4}  IY {after.IY:X4}  SP {after.SP:X4}" +
            (after.Interrupts != entry.Interrupts ? "\nThen an interrupt was taken; SP and IFF also hold its changes." : string.Empty),
            after.Interrupts != entry.Interrupts,
            entry);
    }

    private bool Matches(HistoryItem item) => _filter.Length == 0 ||
        item.Code.Contains(_filter, StringComparison.OrdinalIgnoreCase) ||
        item.Instruction.Contains(_filter, StringComparison.OrdinalIgnoreCase);
}
