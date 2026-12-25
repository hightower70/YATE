using System.Net;
using System.Net.Sockets;
using System.Text;
using YATE.Automation;
using YATE.Core.Emulation.Chips;
using YATE.Core.Emulation.Serial;
using YATE.Core.Emulation.States;
using YATE.Expansion.HBS;
using Xunit;

namespace YATE.Tests;

/// <summary>The serial card's 8251A on the bus clock, and the far end of its cable: YATE itself or a TCP peer.</summary>
public sealed class SerialLineTests : IDisposable
{
    private readonly List<TvcMachine> _machines = [];

    public void Dispose()
    {
        foreach (TvcMachine machine in _machines)
        {
            machine.Core.Expansions.SetInstalledExpansions([]);
            machine.Dispose();
        }
    }

    // --- The USART by itself ---

    private sealed class FakeLine : II8251Line
    {
        public bool IsConnected { get; set; } = true;
        public bool WaitsForRequestToSend { get; set; }
        public Queue<byte> Incoming { get; } = new();
        public List<byte> Sent { get; } = [];
        public int Taken { get; private set; }

        public bool TryTake(out byte value)
        {
            bool has = Incoming.TryDequeue(out value);
            Taken += has ? 1 : 0;
            return has;
        }

        public void Send(byte value) => Sent.Add(value);
    }

    private static I8251 Commanded(byte mode, byte command, FakeLine line)
    {
        var uart = new I8251();
        uart.Reset();
        uart.PortWrite(1, mode, line);
        uart.PortWrite(1, command, line);
        return uart;
    }

    [Fact]
    public void A_character_takes_its_bits_times_the_factor()
    {
        var line = new FakeLine();
        I8251 uart = Commanded(0x4e, 0x27, line); // x16, 8 bits, no parity, 1 stop; TxEN, DTR, RxE, RTS
        Assert.Equal(160, uart.CharacterClocks(receive: false));
        Assert.Equal(0x85, uart.PortRead(1, true)); // DSR, TxEMPTY, TxRDY

        uart.PortWrite(0, 0x41, line);
        uart.PortWrite(0, 0x42, line); // waits in the buffer
        Assert.Equal(0x80, uart.PortRead(1, true));
        uart.Advance(159, line);
        Assert.Empty(line.Sent);
        uart.Advance(1, line);
        Assert.Equal([0x41], line.Sent);
        Assert.Equal(0x81, uart.PortRead(1, true)); // the buffer is free, the second one is on its way
        uart.Advance(160, line);
        Assert.Equal([0x41, 0x42], line.Sent);
        Assert.Equal(0x85, uart.PortRead(1, true));

        // 7 bits, even parity, 2 stop bits at x64; the receiver needs one stop bit.
        uart = Commanded(0xfb, 0x05, line);
        Assert.Equal(64 * 11, uart.CharacterClocks(receive: false));
        Assert.Equal(64 * 10, uart.CharacterClocks(receive: true));
    }

    [Fact]
    public void Without_a_peer_nothing_leaves()
    {
        var line = new FakeLine { IsConnected = false };
        I8251 uart = Commanded(0x4e, 0x27, line);
        Assert.Equal(0x05, uart.PortRead(1, false));
        uart.PortWrite(0, 0x41, line);
        uart.Advance(10_000, line);
        Assert.Empty(line.Sent);
        Assert.Equal(0x00, uart.PortRead(1, false));

        line.IsConnected = true;
        uart.Advance(160, line);
        Assert.Equal([0x41], line.Sent);
    }

    [Fact]
    public void Characters_arrive_in_time_and_only_while_RTS_is_on()
    {
        var line = new FakeLine { WaitsForRequestToSend = true };
        line.Incoming.Enqueue(0x31);
        line.Incoming.Enqueue(0x32);
        line.Incoming.Enqueue(0x33);
        I8251 uart = Commanded(0x4e, 0x05, line); // RxE and TxEN, RTS off
        uart.Advance(1000, line);
        Assert.Equal(0, line.Taken);

        uart.PortWrite(1, 0x25, line); // RTS on
        uart.Advance(159, line);
        Assert.Equal(0, uart.PortRead(1, true) & 0x02);
        uart.Advance(1, line);
        Assert.Equal(0x02, uart.PortRead(1, true) & 0x02);
        Assert.Equal(0x31, uart.PortRead(0, true));
        Assert.Equal(0, uart.PortRead(1, true) & 0x02);

        // An unread character is overwritten: overrun, until the error reset.
        uart.Advance(320, line);
        Assert.Equal(0x12, uart.PortRead(1, true) & 0x12);
        Assert.Equal(0x33, uart.PortRead(0, true));
        uart.PortWrite(1, 0x35, line);
        Assert.Equal(0, uart.PortRead(1, true) & 0x10);
    }

