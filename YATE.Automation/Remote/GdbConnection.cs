using System.Globalization;
using System.Text;
using YATE.Core.Emulation;
using YATE.Core.Emulation.Debugging;
using YATE.Emulator.Z80CPU;

namespace YATE.Automation.Remote;

/// <summary>
/// The GDB remote serial protocol, for gdb built for the Z80, DeZog's gdb remote, Ghidra and IDA. The registers have
/// gdb's names in MAME's order, which DeZog expects. Addresses from 10000h up are banks: (bank + 1) &lt;&lt; 16 | offset,
/// with the banks numbered as <see cref="TvcBank"/>. <c>monitor</c> runs a command of the text monitor.
/// </summary>
public sealed class GdbConnection(RemoteMachine machine) : RemoteConnection
{
    public const int DefaultPort = 6583;

    private const int RegisterCount = 13;
    private const int MaxRead = 0x1f00; // fits into PacketSize as hex
    private const int MaxPacket = 0x10000;
    private const byte Interrupt = 0x03;
    private const int SignalTrap = 5;
    private const int SignalInterrupt = 2;

    private static readonly string TargetXml = $"""
        <?xml version="1.0"?>
        <!DOCTYPE target SYSTEM "gdb-target.dtd">
        <target version="1.0">
          <architecture>z80</architecture>
          <feature name="org.gnu.gdb.z80.cpu">
            <flags id="af_flags" size="2">
              {string.Concat("C N P/V F3 H F5 Z S".Split(' ').Select((name, bit) => $"<field name=\"{name}\" start=\"{bit}\" end=\"{bit}\"/>"))}
            </flags>
            <reg name="af" bitsize="16" type="af_flags" regnum="0"/>
            <reg name="bc" bitsize="16" type="uint16" regnum="1"/>
            <reg name="de" bitsize="16" type="data_ptr" regnum="2"/>
            <reg name="hl" bitsize="16" type="data_ptr" regnum="3"/>
            <reg name="af'" bitsize="16" type="af_flags" regnum="4"/>
            <reg name="bc'" bitsize="16" type="uint16" regnum="5"/>
            <reg name="de'" bitsize="16" type="data_ptr" regnum="6"/>
            <reg name="hl'" bitsize="16" type="data_ptr" regnum="7"/>
            <reg name="ix" bitsize="16" type="data_ptr" regnum="8"/>
            <reg name="iy" bitsize="16" type="data_ptr" regnum="9"/>
            <reg name="sp" bitsize="16" type="data_ptr" regnum="10"/>
            <reg name="pc" bitsize="16" type="code_ptr" regnum="11"/>
            <reg name="ir" bitsize="16" type="uint16" regnum="12"/>
          </feature>
        </target>
        """;

    private readonly RemoteMonitor _monitor = new(machine);
    private readonly StringBuilder _input = new();
    private readonly Dictionary<(char Type, uint Address, int Length), int> _points = [];
    private bool _isFirstData = true;
    private bool _noAck;
    private bool _swBreak;
    private bool _isWaiting;
    private int _stopsAtResume;
    private string _lastReply = string.Empty;

    /// <summary>Holds the machine, as gdb expects a stopped target.</summary>
    public override async Task<IReadOnlyList<byte[]>> OpenAsync()
    {
        await machine.RunAsync(() => 0);

        return [];
    }

