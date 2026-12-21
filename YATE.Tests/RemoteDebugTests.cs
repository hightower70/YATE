using System.Net.Sockets;
using System.Text;
using Xunit;
using YATE.Automation;
using YATE.Automation.Remote;
using YATE.Core.Emulation.Debugging;

namespace YATE.Tests;

/// <summary>The text monitor, the GDB stub and the DeZog server, on a program that loops in RAM.</summary>
public sealed class RemoteDebugTests : IDisposable
{
    private const ushort Start = 0x6000;
    private const ushort Store = 0x6002;
    private const ushort Loop = 0x6006;
    private const ushort Variable = 0x602a;
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

    private readonly TvcMachine _tvc = new();
    private readonly RemoteMachine _machine;

    public RemoteDebugTests()
    {
        _machine = new RemoteMachine(_tvc, null);
        // LD A,41h; LD (602Ah),A; INC A; JR 6000h
        byte[] program = [0x3e, 0x41, 0x32, 0x2a, 0x60, 0x3c, 0x18, 0xf8];
        for (int i = 0; i < program.Length; i++)
        {
            _tvc.Core.Memory.Poke(new TvcAddress((ushort)(Start + i)), program[i]);
        }

        _tvc.Core.Cpu.Registers.PC = Start;
    }

    public void Dispose()
    {
        _tvc.Session.Stop();
        _machine.Dispose();
        _tvc.Dispose();
    }

    // --- Text monitor ------------------------------------------------------------------------------

    [Fact]
    public async Task The_monitor_steps_reads_and_writes_memory()
    {
        var monitor = new RemoteMonitor(_machine);

        Assert.EndsWith("(C:$6000) ", await monitor.ExecuteAsync("r"));
        string steps = await monitor.ExecuteAsync("z 2");
        Assert.Contains("6005", steps);
        Assert.Contains("AF=41", await monitor.ExecuteAsync("r"));
        Assert.Equal(0x41, _tvc.Core.Memory.Peek(Variable));
        Assert.Contains("LD A,", await monitor.ExecuteAsync("d 6000 6002"));

        await monitor.ExecuteAsync("> 6100 01 02 03");
        Assert.Contains("01 02 03", await monitor.ExecuteAsync("m 6100 6102"));
        Assert.Contains("6101", await monitor.ExecuteAsync("h 6100 6110 02"));
        await monitor.ExecuteAsync("f 6200 6203 aa bb");
        Assert.Contains("AA BB AA BB", await monitor.ExecuteAsync("m 6200 6203"));
        await monitor.ExecuteAsync("t 6200 6203 6300");
        Assert.Equal(0xbb, _tvc.Core.Memory.Peek(0x6303));
        Assert.Contains("U1:2100", await monitor.ExecuteAsync("m U1:2100 U1:2101"));

        await monitor.ExecuteAsync("r HL=1234 a=7");
        Assert.Equal(0x1234, _tvc.Core.Cpu.Registers.HL);
        Assert.Equal(7, _tvc.Core.Cpu.Registers.A);
        Assert.Contains("4000 U1", await monitor.ExecuteAsync("bank"));
        Assert.Contains("Error: Unknown command", await monitor.ExecuteAsync("frobnicate"));
        Assert.Contains("bsave", await monitor.ExecuteAsync("help"));
    }

    [Fact]
    public async Task The_monitor_reports_where_the_machine_stops()
    {
        var monitor = new RemoteMonitor(_machine);
        Assert.Contains($"#1 Execute {Loop:X4}", await monitor.ExecuteAsync($"break {Loop:X4}"));

        Assert.Equal(string.Empty, await monitor.ExecuteAsync("g"));
        string stop = await WaitAsync(monitor.PollAsync);
        Assert.Contains("#1", stop);
        Assert.EndsWith($"(C:${Loop:X4}) ", stop);

        await monitor.ExecuteAsync("delete");
        Assert.Contains("MemoryWrite", await monitor.ExecuteAsync($"watch store {Variable:X4}"));
        await monitor.ExecuteAsync("x");
        Assert.Contains($"MemoryWrite at {Variable:X4}", await WaitAsync(monitor.PollAsync));

        // A command while it runs stops it
        await monitor.ExecuteAsync("delete");
        await monitor.ExecuteAsync("x");
        Assert.True(_tvc.Session.IsRunning);
        Assert.Contains("(stopped by the monitor)", await monitor.ExecuteAsync("r"));
        Assert.False(_tvc.Session.IsRunning);
    }