    [Fact]
    public void A_character_on_its_way_is_kept_in_the_state()
    {
        var line = new FakeLine();
        I8251 uart = Commanded(0x4e, 0x27, line);
        uart.PortWrite(0, 0x41, line);
        uart.Advance(100, line);
        StateArchive saving = StateArchive.ForSaving();
        uart.SyncState(saving);

        var again = new I8251();
        again.SyncState(StateArchive.ForLoading(saving.ToArray()));
        again.Advance(59, line);
        Assert.Empty(line.Sent);
        again.Advance(1, line);
        Assert.Equal([0x41], line.Sent);
    }

    // --- With BASIC ---

    private (TvcMachine Machine, SerialLine Line) PowerOn(SerialPeerKind peer, int port = 0, string serialPortName = "",
        Func<string, IHostSerialPort>? open = null, string host = SerialLine.ThisComputer, bool allowsNetwork = false)
    {
        var machine = new TvcMachine();
        _machines.Add(machine);
        var card = new HbsExpansion(1, HbsOperationMode.SerialPort, HbsMouseProtocol.Microsoft, serialPortName, 4, 4, peer, port, openSerialPort: open, host: host, allowsNetwork: allowsNetwork);
        machine.Core.Expansions.SetInstalledExpansions([card]);
        machine.Session.ColdReset();
        machine.Session.CompleteFastBoot();
        return (machine, card.Line!);
    }

    private static void Type(TvcMachine machine, params string[] lines)
    {
        foreach (string line in lines)
        {
            machine.Type(KeyboardText.Parse(line + "\n"));
            machine.Session.RunFrames(30);
        }
    }

    private static string Screen(TvcMachine machine) => string.Join("\n", machine.ReadTextScreen());

    [Fact]
    public void LIST_6_goes_to_the_line()
    {
        (TvcMachine machine, SerialLine line) = PowerOn(SerialPeerKind.Host);
        Type(machine, "10 PRINT 42*2", "LIST #6");
        machine.Session.RunFrames(100);
        Assert.Contains("PRINT 42*2", line.Kept);
        Assert.Contains("ok", Screen(machine).Split('\n').Last(row => row.Trim().Length > 0));
    }

    [Fact]
    public void Unplugged_the_TVC_waits()
    {
        (TvcMachine machine, SerialLine line) = PowerOn(SerialPeerKind.Unplugged);
        Type(machine, "10 PRINT 1", "LIST #6");
        machine.Session.RunFrames(100);
        Assert.Equal(0, line.SentCount);
        Assert.DoesNotContain("ok", Screen(machine).Split('\n').Last(row => row.Trim().Length > 0));
    }

    [Fact]
    public void A_program_saved_by_one_TVC_is_loaded_by_another()
    {
        (TvcMachine first, SerialLine sender) = PowerOn(SerialPeerKind.Host);
        Type(first, "10 PRINT \"FROM\";6*7", "SAVE #6");
        first.Session.RunFrames(200);
        string saved = sender.Kept;
        Assert.NotEmpty(saved);

        (TvcMachine second, SerialLine receiver) = PowerOn(SerialPeerKind.Host);
        receiver.Queue([.. saved.Select(c => (byte)c)]);
        Type(second, "LOAD #6");
        second.Session.RunFrames(200);
        Type(second, "RUN");
        Assert.Contains("FROM 42", Screen(second));
    }

