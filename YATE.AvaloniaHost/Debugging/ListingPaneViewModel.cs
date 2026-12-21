using System;
using System.IO;
using YATE.Automation.Debugging;
using YATE.Core.Emulation.Debugging;

namespace YATE.AvaloniaHost.Debugging;

/// <summary>Shows a listing (LST) of an assembler as it was written, with breakpoints and the line at PC.</summary>
public sealed class ListingPaneViewModel : CodePaneViewModel
{
    private const string ListingSymbols = "listing";

    private ListingFile? _listing;
    private string _matchText = string.Empty;
    private bool _isMismatch;

    public ListingPaneViewModel(DebuggerController debugger)
        : base(debugger, "Listing", "Listing (LST)")
    {
        Memory.Changed += LoadSymbols;
    }

    public override int RowCount => _listing?.Lines.Count ?? 0;
    public string FileName => _listing is null ? "No listing is open" : Path.GetFileName(_listing.Path);

    /// <summary>How much of the listing is in memory.</summary>
    public string MatchText
    {
        get => _matchText;
        private set => SetProperty(ref _matchText, value);
    }

    public bool IsMismatch
    {
        get => _isMismatch;
        private set => SetProperty(ref _isMismatch, value);
    }

    /// <summary>The memory and the file.</summary>
    public override string? State
    {
        get => _listing is null ? null : $"{Memory.View.GetPlace(Memory.View.BaseAddress)}|{_listing.Path}";
        set
        {
            string[] parts = value?.Split('|', 2) ?? [];
            if (parts.Length == 2 && TvcAddress.TryParse(parts[0], out TvcAddress place) && File.Exists(parts[1]))
            {
                Memory.Select(place.Bank, place.Page);
                Open(parts[1]);
            }
        }
    }

    public void Open(string path)
    {
        try
        {
            _listing = ListingFile.Load(path);
            StatusText = string.Empty;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException)
        {
            StatusText = $"{Path.GetFileName(path)}: {ex.Message}";
            return;
        }

        LoadSymbols();
        OnPropertyChanged(nameof(FileName));
        Debugger.RefreshPanes();
        FollowProgramCounter();
    }

    public override CodeRow GetRow(int row)
    {
        ListingLine line = _listing!.Lines[row];
        CodeText[] texts = [new(0, line.Text, line.Address is null ? CodeTextKind.Muted : CodeTextKind.Plain)];

        return line is { Address: { } address, Bytes.Length: > 0 }
            ? new CodeRow(GetMark(address, line.Bytes.Length), IsCurrent(address, line.Bytes.Length), texts)
            : new CodeRow(CodeMark.None, false, texts);
    }

    /// <summary>A listing stays as it is, so the number of a row can be its key; <see cref="FindRow"/> takes an address.</summary>
    public override int GetRowKey(int row) => -1 - row;

    public override int FindRow(int key) =>
        key < 0 ? Math.Min(-1 - key, RowCount - 1) : _listing?.FindRow((ushort)key) ?? -1;

    public override ushort? GetAddress(int row) =>
        _listing is not null && row >= 0 && row < RowCount && _listing.Lines[row] is { Bytes.Length: > 0 } line ? line.Address : null;

    public override void SelectionChanged(int firstRow, int lastRow)
    {
        base.SelectionChanged(firstRow, lastRow);
        if (GetAddress(firstRow) is { } address)
        {
            StatusText = Memory.View.GetPlace(address).ToString();
        }
    }

    protected override void RefreshRows(MemoryView view)
    {
        if (_listing is null)
        {
            return;
        }

        (int matching, int total) = _listing.Compare(view);
        IsMismatch = matching < total;
        MatchText = IsMismatch
            ? $"{total - matching} of {total} bytes differ from memory"
            : $"All {total} bytes are in memory";
    }

    private void LoadSymbols()
    {
        if (_listing is null)
        {
            return;
        }

        lock (Debugger.Session.SyncRoot)
        {
            Debugger.Program.AddSymbols(_listing, ListingSymbols, Memory.View);
        }
    }
}
