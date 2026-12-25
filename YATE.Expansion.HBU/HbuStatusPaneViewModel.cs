using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace YATE.Expansion.HBU;

/// <summary>The registers of the card and the level of each pin of its connector.</summary>
public sealed class HbuStatusPaneViewModel : INotifyPropertyChanged
{
    // The pin of each bit, bit 7 first.
    private static readonly int[] s_pinsA = [1, 8, 2, 3, 6, 4, 7, 5];
    private static readonly int[] s_pinsB = [18, 20, 17, 21, 19, 15, 16, 14];
    private static readonly int[] s_pinsC = [32, 30, 31, 29, 27, 33, 34, 28];

    private string _state = string.Empty;
    private string _mode = string.Empty;
    private string _ports = string.Empty;

    private readonly Func<HbuExpansion?> _getExpansion;

    public HbuStatusPaneViewModel()
        : this(() => HbuExpansion.Installed)
    {
    }

    internal HbuStatusPaneViewModel(Func<HbuExpansion?> getExpansion)
    {
        _getExpansion = getExpansion;
        Groups =
        [
            new("Output port A (OUT X0h, inverted)", CreateByte("AB", s_pinsA, "output, PA{0} inverted", card => card.LinesA)),
            new("Its handshake",
            [
                new("LSC", 10, "output, PC0 inverted: 1 tells the output device that there is data", card => card.Lsc),
                new("LAC", 13, "input, PC6: 0 when the output device has taken the data", card => card.Inputs.Lac),
                new("LAO", 12, "input, bit 0 of X8h as the TVC reads it: 0 when the output device is ready", card => (card.Inputs.NotReady & 1) != 0)
            ]),
            new("Input port B (IN X1h, inverted)", CreateByte("BB", s_pinsB, "input, PB{0} inverted", card => card.Inputs.B)),
            new("Its handshake",
            [
                new("OSC", 23, "input, PC4 inverted: 1 when the input device has data", card => card.Inputs.Osc),
                new("OAC", 24, "output, PC1 inverted: 0 tells the input device that its data was taken", card => card.Oac),
                new("OSO", 26, "input, bit 1 of X8h as the TVC reads it: 0 when the input device is ready", card => (card.Inputs.NotReady & 2) != 0)
            ]),
            new("8 bit input port (IN X4h)", CreateByte("C", s_pinsC, "input, bit {0} of X4h as the TVC reads it", card => card.Inputs.C))
        ];
        Refresh();
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public IReadOnlyList<HbuPinGroup> Groups { get; }
    public string State { get => _state; private set => SetProperty(ref _state, value); }
    public string Mode { get => _mode; private set => SetProperty(ref _mode, value); }
    public string Ports { get => _ports; private set => SetProperty(ref _ports, value); }

    public void Refresh()
    {
        HbuExpansion? expansion = _getExpansion();
        HbuCard? card = expansion?.Card;
        foreach (HbuPin pin in Groups.SelectMany(group => group.Pins))
        {
            pin.Refresh(card);
        }

        if (card is null)
        {
            State = "The card is not in.";
            Mode = Ports = string.Empty;
            return;
        }

        int slot = expansion!.SlotIndex;
        byte control = card.Control;
        State = $"Slot {slot}, ports {slot + 1:X}0h-{slot + 1:X}8h. Nothing is plugged in: open inputs are 1.";
        Mode = $"8255A mode {control:X2}h: A {Direction(0x10)}, B {Direction(0x02)}, C7-4 {Direction(0x08)}, C3-0 {Direction(0x01)}" +
            ((control & 0x64) != 0 ? ". The card supports mode 0 only; this is shown as mode 0."
                : card.IsModeOfManual ? "." : ". The card is wired for 8Ah.");
        Ports = $"PA {card.PortA:X2}h   PB {card.PortB:X2}h   PC {card.PortC:X2}h";

        string Direction(int inputBit) => (control & inputBit) != 0 ? "in" : "out";
    }

    private static HbuPin[] CreateByte(string name, int[] pins, string description, Func<HbuCard, byte> getLines) =>
    [
        .. pins.Select((pin, i) => new HbuPin(name + (7 - i), pin, string.Format(description, 7 - i), card => (getLines(card) >> (7 - i) & 1) != 0))
    ];

    private void SetProperty(ref string field, string value, [CallerMemberName] string? propertyName = null)
    {
        if (field != value)
        {
            field = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }
    }
}

public sealed record HbuPinGroup(string Title, IReadOnlyList<HbuPin> Pins);

public sealed class HbuPin : INotifyPropertyChanged
{
    private readonly Func<HbuCard, bool> _getLevel;
    private bool? _level;

    internal HbuPin(string name, int number, string description, Func<HbuCard, bool> getLevel)
    {
        Name = name;
        Number = number;
        Tip = $"{name}, pin {number}: {description}";
        _getLevel = getLevel;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Name { get; }
    public int Number { get; }
    public string Tip { get; }
    public string Level => _level switch { true => "1", false => "0", null => "-" };
    public bool IsHigh => _level == true;

    internal void Refresh(HbuCard? card)
    {
        bool? level = card is null ? null : _getLevel(card);
        if (level != _level)
        {
            _level = level;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Level)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsHigh)));
        }
    }
}