    [Fact]
    public void A_serial_port_follows_the_TVC()
    {
        var port = new FakeSerialPort("COM7");
        (TvcMachine machine, SerialLine line) = PowerOn(SerialPeerKind.SerialPort, serialPortName: "COM7", open: name => name == port.Name ? port : throw new IOException());
        Type(machine, "POKE 2921,7", "POKE 2922,126", "10 REM X", "OPEN #6:OUTPUT", "LIST #6"); // 9600 baud, even parity, 1 stop bit
        machine.Session.RunFrames(50);
        Assert.Empty(port.Written); // CTS and DSR are off
        Assert.Equal(0, machine.Core.Ports.Read(0x21) & 0x80);

        // That the other end is busy is in the state.
        byte[] state = machine.Session.SaveState();
        port.IsPeerReady = true;
        machine.Session.RunFrames(50);
        Assert.Contains("REM X", Encoding.Latin1.GetString([.. port.Written]));
        Assert.Equal(new SerialFormat(9600, 8, true, true, 2), port.Format);
        Assert.Equal(0x80, machine.Core.Ports.Read(0x21) & 0x80);
        machine.Session.LoadState(state);
        Assert.Equal(0, machine.Core.Ports.Read(0x21) & 0x80);
        machine.Session.RunFrames(50);

        Type(machine, "NEW", "10 GET #6:A$", "20 PRINT \"GOT \";A$", "RUN");
        Assert.True(port.RequestToSend);
        port.IsPeerReady = false; // it can still send
        port.Receive((byte)'Q');
        machine.Session.RunFrames(30);
        Assert.Contains("GOT Q", Screen(machine));

        port.Unplug();
        Assert.False(line.IsConnected);
        Assert.True(port.IsDisposed);
    }

    [Theory]
    [InlineData("NOSUCHPORT", "NOSUCHPORT")]
    [InlineData("", "chosen")]
    public void A_serial_port_that_cannot_be_used_is_told(string name, string expected)
    {
        var card = new HbsExpansion(1, HbsOperationMode.SerialPort, HbsMouseProtocol.Microsoft, name, 4, 4, SerialPeerKind.SerialPort);
        var core = new YATE.Core.Emulation.PortableTvcCore();
        core.Expansions.SetInstalledExpansions([card]);
        Assert.Contains(expected, card.LineError);
        Assert.False(card.Line!.IsConnected);
        core.Expansions.SetInstalledExpansions([]);
    }

    [Fact]
    public void The_settings_page_keeps_the_serial_port()
    {
        var settings = new Dictionary<string, string>();
        HbsConfigurationViewModel page = HbsConfigurationViewModel.FromSettings(settings, [new("COM3", "COM3"), new("COM4", "COM4")]);
        page.SelectedLine = page.Lines.First(line => line.Kind == SerialPeerKind.SerialPort);
        page.SelectedSerialPort = page.SerialPorts[1];
        page.Save(settings);

        page = HbsConfigurationViewModel.FromSettings(settings, []); // the adapter is not in now
        Assert.True(page.IsSerialPortLine);
        Assert.Equal("COM4", page.SelectedSerialPort?.PortName);
    }

    private static async Task WaitFor(Func<bool> isDone)
    {
        for (int i = 0; i < 2000 && !isDone(); i++)
        {
            await Task.Delay(10);
        }

        Assert.True(isDone());
    }

    [Fact]
    public async Task A_server_is_tried_until_it_is_there_and_again_after_it_has_gone()
    {
        using var server = new SerialLine();
        server.SetPeer(SerialPeerKind.Listen, 0);
        int port = server.Port;
        server.SetPeer(SerialPeerKind.Unplugged);

        (TvcMachine machine, SerialLine line) = PowerOn(SerialPeerKind.Connect, port, host: "localhost");
        await WaitFor(() => line.Describe().Contains("trying again"));
        Assert.Contains($"localhost, TCP port {port}: ", line.Describe());
        Assert.False(line.IsConnected);
        Type(machine, "10 REM X", "LIST #6"); // it waits for the cable

        for (int round = 0; round < 2; round++)
        {
            server.SetPeer(SerialPeerKind.Listen, port);
            await WaitFor(() => line.IsConnected && server.IsConnected);
            Assert.Contains("connected to localhost", line.Describe());
            for (int i = 0; i < 100 && !server.Kept.Contains("REM X") && server.QueuedCount < 9; i++)
            {
                machine.Session.RunFrames(10);
                await Task.Delay(10);
            }

            Assert.Contains("REM X", SerialText.Show(string.Concat(server.Take(1000).Select(value => (char)value))));
            server.SetPeer(SerialPeerKind.Unplugged);
            await WaitFor(() => !line.IsConnected);
            Type(machine, "LIST #6");
        }
    }

