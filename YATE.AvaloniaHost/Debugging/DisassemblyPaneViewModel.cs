using System;
using System.Collections.Generic;
using System.Linq;
using YATE.Core.Emulation.Debugging;

namespace YATE.AvaloniaHost.Debugging;

public sealed class DisassemblyPaneViewModel : CodePaneViewModel
{
    private const int BytesColumn = 5;
    private const int LabelColumn = 17;
    private const int InstructionColumn = 35;
    private const int TimeColumn = 57;
    private const int CommentColumn = 65;

    private DisassemblyListing? _listing;

    public DisassemblyPaneViewModel(DebuggerController debugger, string id, string title)
        : base(debugger, id, title)
    {
    }

    public override int RowCount => _listing?.Lines.Count ?? 0;

    /// <summary>The place that is selected.</summary>
    public override string? State
    {
        get => Memory.View.GetPlace(PendingAddress ?? GetAddress(SelectedRow) ?? Memory.View.BaseAddress).ToString();
        set
        {
            if (value is not null && TvcAddress.TryParse(value, out TvcAddress place))
            {
                Memory.Select(place.Bank, place.Page);
                PendingAddress = Memory.View.Find(place);
            }
        }
    }

    public override CodeRow GetRow(int row)
    {
        DisassemblyLine line = _listing!.Lines[row];
        CodeText[] texts =
        [
            new(0, line.Address.ToString("X4"), CodeTextKind.Address),
            new(BytesColumn, string.Join(' ', line.Bytes.Select(b => b.ToString("X2"))), CodeTextKind.Muted),
            new(LabelColumn, Shorten(line.Label, InstructionColumn - LabelColumn - 1), CodeTextKind.Label),
            new(InstructionColumn, line.Text, CodeTextKind.Instruction),
            new(TimeColumn, FormatTime(line), CodeTextKind.Muted),
            new(CommentColumn, line.Comment, CodeTextKind.Muted)
        ];

        return new CodeRow(GetMark(line.Address, line.Bytes.Length), IsCurrent(line.Address, line.Bytes.Length), texts);
    }

    public override int GetRowKey(int row) => _listing!.Lines[row].Address;
    public override int FindRow(int key) => _listing?.FindIndex(key) ?? -1;
    public override ushort? GetAddress(int row) => row >= 0 && row < RowCount ? _listing!.Lines[row].Address : null;

    /// <summary>Goes to the address in the instruction, such as the routine it calls.</summary>
    public override void Activate(int row)
    {
        if (row >= 0 && row < RowCount && _listing!.Lines[row].Target is { } target)
        {
            // Inside a bank, stay there if the address belongs to it.
            GoTo(Memory.View.Contains(target) ? Memory.View.GetPlace(target) : new TvcAddress(target));
        }
    }

    public override void SelectionChanged(int firstRow, int lastRow)
    {
        base.SelectionChanged(firstRow, lastRow);
        if (_listing is null || firstRow < 0 || lastRow >= RowCount)
        {
            return;
        }

        DisassemblyLine[] lines = _listing.Lines.Skip(firstRow).Take(lastRow - firstRow + 1).ToArray();
        int shortest = lines.Sum(line => line.AlternativeTStates > 0 ? Math.Min(line.TStates, line.AlternativeTStates) : line.TStates);
        int longest = lines.Sum(line => Math.Max(line.TStates, line.AlternativeTStates));
        TvcAddress place = lines[0].Location with { Page = Memory.View.Page };
        string time = shortest == longest ? $"{shortest} T" : $"{shortest} to {longest} T";
        StatusText = lines.Length == 1
            ? $"{place}   {time}"
            : $"{place}   {lines.Length} instructions, {lines.Sum(line => line.Bytes.Length)} bytes, {time} without wait states";
    }

    protected override void RefreshRows(MemoryView view)
    {
        TvcDebugger engine = Debugger.Session.Debugger;
        IEnumerable<ushort> starts = engine.Symbols.Symbols.Where(symbol => symbol.IsLabel)
            .Select(symbol => view.Find(symbol.Location))
            .Append(CurrentAddress)
            .OfType<ushort>()
            .Concat(BreakpointAddresses);
        _listing = DisassemblyListing.Create(view, engine.Symbols, starts, _listing);
    }

    private static string FormatTime(DisassemblyLine line) =>
        line.TStates == 0 ? string.Empty
        : line.AlternativeTStates == 0 ? line.TStates.ToString()
        : $"{line.TStates}/{line.AlternativeTStates}";

    private static string Shorten(string text, int length) => text.Length <= length ? text : text[..(length - 1)] + "…";
}
