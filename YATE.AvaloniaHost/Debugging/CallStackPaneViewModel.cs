using System.Collections.Generic;
using System.Linq;
using YATE.Automation.Debugging;
using YATE.Core.Emulation;
using YATE.Core.Emulation.Debugging;

namespace YATE.AvaloniaHost.Debugging;

/// <param name="Name">The routine.</param>
/// <param name="Address">Where it is now, or where it called the next one.</param>
public sealed record CallStackItem(string Name, string AddressText, string Source, ushort Address);

public sealed class CallStackPaneViewModel : DebugPaneViewModel
{
    private IReadOnlyList<CallStackItem> _items = [];

    public CallStackPaneViewModel(DebuggerController debugger)
        : base(debugger, "CallStack", "Call Stack")
    {
    }

    public IReadOnlyList<CallStackItem> Items
    {
        get => _items;
        private set => SetProperty(ref _items, value);
    }

    public void Show(CallStackItem item) => Debugger.ShowCode(new TvcAddress(item.Address));

    protected override void Refresh()
    {
        if (Debugger.IsRunning)
        {
            Items = [];
            return;
        }

        lock (Debugger.Session.SyncRoot)
        {
            PortableTvcCore core = Debugger.Session.Core;
            IReadOnlyList<CallStackEntry> entries = CallStack.Read(core);
            ushort[] places = entries.Select(entry => entry.CallAddress).Prepend(core.Cpu.Registers.PC).ToArray();

            // Each routine was entered by the call of the next entry; the outermost one is not known.
            Items = places.Select((place, i) => new CallStackItem(
                GetName(i < entries.Count ? entries[i].Target : null, place),
                place.ToString("X4"),
                Debugger.Program.FindSource(place)?.ToString() ?? string.Empty,
                place)).ToArray();
        }
    }

    private string GetName(ushort? target, ushort place)
    {
        SymbolTable symbols = Debugger.Session.Debugger.Symbols;
        if (target is { } start && symbols.At(start, Debugger.Session.Core.Memory.Locate(start)) is { } symbol)
        {
            return symbol.Name;
        }

        // A jump table or JP (HL) can be between the call and the routine. In the program, the label before is a better name.
        if (Debugger.Program.FindSource(place) is not null &&
            symbols.Symbols.Where(s => s.IsLabel && s.Source == ProgramDebugger.ProgramSymbols && s.Address <= place).MaxBy(s => s.Address) is { } label)
        {
            return label.Name;
        }

        return target?.ToString("X4") ?? string.Empty;
    }
}