    [Fact]
    public async Task A_computer_that_is_not_there_is_told()
    {
        using var line = new SerialLine();
        line.SetPeer(SerialPeerKind.Connect, 6585, host: "no such computer.invalid");
        await WaitFor(() => line.Describe().Contains("no such computer, trying again"));
        line.SetPeer(SerialPeerKind.Host);
        Assert.StartsWith("YATE", line.Describe());
        await Task.Delay(1200); // the tries are over
        Assert.StartsWith("YATE", line.Describe());
    }

    [NetworkFact]
    public async Task Other_computers_can_connect_only_if_they_may()
    {
        string? address = SerialLine.GetAddresses().FirstOrDefault();
        if (address is null)
        {
            return; // no network here
        }

        using var server = new SerialLine();
        using var client = new SerialLine();
        server.SetPeer(SerialPeerKind.Listen, 0);
        client.SetPeer(SerialPeerKind.Connect, server.Port, host: address);
        await WaitFor(() => client.Describe().Contains("trying again"));
        Assert.False(server.IsConnected);

        server.SetPeer(SerialPeerKind.Listen, server.Port, allowsNetwork: true);
        await WaitFor(() => client.IsConnected && server.IsConnected);
        Assert.Contains($"a client from {address}", server.Describe());
    }

    [Fact]
    public void The_settings_page_keeps_the_address()
    {
        var settings = new Dictionary<string, string>();
        HbsConfigurationViewModel page = HbsConfigurationViewModel.FromSettings(settings, []);
        Assert.Equal(SerialLine.ThisComputer, page.Host);
        Assert.False(page.AllowsNetwork);
        page.Host = " tvc2 ";
        page.AllowsNetwork = true;
        page.Save(settings);
        page = HbsConfigurationViewModel.FromSettings(settings, []);
        Assert.Equal("tvc2", page.Host);
        Assert.True(page.AllowsNetwork);
    }

    [Fact]
    public async Task A_TCP_client_gets_and_sends_bytes()
    {
        (TvcMachine machine, SerialLine line) = PowerOn(SerialPeerKind.Listen);
        Assert.False(line.IsConnected);
        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, line.Port);
        for (int i = 0; i < 100 && !line.IsConnected; i++)
        {
            await Task.Delay(10);
        }

        Assert.True(line.IsConnected);
        using var second = new TcpClient();
        await second.ConnectAsync(IPAddress.Loopback, line.Port);
        Assert.Equal(0, await second.GetStream().ReadAsync(new byte[1]).AsTask().WaitAsync(TimeSpan.FromSeconds(5))); // one peer only

        Type(machine, "10 PRINT 7", "LIST #6");
        machine.Session.RunFrames(100);
        byte[] buffer = new byte[256];
        var received = new StringBuilder();
        NetworkStream stream = client.GetStream();
        while (!received.ToString().Contains("PRINT 7"))
        {
            int length = await stream.ReadAsync(buffer).AsTask().WaitAsync(TimeSpan.FromSeconds(5));
            received.Append(Encoding.Latin1.GetString(buffer, 0, length));
        }

        // The other way: the TVC reads a line from the client.
        Type(machine, "NEW", "10 INPUT #6:A$", "20 PRINT \"GOT \";A$", "RUN");
        await stream.WriteAsync("HELLO\r"u8.ToArray());
        for (int i = 0; i < 20 && !Screen(machine).Contains("GOT HELLO"); i++)
        {
            await Task.Delay(20);
            machine.Session.RunFrames(10);
        }

        Assert.Contains("GOT HELLO", Screen(machine));
    }
}

/// <summary>Skipped unless YATE_NETWORK_TESTS is set: Windows' firewall asks about a program that others can connect to.</summary>
public sealed class NetworkFactAttribute : FactAttribute
{
    public NetworkFactAttribute()
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("YATE_NETWORK_TESTS")))
        {
            Skip = "It opens a port to the network, so the firewall may ask. Set YATE_NETWORK_TESTS to 1 to run it.";
        }
    }
}
