using System;
using System.Collections.Generic;
using System.Linq;
using YATE.Core.Emulation.Debugging;

namespace YATE.AvaloniaHost.Debugging;

/// <summary>What the disassembly and the listing have in common: lines with addresses, breakpoints and the line at PC.</summary>
public abstract class CodePaneViewModel : DebugPaneViewModel, ICodeRows
{
    private readonly Stack<TvcAddress> _history = new();
    private Dictionary<ushort, bool> _breakpoints = new();
    private bool _isFollowing = true;
    private string _goToText = string.Empty;
    private string _statusText = string.Empty;

    protected CodePaneViewModel(DebuggerController debugger, string id, string title)
        : base(debugger, id, title)
    {
        Memory = new MemorySelectorViewModel(debugger.Session.Core.Memory);
        Memory.Changed += Refresh;
    }

    public event Action? RowsChanged;
    public event Action<int>? RowRequested;

    public MemorySelectorViewModel Memory { get; }
    public abstract int RowCount { get; }

    /// <summary>PC in this memory, or null while the machine runs or PC is elsewhere.</summary>
    protected ushort? CurrentAddress { get; private set; }

    /// <summary>First line of the selection, or -1.</summary>
    protected int SelectedRow { get; private set; } = -1;

    /// <summary>The address to show as soon as there is a view.</summary>
    protected ushort? PendingAddress { get; set; }

    protected IEnumerable<ushort> BreakpointAddresses => _breakpoints.Keys;

    /// <summary>Show the line at PC whenever the machine stops.</summary>
    public bool IsFollowing
    {
        get => _isFollowing;
        set => SetProperty(ref _isFollowing, value);
    }

    public string GoToText
    {
        get => _goToText;
        set => SetProperty(ref _goToText, value);
    }

    public string StatusText
    {
        get => _statusText;
        protected set => SetProperty(ref _statusText, value);
    }

    public abstract CodeRow GetRow(int row);
    public abstract int GetRowKey(int row);
    public abstract int FindRow(int key);

    /// <summary>The address of a line, or null if it has none.</summary>
    public abstract ushort? GetAddress(int row);

    public virtual void SelectionChanged(int firstRow, int lastRow) => SelectedRow = firstRow;

    public virtual void Activate(int row) => ToggleBreakpoint(row);

    public override void AttachView()
    {
        base.AttachView();
        if (PendingAddress is { } address)
        {
            PendingAddress = null;
            Show(address);
        }
        else
        {
            FollowProgramCounter();
        }
    }

    public void ToggleBreakpoint(int row)
    {
        if (GetAddress(row) is { } address)
        {
            Debugger.ToggleBreakpoint(Memory.View, address);
        }
    }

    public void RunTo(int row)
    {
        if (GetAddress(row) is { } address)
        {
            Debugger.RunTo(Memory.View.GetPlace(address));
        }
    }

    public void SetNextInstruction(int row)
    {
        if (GetAddress(row) is { } address)
        {
            Debugger.SetProgramCounter(Memory.View, address);
        }
    }

    public void GoTo(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        try
        {
            GoTo(Debugger.ParseAddress(text.Trim(), Memory.View));
        }
        catch (FormatException ex)
        {
            StatusText = ex.Message;
        }
    }

    public void GoTo(TvcAddress place, bool remember = true)
    {
        if (remember && SelectedRow >= 0 && GetAddress(SelectedRow) is { } from)
        {
            _history.Push(Memory.View.GetPlace(from));
        }

        ushort? address = FindInMemory(place);
        if (address is null)
        {
            // Another memory is needed. A plain address is one the CPU sees.
            Memory.Select(place.Bank, place.Page);
            address = FindInMemory(place);
        }

        if (address is not { } found || !Show(found))
        {
            StatusText = $"{place} is not shown here.";
        }
    }

    public void GoBack()
    {
        if (_history.TryPop(out TvcAddress place))
        {
            GoTo(place, remember: false);
        }
    }

    public void GoToProgramCounter()
    {
        Refresh();
        if (CurrentAddress is not { } address || !Show(address))
        {
            StatusText = Debugger.IsRunning ? "The machine is running." : "PC is not in this memory.";
        }
    }

    /// <summary>The machine has stopped.</summary>
    public void FollowProgramCounter()
    {
        if (IsShown && IsFollowing && CurrentAddress is { } address)
        {
            Show(address);
        }
    }

    protected bool Show(ushort address)
    {
        int row = FindRow(address);
        if (row < 0)
        {
            return false;
        }

        RowRequested?.Invoke(row);

        return true;
    }

    protected bool IsCurrent(ushort address, int length) => CurrentAddress is { } pc && pc >= address && pc < address + length;

    protected CodeMark GetMark(ushort address, int length)
    {
        for (int i = 0; i < length; i++)
        {
            if (_breakpoints.TryGetValue((ushort)(address + i), out bool enabled))
            {
                return enabled ? CodeMark.Breakpoint : CodeMark.DisabledBreakpoint;
            }
        }

        return CodeMark.None;
    }

    protected override void Refresh()
    {
        lock (Debugger.Session.SyncRoot)
        {
            Memory.UpdatePages();
            MemoryView view = Memory.View;
            CurrentAddress = Debugger.IsRunning ? null : view.Find(Debugger.Session.Core.Cpu.Registers.PC);
            _breakpoints = new Dictionary<ushort, bool>();
            foreach (Breakpoint breakpoint in Debugger.Session.Debugger.Breakpoints.Where(b => b.Kind == BreakpointKind.Execute))
            {
                if (view.Find(breakpoint.Address) is { } address)
                {
                    _breakpoints[address] = breakpoint.Enabled || _breakpoints.GetValueOrDefault(address);
                }
            }

            RefreshRows(view);
        }

        RowsChanged?.Invoke();
    }

    /// <summary>Reads the machine. The session is locked.</summary>
    protected abstract void RefreshRows(MemoryView view);

    private ushort? FindInMemory(TvcAddress place)
    {
        lock (Debugger.Session.SyncRoot)
        {
            return Memory.View.Find(place);
        }
    }
}