    [Fact]
    public async Task The_monitor_traces_and_changes_conditions_and_ignores()
    {
        var monitor = new RemoteMonitor(_machine);
        Assert.Contains($"#1 MemoryWrite {Variable:X4}, trace, 0 hits", await monitor.ExecuteAsync($"trace store {Variable:X4}"));
        Assert.Contains($"#2 Execute {Loop:X4}, 0 hits", await monitor.ExecuteAsync($"break {Loop:X4}"));
        Assert.Contains("passes over the next 2", await monitor.ExecuteAsync("ignore 2 2"));

        await monitor.ExecuteAsync("g");
        string run = await RunToStopAsync(monitor);
        Assert.Contains($"Trace #1 store {Variable:X4} = 41, from {Store:X4}, clock ", run);
        Assert.Equal(3, run.Split('\n').Count(line => line.StartsWith("Trace #1 ", StringComparison.Ordinal)));
        Assert.Contains("#2 Execute", run);

        // A is always 42h at the loop's end
        Assert.Contains($"#2 Execute {Loop:X4} if A == 0x42, 3 hits", await monitor.ExecuteAsync("cond 2 if A == 0x42"));
        Assert.Contains("passes over the next 3", await monitor.ExecuteAsync("ignore 2 3"));
        await monitor.ExecuteAsync("x");
        await RunToStopAsync(monitor);
        Assert.Contains($"#2 Execute {Loop:X4} if A == 0x42, 7 hits", await monitor.ExecuteAsync("break"));

        Assert.Contains("Error:", await monitor.ExecuteAsync("cond 2 A =="));
        Assert.Contains("if A == 0x42", await monitor.ExecuteAsync("break"));
        Assert.Contains($"#2 Execute {Loop:X4}, 7 hits", await monitor.ExecuteAsync("condition 2"));
        Assert.Contains("There is no breakpoint 9", await monitor.ExecuteAsync("ignore 9"));
        Assert.Contains("trace", await monitor.ExecuteAsync("help"));
    }

