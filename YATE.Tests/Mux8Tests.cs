using YATE.Automation;
using YATE.AvaloniaExpansion;
using YATE.Core.Emulation.Serial;
using YATE.Expansion.HBS;
using YATE.Expansion.Mux8;
using Xunit;

namespace YATE.Tests;

/// <summary>The 8 line multiplexer: which lines get and give characters, its handshake, and serial ports of the host.</summary>
public sealed class Mux8Tests : IDisposable
{
    private const ushort Slot = 0x20; // of the second slot
    private const ushort Pitch = 0xfff - 7; // 1526 baud at x16

    private readonly List<TvcMachine> _machines = [];

    public void Dispose()
    {
        foreach (TvcMachine machine in _machines)
        {
            machine.Core.Expansions.SetInstalledExpansions([]);
            machine.Dispose();
        }
    }

    private (TvcMachine Machine, Mux8Expansion Card) PowerOn(Func<int, Mux8LineSettings> getLine, Func<string, IHostSerialPort>? open = null)
    {
        var card = new Mux8Expansion(1, [.. Enumerable.Range(0, 8).Select(getLine)], open);
        return (PowerOn(card), card);
    }

    private TvcMachine PowerOn(YATE.Core.Emulation.Expansions.IPortableTvcExpansion card)
    {
        var machine = new TvcMachine();
        _machines.Add(machine);
        machine.Core.Expansions.SetInstalledExpansions([card]);
        machine.Session.ColdReset();
        machine.Session.CompleteFastBoot();
        return machine;
    }

    private static Mux8LineSettings Host(int index) => new(SerialPeerKind.Host, 0);
    private static Mux8LineSettings HostWithoutFlow(int index) => new(SerialPeerKind.Host, 0, RtsFlow: false);
    private static Func<int, Mux8LineSettings> Only(int line, Mux8LineSettings settings) => i => i == line ? settings : Mux8LineSettings.GetDefault(i);

    private static void Type(TvcMachine machine, params string[] lines)
    {
        foreach (string line in lines)
        {
            machine.Type(KeyboardText.Parse(line + "\n"));
            machine.Session.RunFrames(30);
        }
    }

    private static string Screen(TvcMachine machine) => string.Join("\n", machine.ReadTextScreen());
    private static bool IsAtPrompt(TvcMachine machine) => Screen(machine).Split('\n').Last(row => row.Trim().Length > 0).Contains("ok");
    private static void Out(TvcMachine machine, int register, byte value) => machine.Core.Ports.Write((ushort)(Slot + register), value);
    private static byte In(TvcMachine machine, int register) => machine.Core.Ports.Read((ushort)(Slot + register));

    /// <summary>8 bits, no parity, 1 stop bit at x16, and everything on.</summary>
    private static void SetUp(TvcMachine machine)
    {
        machine.Core.Ports.Write(4, Pitch & 0xff);
        machine.Core.Ports.Write(5, Pitch >> 8);
        Out(machine, 1, 0x40);
        Out(machine, 1, 0x4e);
        Out(machine, 1, 0x27);
        machine.Session.RunFrames(1);
    }

    private static string ReadAll(TvcMachine machine, int frames = 8)
    {
        string text = string.Empty;
        ulong end = machine.Core.TotalTStates + (ulong)frames * 62500;
        while (machine.Core.TotalTStates < end)
        {
            ulong next = machine.Core.TotalTStates + 3000; // many times in a character
            while (machine.Core.TotalTStates < next)
            {
                machine.Session.StepInto();
            }

            if ((In(machine, 1) & 0x02) != 0)
            {
                text += (char)In(machine, 0);
            }
        }

        return text;
    }

    [Fact]
    public void The_TVC_takes_it_for_a_serial_card()
    {
        (TvcMachine machine, _) = PowerOn(Host);
        Assert.Equal(0b11_11_00_11, machine.Core.Ports.Read(0x5a));
    }

    [Fact]
    public void Characters_go_to_the_lines_that_are_not_turned_off()
    {
        (TvcMachine machine, Mux8Expansion card) = PowerOn(Host);
        SetUp(machine);
        Out(machine, 0, (byte)'A'); // to all of them after power on
        machine.Session.RunFrames(1);
        Out(machine, 8, 201); // the manual's example: 1, 2, 4 and 5
        Out(machine, 0, (byte)'B');
        machine.Session.RunFrames(1);
        Out(machine, 8, 0xff);
        Out(machine, 0, (byte)'C');
        machine.Session.RunFrames(1);

        Assert.Equal(["A", "AB", "AB", "A", "AB", "AB", "A", "A"], card.Lines.Select(line => line!.Kept));
    }

