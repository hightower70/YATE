using YATE.Core.Emulation;
using YATE.Expansion.HBU;
using Xunit;

namespace YATE.Tests;

/// <summary>The parallel interface card, after the examples of its manual.</summary>
public sealed class HbuTests
{
    private const ushort Slot = 0x20; // of the second slot

    private readonly PortableTvcCore _core = new();
    private readonly HbuExpansion _expansion = new(1);

    public HbuTests()
    {
        _core.Expansions.SetInstalledExpansions([_expansion]);
    }

    private HbuCard Card => _expansion.Card;

    [Fact]
    public void All_ports_are_inputs_after_a_reset()
    {
        Initialize();
        Out(0, 0x55);
        _core.CardSlots.Reset();

        Assert.Equal(0x9b, Card.Control);
        Assert.Equal(0x00, Card.LinesA); // open pins of the 8255A at the inverters
        Assert.False(Card.Lsc);
        Assert.False(Card.Oac);
        Assert.Equal(0xff, In(0x5a - Slot)); // the TVC does not know the card
    }

    [Fact]
    public void Nothing_is_plugged_in()
    {
        Initialize();

        Assert.Equal(0x00, In(1)); // inverted
        Assert.Equal(0xff, In(4));
        Assert.Equal(0x03, In(8) & 0x03); // neither device is ready
        Assert.Equal(0x40, In(2) & 0x50);
    }

    [Fact]
    public void Port_A_and_the_handshake_outputs_are_inverted()
    {
        Out(3, 0x8a);
        Assert.True(Card.Lsc); // the mode clears the latches, which is why the manual goes on with OUT 1
        Out(3, 0x01);
        Assert.False(Card.Lsc);
        Assert.True(Card.Oac);

        Out(0, 0xa5);
        Assert.Equal(0x5a, Card.LinesA);
        Assert.Equal(0xa5, In(0));
        Out(3, 0x03);
        Assert.False(Card.Oac);
        Assert.False(Card.Lsc);
        Assert.Equal(0x03, In(2) & 0x03);
    }

    [Fact]
    public void Inputs_come_as_the_manual_draws_them()
    {
        Initialize();
        Card.Inputs = new HbuInputLines(0x3c, 0x81, Lac: false, Osc: false, NotReady: 0x02);

        Assert.Equal(0xc3, In(1));
        Assert.Equal(0x10, In(2) & 0x50); // the receiver is busy, there is no data
        Assert.Equal(0x81, In(4));
        Assert.Equal(0x02, In(8) & 0x03);

        Card.Inputs = Card.Inputs with { Lac = true, Osc = true };
        Assert.Equal(0x40, In(2) & 0x50);
    }

    [Fact]
    public void A_character_goes_out_with_the_handshake_of_the_manual()
    {
        Initialize();
        Card.Inputs = Card.Inputs with { NotReady = 0x02 };
        Assert.Equal(0, In(8) & 0x01);
        Assert.NotEqual(0, In(2) & 0x40);
        Out(0, 0x41);
        Out(3, 0x00);
        Assert.True(Card.Lsc);
        Assert.Equal(0x41, (byte)~Card.LinesA);

        Card.Inputs = Card.Inputs with { Lac = false };
        Assert.Equal(0, In(2) & 0x40);
        Out(3, 0x01);
        Assert.False(Card.Lsc);
    }

    [Fact]
    public void The_pane_shows_each_pin_once()
    {
        Initialize();
        Out(0, 0x7f);
        HbuExpansion? installed = _expansion;
        var pane = new HbuStatusPaneViewModel(() => installed);
        HbuPin[] pins = [.. pane.Groups.SelectMany(group => group.Pins)];

        // LSO, OAO and the two grounds are not signals of the program.
        Assert.Equal(Enumerable.Range(1, 34).Except([9, 11, 22, 25]), pins.Select(pin => pin.Number).Order());
        Assert.Equal(["AB7"], pins.Where(pin => pin.Name.StartsWith("AB") && pin.IsHigh).Select(pin => pin.Name));
        Assert.Contains("8Ah", pane.Mode);

        installed = null;
        pane.Refresh();
        Assert.All(pins, pin => Assert.Equal("-", pin.Level));
    }

    private void Initialize()
    {
        Out(3, 0x8a);
        Out(3, 0x01);
    }

    private void Out(int register, byte value) => _core.Ports.Write((ushort)(Slot + register), value);
    private byte In(int register) => _core.Ports.Read((ushort)(Slot + register));
}