    [Fact]
    public async Task The_monitor_saves_files_and_states()
    {
        string folder = Directory.CreateTempSubdirectory("yate-monitor").FullName;
        try
        {
            var monitor = new RemoteMonitor(_machine);
            string bin = Path.Combine(folder, "code.bin");
            await monitor.ExecuteAsync($"bsave \"{bin}\" 6000 6007");
            Assert.Equal(8, new FileInfo(bin).Length);
            await monitor.ExecuteAsync($"bload \"{bin}\" 7000");
            Assert.Equal(0x3e, _tvc.Core.Memory.Peek(0x7000));

            await monitor.ExecuteAsync($"dump \"{Path.Combine(folder, "a.tvcstate")}\"");
            await monitor.ExecuteAsync("> 6000 00");
            Assert.Contains("state loaded", await monitor.ExecuteAsync($"undump \"{Path.Combine(folder, "a.tvcstate")}\""));
            Assert.Equal(0x3e, _tvc.Core.Memory.Peek(Start));

            await monitor.ExecuteAsync($"scrsh \"{Path.Combine(folder, "screen.png")}\"");
            Assert.True(File.Exists(Path.Combine(folder, "screen.png")));
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    // --- GDB stub ----------------------------------------------------------------------------------

    [Fact]
    public async Task Gdb_reads_registers_and_memory()
    {
        var gdb = new GdbConnection(_machine);
        await gdb.OpenAsync();

        Assert.Contains("PacketSize=4000", await GdbAsync(gdb, "qSupported:swbreak+;hwbreak+"));
        Assert.Equal("OK", await GdbAsync(gdb, "QStartNoAckMode"));
        Assert.StartsWith("l<?xml", await GdbAsync(gdb, "qXfer:features:read:target.xml:0,4000", noAck: true));
        string registers = await GdbAsync(gdb, "g", noAck: true);
        Assert.Equal(13 * 4, registers.Length);
        Assert.Equal("0060", registers.Substring(11 * 4, 4)); // PC, little-endian

        Assert.Equal("3e4132", await GdbAsync(gdb, "m6000,3", noAck: true));
        Assert.Equal("3e4132", await GdbAsync(gdb, "m52000,3", noAck: true)); // U1 is bank 4: (4 + 1) << 16 | 2000h
        Assert.Equal("OK", await GdbAsync(gdb, "M6100,2:abcd", noAck: true));
        Assert.Equal(0xcd, _tvc.Core.Memory.Peek(0x6101));
        Assert.Equal("OK", await GdbAsync(gdb, "P3=3412", noAck: true));
        Assert.Equal(0x1234, _tvc.Core.Cpu.Registers.HL);

        string text = Encoding.ASCII.GetString(Convert.FromHexString(await GdbAsync(gdb, "qRcmd," + Convert.ToHexString("r"u8), noAck: true)));
        Assert.Contains("HL=1234", text);
    }

    [Fact]
    public async Task Gdb_stops_at_breakpoints_watchpoints_and_on_interrupt()
    {
        var gdb = new GdbConnection(_machine);
        await gdb.OpenAsync();
        await GdbAsync(gdb, "qSupported:swbreak+");
        await GdbAsync(gdb, "QStartNoAckMode");

        Assert.Equal("OK", await GdbAsync(gdb, $"Z0,{Loop:x},1", noAck: true));
        Assert.Empty(await gdb.ReceiveAsync(Packet("c")));
        Assert.StartsWith("T05swbreak:;", Unframe((await WaitAsync(gdb.PollAsync))[0]));
        Assert.Equal(Loop, _tvc.Core.Cpu.Registers.PC);

        Assert.Equal("OK", await GdbAsync(gdb, $"z0,{Loop:x},1", noAck: true));
        Assert.Equal("OK", await GdbAsync(gdb, $"Z2,{Variable:x},1", noAck: true));
        await gdb.ReceiveAsync(Packet("c"));
        Assert.StartsWith($"T05watch:{Variable:x};", Unframe((await WaitAsync(gdb.PollAsync))[0]));

        Assert.StartsWith("T05", await GdbAsync(gdb, "s", noAck: true));

        await GdbAsync(gdb, $"z2,{Variable:x},1", noAck: true);
        await gdb.ReceiveAsync(Packet("c"));
        Assert.StartsWith("T02", Unframe((await gdb.ReceiveAsync(new byte[] { 3 }))[0]));
        Assert.False(_tvc.Session.IsRunning);

        await gdb.CloseAsync();
        Assert.Empty(_tvc.Debugger.Breakpoints);
        Assert.True(_tvc.Session.IsRunning); // detaching lets it run on
    }

    // --- DeZog -------------------------------------------------------------------------------------

    [Fact]
    public async Task DeZog_sets_breakpoints_and_steps()
    {
        var dezog = new DzrpConnection(_machine);
        byte[] init = await DzrpAsync(dezog, 1, [2, 2, 0, .. "DeZog"u8, 0]);
        Assert.Equal([0, 2, 2, 0, 2], init[..5]); // no error, version 2.2.0, ZX48K

        byte[] registers = await DzrpAsync(dezog, 3, []);
        Assert.Equal(Start, BitConverter.ToUInt16(registers, 0));

        byte[] id = await DzrpAsync(dezog, 40, [Loop & 0xff, Loop >> 8, 0, 0]);
        await DzrpAsync(dezog, 6, [0, 0, 0, 0, 0, 0]);
        byte[] pause = await WaitForNotificationAsync(dezog);
        Assert.Equal(2, pause[2]); // breakpoint
        Assert.Equal(Loop, BitConverter.ToUInt16(pause, 3));

        await DzrpAsync(dezog, 41, id);
        await DzrpAsync(dezog, 6, [1, Store & 0xff, Store >> 8, 0, 0, 0]); // a step to 6002h
        pause = await WaitForNotificationAsync(dezog);
        Assert.Equal(0, pause[2]);
        Assert.Equal(Store, BitConverter.ToUInt16(pause, 3));

        Assert.Equal([0], await DzrpAsync(dezog, 42, [Variable & 0xff, Variable >> 8, 0, 1, 0, 2]));
        await DzrpAsync(dezog, 6, [0, 0, 0, 0, 0, 0]);
        pause = await WaitForNotificationAsync(dezog);
        Assert.Equal(4, pause[2]); // write
        Assert.Equal(Variable, BitConverter.ToUInt16(pause, 3));

        Assert.Equal([0x3e, 0x41], await DzrpAsync(dezog, 28, [0, 0, 0, 0, Start & 0xff, Start >> 8, 2, 0]));
        Assert.Equal([0x3e, 0x41], await DzrpAsync(dezog, 25, [1, 0x00, 0x20, 2, 0])); // bank 1 starts at 4000h

        await DzrpAsync(dezog, 2, []);
        Assert.Empty(_tvc.Debugger.Breakpoints);
        Assert.True(_tvc.Session.IsRunning);
    }

    [Fact]
    public async Task DeZog_pauses_a_running_machine()
    {
        var dezog = new DzrpConnection(_machine);
        await DzrpAsync(dezog, 1, [2, 2, 0, 0]);
        await DzrpAsync(dezog, 6, [0, 0, 0, 0, 0, 0]);
        Assert.True(_tvc.Session.IsRunning);

        IReadOnlyList<byte[]> answers = await dezog.ReceiveAsync(Message(7, []));
        Assert.Equal(2, answers.Count); // the answer, then the notification
        Assert.Equal(1, answers[1][6]); // manual
        Assert.False(_tvc.Session.IsRunning);
    }

    // --- Connections -------------------------------------------------------------------------------

    [Fact]
    public async Task The_servers_take_connections_on_the_loopback_address()
    {
        await using var monitorServer = new RemoteDebugServer(RemoteProtocol.Monitor, 0, _machine);
        using (var client = new TcpClient())
        {
            await client.ConnectAsync("127.0.0.1", monitorServer.Port);
            NetworkStream stream = client.GetStream();
            await stream.WriteAsync("r\r\n"u8.ToArray());
            Assert.Contains("(C:$6000) ", await ReadUntilAsync(stream, "(C:$"));
        }

        using (var browser = new TcpClient())
        {
            await browser.ConnectAsync("127.0.0.1", monitorServer.Port);
            NetworkStream stream = browser.GetStream();
            await ReadUntilAsync(stream, "help");
            await stream.WriteAsync("POST / HTTP/1.1\r\nbsave \"x\" 0 1\r\n"u8.ToArray());
            Assert.Equal(0, await stream.ReadAsync(new byte[100]).AsTask().WaitAsync(Patience)); // closed
        }

        await using var gdbServer = new RemoteDebugServer(RemoteProtocol.Gdb, 0, _machine);
        using var first = new TcpClient();
        await first.ConnectAsync("127.0.0.1", gdbServer.Port);
        await first.GetStream().WriteAsync(Packet("?"));
        Assert.Contains("T05", await ReadUntilAsync(first.GetStream(), "#"));
        using var second = new TcpClient();
        await second.ConnectAsync("127.0.0.1", gdbServer.Port);
        Assert.Equal(0, await second.GetStream().ReadAsync(new byte[10]).AsTask().WaitAsync(Patience)); // one debugger at a time
    }

    // --- Helpers -----------------------------------------------------------------------------------

    private static async Task<T> WaitAsync<T>(Func<Task<T>> poll) where T : class
    {
        DateTime end = DateTime.UtcNow + Patience;
        while (DateTime.UtcNow < end)
        {
            T? result = await poll();
            if (result is not null && result is not System.Collections.ICollection { Count: 0 })
            {
                return result;
            }

            await Task.Delay(10);
        }

        throw new TimeoutException("The machine did not stop.");
    }

    // Trace lines may come while it runs, before the stop
    private static async Task<string> RunToStopAsync(RemoteMonitor monitor)
    {
        var text = new StringBuilder();
        DateTime end = DateTime.UtcNow + Patience;
        while (DateTime.UtcNow < end && !text.ToString().Contains("(C:$", StringComparison.Ordinal))
        {
            text.Append(await monitor.PollAsync());
            await Task.Delay(10);
        }

        return text.ToString();
    }

    private static async Task<string> GdbAsync(GdbConnection gdb, string packet, bool noAck = false)
    {
        IReadOnlyList<byte[]> answers = await gdb.ReceiveAsync(Packet(packet));
        Assert.Equal(noAck ? 1 : 2, answers.Count);

        return Unframe(answers[^1]);
    }

    private static byte[] Packet(string payload) =>
        Encoding.ASCII.GetBytes($"${payload}#{(byte)payload.Sum(c => (byte)c):x2}");

    private static string Unframe(byte[] packet)
    {
        string text = Encoding.ASCII.GetString(packet);
        Assert.StartsWith("$", text);

        return text[1..text.LastIndexOf('#')];
    }

    private static byte[] Message(byte command, byte[] payload) =>
        [.. BitConverter.GetBytes(payload.Length), 5, command, .. payload];

    /// <summary>The payload of the answer, after the sequence number.</summary>
    private static async Task<byte[]> DzrpAsync(DzrpConnection dezog, byte command, byte[] payload)
    {
        IReadOnlyList<byte[]> answers = await dezog.ReceiveAsync(Message(command, payload));
        Assert.Single(answers);
        Assert.Equal(5, answers[0][4]);
        Assert.Equal(answers[0].Length - 4, BitConverter.ToInt32(answers[0], 0));

        return answers[0][5..];
    }

    /// <summary>The notification after its sequence number 0: id, reason, address, bank, text.</summary>
    private static async Task<byte[]> WaitForNotificationAsync(DzrpConnection dezog)
    {
        byte[] frame = (await WaitAsync(dezog.PollAsync))[0];
        Assert.Equal(0, frame[4]);

        return frame[4..];
    }

    private static async Task<string> ReadUntilAsync(NetworkStream stream, string text)
    {
        var received = new StringBuilder();
        byte[] buffer = new byte[4096];
        while (!received.ToString().Contains(text, StringComparison.Ordinal))
        {
            int count = await stream.ReadAsync(buffer).AsTask().WaitAsync(Patience);
            if (count == 0)
            {
                break;
            }

            received.Append(Encoding.Latin1.GetString(buffer, 0, count));
        }

        return received.ToString();
    }
}