    [Fact]
    public void A_character_on_its_way_is_lost_when_the_lines_change()
    {
        (TvcMachine machine, Mux8Expansion card) = PowerOn(Host);
        SetUp(machine);
        Out(machine, 8, 0xfe);
        Out(machine, 0, (byte)'A');
        Out(machine, 8, 0xfd);
        machine.Session.RunFrames(1);
        Assert.Equal(0x04, In(machine, 1) & 0x04);
        Out(machine, 0, (byte)'B');
        machine.Session.RunFrames(1);

        Assert.Equal(string.Empty, card.Lines[0]!.Kept);
        Assert.Equal("B", card.Lines[1]!.Kept);
    }

    [Fact]
    public void One_line_is_received_and_the_others_wait_for_RTS()
    {
        (TvcMachine machine, Mux8Expansion card) = PowerOn(Host);
        SetUp(machine);
        for (int i = 0; i < 8; i++)
        {
            card.Lines[i]!.Queue([(byte)('0' + i), (byte)('a' + i)]);
        }

        Assert.Equal("0a", ReadAll(machine));
        Out(machine, 4, 0xfd); // only the low three bits count
        Assert.Equal("5f", ReadAll(machine));
        Out(machine, 4, 2);
        Assert.Equal("2c", ReadAll(machine));
        Out(machine, 1, 0x05); // RTS off
        Out(machine, 4, 3);
        Assert.Equal(string.Empty, ReadAll(machine));
    }

    [Fact]
    public void Without_flow_control_what_comes_on_other_lines_is_lost()
    {
        (TvcMachine machine, Mux8Expansion card) = PowerOn(HostWithoutFlow);
        SetUp(machine);
        card.Lines[1]!.Queue("lost"u8);
        machine.Session.RunFrames(1);
        Out(machine, 4, 1);
        card.Lines[1]!.Queue("seen"u8);
        Assert.Equal("seen", ReadAll(machine));
    }

    [Fact]
    public void DSR_is_on_when_all_lines_that_are_sent_to_are_ready()
    {
        (TvcMachine machine, _) = PowerOn(Only(6, Host(6)));
        SetUp(machine);
        Assert.Equal(0, In(machine, 1) & 0x80);
        Out(machine, 8, 0xbf);
        Assert.Equal(0x80, In(machine, 1) & 0x80);
        Out(machine, 8, 0xbe);
        Assert.Equal(0, In(machine, 1) & 0x80);
        Out(machine, 8, 0xff);
        Assert.Equal(0x80, In(machine, 1) & 0x80);
    }

    [Fact]
    public void BASIC_lists_to_a_line_once_the_unplugged_ones_are_off()
    {
        (TvcMachine machine, Mux8Expansion card) = PowerOn(Only(3, Host(3)));
        Type(machine, "10 PRINT 42*2", "OUT 40,247", "LIST #6");
        machine.Session.RunFrames(100);
        Assert.Contains("PRINT 42*2", card.Lines[3]!.Kept);
        Assert.True(IsAtPrompt(machine));

        Type(machine, "OUT 40,0", "LIST #6");
        machine.Session.RunFrames(100);
        Assert.False(IsAtPrompt(machine)); // it waits for the unplugged ones
    }

    [Fact]
    public void A_reset_turns_all_lines_on_again()
    {
        (TvcMachine machine, Mux8Expansion card) = PowerOn(Host);
        Out(machine, 8, 0x55);
        Out(machine, 4, 6);
        machine.Core.CardSlots.Reset();
        Assert.Equal(0, card.Card.DisabledLines);
        Assert.Equal(0, card.Card.ReceiveLine);
    }

    [Fact]
    public async Task Another_TVC_with_a_serial_card_loads_a_program_over_TCP()
    {
        (TvcMachine center, Mux8Expansion card) = PowerOn(Only(2, new Mux8LineSettings(SerialPeerKind.Listen, 0)));
        TvcMachine station = PowerOn(new HbsExpansion(0, HbsOperationMode.SerialPort, HbsMouseProtocol.Microsoft, "", 4, 4,
            SerialPeerKind.Connect, card.Lines[2]!.Port));
        for (int i = 0; i < 200 && !card.Lines[2]!.IsConnected; i++)
        {
            await Task.Delay(10);
        }

        Assert.True(card.Lines[2]!.IsConnected);
        Type(station, "LOAD #6");
        Type(center, "10 PRINT \"FROM\";6*7", "OUT 40,251", "SAVE #6");
        for (int i = 0; i < 100 && !IsAtPrompt(station); i++)
        {
            center.Session.RunFrames(10);
            await Task.Delay(10);
            station.Session.RunFrames(10);
        }

        Type(station, "RUN");
        Assert.Contains("FROM 42", Screen(station));
    }