    public override async Task<IReadOnlyList<byte[]>> ReceiveAsync(ReadOnlyMemory<byte> data)
    {
        if (_isFirstData && data.Length > 0 && data.Span[0] is not ((byte)'+' or (byte)'$' or Interrupt or (byte)'-'))
        {
            IsClosing = true; // not a debugger, for example a web page that posts to this port
            return [];
        }

        _isFirstData = false;
        _input.Append(Encoding.Latin1.GetString(data.Span));
        var output = new List<byte[]>();
        while (_input.Length > 0 && !IsClosing)
        {
            char first = _input[0];
            if (first == '$')
            {
                string text = _input.ToString();
                int hash = text.IndexOf('#');
                if (hash < 0 || text.Length < hash + 3)
                {
                    if (text.Length > MaxPacket)
                    {
                        IsClosing = true;
                    }

                    break;
                }

                _input.Remove(0, hash + 3);
                string payload = text[1..hash];
                if (!byte.TryParse(text.AsSpan(hash + 1, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte sum) || sum != Checksum(payload))
                {
                    output.Add("-"u8.ToArray());
                    continue;
                }

                if (!_noAck)
                {
                    output.Add("+"u8.ToArray());
                }

                if (await HandleAsync(Unescape(payload)) is { } reply)
                {
                    output.Add(Frame(reply));
                }
            }
            else
            {
                _input.Remove(0, 1);
                if (first == '-' && _lastReply.Length > 0)
                {
                    output.Add(Frame(_lastReply));
                }
                else if (first == (char)Interrupt)
                {
                    output.Add(Frame(await machine.RunAsync(() =>
                    {
                        _isWaiting = false;
                        return StopReply(SignalInterrupt, string.Empty);
                    })));
                }
            }
        }

        return output;
    }

    public override async Task<IReadOnlyList<byte[]>> PollAsync()
    {
        if (!_isWaiting || machine.IsRunning)
        {
            return [];
        }

        string? reply = await machine.RunAsync(() =>
        {
            if (!_isWaiting || machine.IsRunning)
            {
                return null;
            }

            _isWaiting = false;

            return machine.StopCount != _stopsAtResume && machine.LastStop is { } stop ? StopReply(stop) : StopReply(SignalInterrupt, string.Empty);
        }, hold: false);

        return reply is null ? [] : [Frame(reply)];
    }

    /// <summary>Removes the breakpoints of this client and lets the machine run on.</summary>
    public override Task CloseAsync() => machine.RunAsync(() =>
    {
        foreach (int id in _points.Values)
        {
            machine.Debugger.Remove(id);
        }

        _points.Clear();
        machine.OnChanged(hasMoved: false);
        machine.Resume();

        return 0;
    }, hold: false);

    private async Task<string?> HandleAsync(string packet)
    {
        if (packet.Length == 0)
        {
            return string.Empty;
        }

        if (packet.StartsWith("qRcmd,", StringComparison.Ordinal))
        {
            return await MonitorAsync(packet[6..]);
        }

        try
        {
            return await machine.RunAsync(() => Handle(packet));
        }
        catch (InvalidOperationException)
        {
            return "E01"; // the window does not allow it now
        }
    }

    private string? Handle(string p)
    {
        switch (p[0])
        {
            case '?':
                return StopReply(SignalTrap, string.Empty);
            case 'g':
                return string.Concat(Enumerable.Range(0, RegisterCount).Select(ReadRegister));
            case 'G':
                for (int i = 0; i < RegisterCount && i * 4 + 5 <= p.Length; i++)
                {
                    WriteRegister(i, ParseWord(p.Substring(1 + i * 4, 4)));
                }

                return "OK";
            case 'p':
                return TryHex(p[1..], out uint number) && number < RegisterCount ? ReadRegister((int)number) : "E01";
            case 'P':
                string[] assignment = p[1..].Split('=');
                return assignment.Length == 2 && TryHex(assignment[0], out uint register) && register < RegisterCount && assignment[1].Length == 4
                    ? WriteRegister((int)register, ParseWord(assignment[1]))
                    : "E01";
            case 'm':
                return ReadMemory(p[1..]);
            case 'M':
                return WriteMemory(p[1..]);
            case 'c' or 'C':
                SetPc(p[0] == 'c' ? p[1..] : p.Split(';').ElementAtOrDefault(1));
                _stopsAtResume = machine.StopCount;
                _isWaiting = true;
                machine.Resume();
                return null;
            case 's' or 'S':
                SetPc(p[0] == 's' ? p[1..] : p.Split(';').ElementAtOrDefault(1));
                machine.Session.StepInto();
                machine.OnChanged(hasMoved: true);
                return StopReply(SignalTrap, string.Empty);
            case 'Z':
                return InsertPoint(p[1..]);
            case 'z':
                return RemovePoint(p[1..]);
            case 'D':
                IsClosing = true;
                return "OK";
            case 'k':
                IsClosing = true;
                return null;
            case 'H' or 'T':
                return "OK";
            case 'q' or 'Q':
                return Query(p);
            default:
                return string.Empty; // not supported: gdb falls back to c, s and M
        }
    }

    private string Query(string p)
    {
        if (p.StartsWith("qSupported", StringComparison.Ordinal))
        {
            _swBreak = p.Contains("swbreak+", StringComparison.Ordinal);
            return "PacketSize=4000;qXfer:features:read+;QStartNoAckMode+;swbreak+;hwbreak+";
        }

        if (p.StartsWith("qXfer:features:read:", StringComparison.Ordinal))
        {
            string[] parts = p["qXfer:features:read:".Length..].Split(':');
            string[] range = parts.Length == 2 ? parts[1].Split(',') : [];
            if (parts[0] != "target.xml" || range.Length != 2 || !TryHex(range[0], out uint offset) || !TryHex(range[1], out uint length))
            {
                return "E00";
            }

            string xml = TargetXml.Replace("\r\n", "\n");
            if (offset >= xml.Length)
            {
                return "l";
            }

            string chunk = xml.Substring((int)offset, (int)Math.Min(length, xml.Length - offset));

            return (offset + chunk.Length >= xml.Length ? "l" : "m") + chunk;
        }

        switch (p)
        {
            case "QStartNoAckMode":
                _noAck = true;
                return "OK";
            case "qC":
                return "QC1";
            case "qfThreadInfo":
                return "m1";
            case "qsThreadInfo":
                return "l";
            case "qAttached":
                return "1";
            case "qOffsets":
                return "Text=0;Data=0;Bss=0";
            case "qSymbol::":
                return "OK";
            default:
                return string.Empty;
        }
    }

    /// <summary>The text monitor's answer. A command that lets the machine run is followed by holding it again.</summary>
    private async Task<string> MonitorAsync(string hex)
    {
        string command;
        try
        {
            command = Encoding.Latin1.GetString(Convert.FromHexString(hex));
        }
        catch (FormatException)
        {
            return "E01";
        }

        string text = await _monitor.ExecuteAsync(command);
        if (_monitor.IsWaiting)
        {
            text += await _monitor.ExecuteAsync(string.Empty);
        }

        int prompt = text.LastIndexOf("(C:$", StringComparison.Ordinal);
        text = prompt >= 0 ? text[..prompt] : text;

        return text.Length == 0 ? "OK" : Convert.ToHexString(Encoding.Latin1.GetBytes(text));
    }

    // --- Registers ---------------------------------------------------------------------------------

    private string ReadRegister(int number)
    {
        Z80Registers r = machine.Registers;
        ushort value = number switch
        {
            0 => r.AF, 1 => r.BC, 2 => r.DE, 3 => r.HL,
            4 => r._AF_, 5 => r._BC_, 6 => r._DE_, 7 => r._HL_,
            8 => r.IX, 9 => r.IY, 10 => r.SP, 11 => r.PC,
            _ => (ushort)(r.I << 8 | r.R)
        };

        return Word(value);
    }

    private string WriteRegister(int number, ushort value)
    {
        Z80Registers r = machine.Registers;
        switch (number)
        {
            case 0: r.AF = value; break;
            case 1: r.BC = value; break;
            case 2: r.DE = value; break;
            case 3: r.HL = value; break;
            case 4: r._AF_ = value; break;
            case 5: r._BC_ = value; break;
            case 6: r._DE_ = value; break;
            case 7: r._HL_ = value; break;
            case 8: r.IX = value; break;
            case 9: r.IY = value; break;
            case 10: r.SP = value; break;
            case 11: r.PC = value; break;
            default:
                r.I = (byte)(value >> 8);
                r.R = (byte)value;
                break;
        }

        machine.OnChanged(hasMoved: true);

        return "OK";
    }

    private void SetPc(string? address)
    {
        if (!string.IsNullOrEmpty(address) && TryHex(address, out uint pc))
        {
            machine.Registers.PC = (ushort)pc;
        }
    }

    // --- Memory ------------------------------------------------------------------------------------

    private string ReadMemory(string args)
    {
        string[] parts = args.Split(',');
        if (parts.Length != 2 || !TryHex(parts[0], out uint address) || !TryHex(parts[1], out uint length))
        {
            return "E01";
        }

        var text = new StringBuilder();
        for (uint i = 0; i < Math.Min(length, MaxRead); i++)
        {
            byte value = Locate(address + i) is { } place ? machine.Core.Memory.Peek(place) : (byte)0xff;
            text.Append(value.ToString("x2"));
        }

        return text.ToString();
    }

    private string WriteMemory(string args)
    {
        string[] parts = args.Split(':');
        string[] place = parts[0].Split(',');
        if (parts.Length != 2 || place.Length != 2 || !TryHex(place[0], out uint address) || !TryHex(place[1], out uint length) || parts[1].Length != length * 2)
        {
            return "E01";
        }

        byte[] bytes = Convert.FromHexString(parts[1]);
        bool written = true;
        for (int i = 0; i < bytes.Length; i++)
        {
            written &= Locate(address + (uint)i) is { } target && machine.Core.Memory.Poke(target, bytes[i]);
        }

        machine.OnChanged(hasMoved: false);

        return written ? "OK" : "E02"; // a byte was not RAM
    }

    /// <summary>A CPU address up to FFFFh, then banks: (bank + 1) &lt;&lt; 16 | offset. Null past a bank's end.</summary>
    private static TvcAddress? Locate(uint address)
    {
        if (address < 0x10000)
        {
            return new TvcAddress((ushort)address);
        }

        uint bank = (address >> 16) - 1;
        uint offset = address & 0xffff;

        return bank <= (uint)TvcBank.Card3 && offset < PortableTvcMemory.PageLength ? new TvcAddress((ushort)offset, (TvcBank)bank) : null;
    }

    // --- Breakpoints -------------------------------------------------------------------------------

    private string InsertPoint(string args)
    {
        if (!TryParsePoint(args, out char type, out uint address, out int length))
        {
            return string.Empty;
        }

        if (_points.ContainsKey((type, address, length)))
        {
            return "OK";
        }

        BreakpointKind kind = type switch
        {
            '2' => BreakpointKind.MemoryWrite,
            '3' => BreakpointKind.MemoryRead,
            '4' => BreakpointKind.MemoryAccess,
            _ => BreakpointKind.Execute
        };
        if (Locate(address) is not { } place)
        {
            return "E01";
        }

        Breakpoint added = machine.Debugger.Add(new Breakpoint
        {
            Kind = kind,
            Address = place,
            Length = kind == BreakpointKind.Execute ? 1 : Math.Clamp(length, 1, (place.Bank is null ? 0x10000 : PortableTvcMemory.PageLength) - place.Address)
        });
        _points[(type, address, length)] = added.Id;
        machine.OnChanged(hasMoved: false);

        return "OK";
    }

    private string RemovePoint(string args)
    {
        if (!TryParsePoint(args, out char type, out uint address, out int length))
        {
            return string.Empty;
        }

        if (_points.Remove((type, address, length), out int id))
        {
            machine.Debugger.Remove(id);
            machine.OnChanged(hasMoved: false);
        }

        return "OK";
    }

    private static bool TryParsePoint(string args, out char type, out uint address, out int length)
    {
        string[] parts = args.Split(';')[0].Split(',');
        type = parts[0].Length == 1 ? parts[0][0] : ' ';
        address = 0;
        length = 0;
        uint kind = 0;
        bool parsed = parts.Length == 3 && type is >= '0' and <= '4' && TryHex(parts[1], out address) && TryHex(parts[2], out kind);
        length = (int)Math.Min(kind, 0x10000);

        return parsed;
    }

    // --- Stops -------------------------------------------------------------------------------------

    private string StopReply(DebugStop stop)
    {
        foreach (((char type, uint address, _), int id) in _points)
        {
            if (id != stop.Breakpoint?.Id)
            {
                continue;
            }

            return type switch
            {
                '2' => StopReply(SignalTrap, $"watch:{address:x};"),
                '3' => StopReply(SignalTrap, $"rwatch:{address:x};"),
                '4' => StopReply(SignalTrap, $"awatch:{address:x};"),
                _ => StopReply(SignalTrap, _swBreak ? "swbreak:;" : string.Empty)
            };
        }

        return stop.Reason == DebugStopReason.Cancelled ? StopReply(SignalInterrupt, string.Empty) : StopReply(SignalTrap, string.Empty);
    }

    /// <summary>The reason comes first, as DeZog reads it up to the first colon; then SP and PC.</summary>
    private string StopReply(int signal, string reason) =>
        $"T{signal:x2}{reason}0a:{Word(machine.Registers.SP)};0b:{Word(machine.Registers.PC)};";

    // --- Packets -----------------------------------------------------------------------------------

    private byte[] Frame(string payload)
    {
        _lastReply = payload;
        var escaped = new StringBuilder();
        foreach (char c in payload)
        {
            if (c is '$' or '#' or '}' or '*')
            {
                escaped.Append('}').Append((char)(c ^ 0x20));
            }
            else
            {
                escaped.Append(c);
            }
        }

        string body = escaped.ToString();

        return Encoding.Latin1.GetBytes($"${body}#{Checksum(body):x2}");
    }

    private static byte Checksum(string text) => (byte)text.Sum(c => (byte)c);

    private static string Unescape(string payload)
    {
        if (!payload.Contains('}'))
        {
            return payload;
        }

        var text = new StringBuilder();
        for (int i = 0; i < payload.Length; i++)
        {
            text.Append(payload[i] == '}' && i + 1 < payload.Length ? (char)(payload[++i] ^ 0x20) : payload[i]);
        }

        return text.ToString();
    }

    private static string Word(ushort value) => $"{value & 0xff:x2}{value >> 8:x2}";

    private static ushort ParseWord(string hex) => (ushort)(Convert.ToByte(hex[..2], 16) | Convert.ToByte(hex[2..4], 16) << 8);

    private static bool TryHex(string text, out uint value) =>
        uint.TryParse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out value);
}
