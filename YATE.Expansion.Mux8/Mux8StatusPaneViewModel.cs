using System.ComponentModel;
using System.Runtime.CompilerServices;
using YATE.Core.Emulation.Chips;
using YATE.Core.Emulation.Serial;

namespace YATE.Expansion.Mux8;

/// <summary>The lines of the card that is in, and its registers.</summary>
public sealed class Mux8StatusPaneViewModel : Mux8Notifier
{
    private string _state = string.Empty;
    private string _registers = string.Empty;
    private string _uart = string.Empty;
    private Mux8LineRow? _selectedLine;

    public Mux8StatusPaneViewModel()
    {
        Lines = [.. Enumerable.Range(0, Mux8Expansion.LineCount).Select(i => new Mux8LineRow(i))];
        _selectedLine = Lines[0];
        Refresh();
    }

    public IReadOnlyList<Mux8LineRow> Lines { get; }
    public Mux8LineRow? SelectedLine { get => _selectedLine; set => SetProperty(ref _selectedLine, value); }
    public string State { get => _state; private set => SetProperty(ref _state, value); }
    public string Registers { get => _registers; private set => SetProperty(ref _registers, value); }
    public string Uart { get => _uart; private set => SetProperty(ref _uart, value); }

    public void Refresh()
    {
        Mux8Expansion? expansion = Mux8Expansion.Installed;
        foreach (Mux8LineRow line in Lines)
        {
            line.Refresh(expansion);
        }

        if (expansion is null)
        {
            State = "The card is not in.";
            Registers = Uart = string.Empty;
            return;
        }

        Mux8Card card = expansion.Card;
        I8251 uart = card.Uart;
        int slot = expansion.SlotIndex;
        State = $"Slot {slot}, ports {slot + 1:X}0h-{slot + 1:X}8h. DSR is {(card.IsDataSetReady ? "on: the TVC can send." : "off: a line that is sent to is not ready.")}";
        Registers = $"X4 receive {card.ReceiveLine:X2}h   X8 disable {card.DisabledLines:X2}h";
        byte status = (byte)(uart.InterruptFlags | (card.IsDataSetReady ? 0x80 : 0));
        Uart = uart.IsModeWritePending
            ? $"8251A waits for its mode   status {status:X2}h"
            : $"8251A mode {uart.Control:X2}h   command {uart.Command:X2}h   status {status:X2}h   {Math.Round(card.BaudRate):0} baud";
    }
}

public sealed class Mux8LineRow : Mux8Notifier
{
    private readonly int _index;
    private bool _isSentTo;
    private bool _isReceived;
    private bool _isReady;
    private string _description = string.Empty;

    public Mux8LineRow(int index)
    {
        _index = index;
    }

    public string Name => _index.ToString();
    public bool IsSentTo { get => _isSentTo; private set => SetProperty(ref _isSentTo, value); }
    public bool IsReceived { get => _isReceived; private set => SetProperty(ref _isReceived, value); }
    public bool IsReady { get => _isReady; private set => SetProperty(ref _isReady, value); }
    public string Description { get => _description; private set => SetProperty(ref _description, value); }

    internal SerialLine? Line { get; private set; }
    internal string? Error { get; private set; }

    internal void Refresh(Mux8Expansion? expansion)
    {
        Line = expansion?.Lines[_index];
        Error = expansion?.LineErrors[_index];
        IsSentTo = expansion is not null && (expansion.Card.DisabledLines & (1 << _index)) == 0;
        IsReceived = expansion?.Card.ReceiveLine == _index;
        IsReady = expansion is not null && (expansion.Card.ReadyLines & (1 << _index)) != 0;
        Description = Error ?? Line?.Describe() ?? string.Empty;
    }
}

public abstract class Mux8Notifier : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected void SetProperty<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (!EqualityComparer<T>.Default.Equals(field, value))
        {
            field = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }
    }
}
