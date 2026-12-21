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

    private (TvcMachine Machine, SerialLine Line) PowerOn(SerialPeerKind peer, int port = 0)
    {
        var machine = new TvcMachine();
        _machines.Add(machine);
        var card = new HbsExpansion(1, HbsOperationMode.SerialPort, HbsMouseProtocol.Microsoft, string.Empty, 4, 4, peer, port);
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