    [Fact]
    public void A_serial_port_follows_the_TVC()
    {
        var ports = new List<FakeSerialPort>();
        (TvcMachine machine, Mux8Expansion card) = PowerOn(
            Only(4, new Mux8LineSettings(SerialPeerKind.SerialPort, 0, "COM7")),
            name =>
            {
                ports.Add(new FakeSerialPort(name));
                return ports[^1];
            });
        FakeSerialPort port = Assert.Single(ports);
        Assert.Equal("COM7", port.Name);
        Assert.Equal(SerialFormat.Default, port.Format);

        // The ROM's own settings: SPEED 7 is 9600 baud, format 7Eh is 8 bits, even parity, 1 stop bit.
        Type(machine, "OUT 40,239", "OUT 36,4", "POKE 2921,7", "POKE 2922,126", "10 REM X", "OPEN #6:OUTPUT", "LIST #6"); // OPEN sets them
        machine.Session.RunFrames(50);
        Assert.Empty(port.Written); // CTS and DSR are off
        Assert.Contains("not ready", card.Lines[4]!.Describe());
        port.IsPeerReady = true;
        machine.Session.RunFrames(50);
        Assert.Contains("REM X", new string([.. port.Written.Select(value => (char)value)]));
        Assert.Equal(new SerialFormat(9600, 8, true, true, 2), port.Format);

        // RTS only for the line that is received.
        Type(machine, "NEW", "10 GET #6:A$", "20 PRINT \"GOT \";A$", "RUN");
        Assert.True(port.RequestToSend);
        port.Receive((byte)'Q');
        machine.Session.RunFrames(30);
        Assert.Contains("GOT Q", Screen(machine));
        Out(machine, 1, 0x27);
        Out(machine, 4, 0);
        machine.Session.RunFrames(1);
        Assert.False(port.RequestToSend);
        Out(machine, 4, 4);
        machine.Session.RunFrames(1);
        Assert.True(port.RequestToSend);

        port.Unplug();
        Assert.False(card.Lines[4]!.IsConnected);
        Assert.True(port.IsDisposed);
    }

    [Fact]
    public void A_serial_port_that_cannot_be_used_leaves_the_line_unplugged()
    {
        // The real one, with a name that no computer has.
        (_, Mux8Expansion card) = PowerOn(Only(0, new Mux8LineSettings(SerialPeerKind.SerialPort, 0, "NOSUCHPORT")));
        Assert.Contains("NOSUCHPORT", card.LineErrors[0]);
        Assert.False(card.Lines[0]!.IsConnected);
        Assert.Null(card.LineErrors[1]);
    }

    [Theory]
    [InlineData(0xee, 1205, "1200 baud, 8N2")]
    [InlineData(0x7a, 9750, "9600 baud, 7E1")]
    [InlineData(0x9f, 300, "300 baud, 8O1.5")]
    [InlineData(0xee, 1000, null)]
    public void A_format_has_a_usual_rate(byte mode, double rate, string? expected)
    {
        Assert.Equal(expected, SerialFormat.FromUsart(mode, rate)?.ToString());
    }

    [Fact]
    public void The_settings_of_the_page_are_those_of_the_card()
    {
        var settings = new Dictionary<string, string>();
        Mux8ConfigurationViewModel page = Mux8ConfigurationViewModel.FromSettings(settings, [new ExpansionSerialPortInfo("COM3", "COM3")]);
        Assert.All(page.Lines, line => Assert.False(line.IsPlugged));
        page.Lines[7].Peer = page.Lines[7].Peers.First(peer => peer.Kind == SerialPeerKind.SerialPort);
        page.Lines[7].SerialPortName = "COM3";
        page.Lines[7].RtsFlow = false;
        page.Lines[7].Host = "tvc2";
        page.AllowsNetwork = true;
        page.Save(settings);

        Assert.Equal(new Mux8LineSettings(SerialPeerKind.SerialPort, SerialLine.DefaultPort + 7, "COM3", false, "tvc2", true), Mux8LineSettings.Read(settings, 7));
        Assert.Equal(Mux8LineSettings.GetDefault(0) with { AllowsNetwork = true }, Mux8LineSettings.Read(settings, 0)); // the card's

        // A port that is not there now stays chosen.
        page = Mux8ConfigurationViewModel.FromSettings(settings, []);
        Assert.Equal(["COM3"], page.Lines[7].SerialPorts);
    }
}
