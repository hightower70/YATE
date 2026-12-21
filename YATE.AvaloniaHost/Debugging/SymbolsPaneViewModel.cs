using System;
using System.Collections.Generic;
using System.Linq;
using YATE.Core.Emulation.Debugging;

namespace YATE.AvaloniaHost.Debugging;

public sealed record SymbolItem(Symbol Symbol)
{
    public string Location { get; } = Symbol.Location.ToString();
    public string Description { get; } = Symbol.Comment.Length > 0 ? Symbol.Comment : Symbol.Source;
}

/// <summary>Names of the ROM, the system variables, the program and the listing.</summary>
public sealed class SymbolsPaneViewModel : DebugPaneViewModel
{
    private IReadOnlyList<SymbolItem> _all = [];
    private IReadOnlyList<SymbolItem> _items = [];
    private string _filter = string.Empty;
    private int _version = -1;

    public SymbolsPaneViewModel(DebuggerController debugger)
        : base(debugger, "Symbols", "Symbols")
    {
    }

    public IReadOnlyList<SymbolItem> Items
    {
        get => _items;
        private set => SetProperty(ref _items, value);
    }

    /// <summary>A part of a name, an address or a comment.</summary>
    public string Filter
    {
        get => _filter;
        set
        {
            if (SetProperty(ref _filter, value))
            {
                ApplyFilter();
            }
        }
    }

    public void ShowCode(SymbolItem item) => Debugger.ShowDisassembly(item.Symbol.Location);

    public void ShowMemory(SymbolItem item) => Debugger.ShowMemory(item.Symbol.Location);

    protected override void Refresh()
    {
        lock (Debugger.Session.SyncRoot)
        {
            SymbolTable symbols = Debugger.Session.Debugger.Symbols;
            if (symbols.Version == _version)
            {
                return;
            }

            _version = symbols.Version;
            _all = symbols.Symbols.OrderBy(symbol => symbol.Name, StringComparer.OrdinalIgnoreCase)
                .Select(symbol => new SymbolItem(symbol))
                .ToArray();
        }

        ApplyFilter();
    }

    private void ApplyFilter()
    {
        string filter = _filter.Trim();
        Items = filter.Length == 0
            ? _all
            : _all.Where(item => Contains(item.Symbol.Name) || Contains(item.Location) || Contains(item.Description)).ToArray();

        bool Contains(string text) => text.Contains(filter, StringComparison.OrdinalIgnoreCase);
    }
}
