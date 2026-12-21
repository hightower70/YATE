using System.Buffers.Binary;
using System.Text;
using YATE.Core.Emulation.Debugging;
using YATE.Emulator.Z80CPU;

namespace YATE.Automation.Remote;

/// <summary>
/// DZRP 2.2, the protocol of DeZog's generic <c>dzrp</c> remote. DeZog accepts only ZX Spectrum memory models, so the
/// TVC is a ZX48K seen flat: slot 0 is 0000h-3FFFh, slot 1 is 4000h-FFFFh, each with whatever the TVC has paged in.
/// DeZog checks conditions and makes the steps itself, with up to two temporary breakpoints in CONTINUE.
/// </summary>
public sealed class DzrpConnection(RemoteMachine machine) : RemoteConnection
{
    public const int DefaultPort = 6582;

    private const int MaxMessage = 1 << 20;
    private const byte MachineZx48k = 2;
    private const byte NotificationPause = 1;
    private static readonly byte[] ProtocolVersion = [2, 2, 0];

    private enum Command : byte
    {
        Init = 1,
        Close = 2,
        GetRegisters = 3,
        SetRegister = 4,
        Continue = 6,
        Pause = 7,
        WriteMemory = 9,
        Loopback = 15,
        ReadPort = 20,
        WritePort = 21,
        InterruptOnOff = 23,
        GetSupportedCommands = 24,
        ReadBankMemory = 25,
        WriteBankMemory = 26,
        ReadMemoryBlocks = 28,
        EnableBreakOnInterrupt = 39,
        AddBreakpoint = 40,
        RemoveBreakpoint = 41,
        AddWatchpoint = 42,
        RemoveWatchpoint = 43,
        ReadState = 50,
        WriteState = 51
    }

    private enum Reason : byte
    {
        None = 0,
        Manual = 1,
        Breakpoint = 2,
        WatchRead = 3,
        WatchWrite = 4,
        Other = 255
    }

    private readonly List<byte> _input = [];
    private readonly HashSet<int> _breakpoints = [];
    private readonly HashSet<int> _temporaries = [];
    private readonly Dictionary<(ushort Address, ushort Size, byte Access), int> _watchpoints = [];
    private int? _interruptBreakpoint;
    private bool _isWaiting;
    private int _stopsAtResume;

    public override async Task<IReadOnlyList<byte[]>> ReceiveAsync(ReadOnlyMemory<byte> data)
    {
        _input.AddRange(data.Span);
        var output = new List<byte[]>();
        while (_input.Count >= 6)
        {
            int length = BinaryPrimitives.ReadInt32LittleEndian([.. _input.GetRange(0, 4)]);
            if (length is < 0 or > MaxMessage)
            {
                IsClosing = true; // not DeZog, for example a web page that posts to this port
                break;
            }

            if (_input.Count < length + 6)
            {
                break;
            }

            byte sequence = _input[4];
            var command = (Command)_input[5];
            byte[] payload = [.. _input.GetRange(6, length)];
            _input.RemoveRange(0, length + 6);
            try
            {
                output.AddRange(await machine.RunAsync(() => Handle(sequence, command, payload)));
            }
            catch (InvalidOperationException)
            {
                output.Add(Frame([sequence])); // the window does not allow it now; DeZog gets an empty answer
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

        byte[]? notification = await machine.RunAsync(() => _isWaiting && !machine.IsRunning ? PauseNotification() : null, hold: false);

        return notification is null ? [] : [notification];
    }

    public override Task CloseAsync() => machine.RunAsync(() =>
    {
        EndSession();
        return 0;
    }, hold: false);

    private List<byte[]> Handle(byte sequence, Command command, byte[] p)
    {
        var answer = new List<byte> { sequence };
        byte[]? notification = null;
        switch (command)
        {
            case Command.Init:
                EndSession(resume: false);
                answer.AddRange([0, .. ProtocolVersion, MachineZx48k, .. Encoding.ASCII.GetBytes("YATE"), 0]);
                break;
            case Command.Close:
                EndSession();
                break;
            case Command.GetRegisters:
                answer.AddRange(Registers());
                break;
            case Command.SetRegister when p.Length >= 3:
                SetRegister(p[0], Word(p, 1));
                break;
            case Command.Continue:
                Continue(p);
                break;
            case Command.Pause:
                if (_isWaiting)
                {
                    notification = PauseNotification(); // after the answer; the machine is held
                }

                break;
            case Command.WriteMemory when p.Length >= 3:
                for (int i = 3; i < p.Length; i++)
                {
                    machine.Core.Memory.Poke(new TvcAddress((ushort)(Word(p, 1) + i - 3)), p[i]);
                }

                machine.OnChanged(hasMoved: false);
                break;
            case Command.Loopback:
                answer.AddRange(p);
                break;
            case Command.ReadPort:
                answer.Add(machine.Core.Ports.Read(Word(p, 0)));
                break;
            case Command.WritePort when p.Length >= 3:
                machine.Core.Ports.Write(Word(p, 0), p[2]);
                break;
            case Command.InterruptOnOff when p.Length >= 1:
                machine.Core.Cpu.IFF1 = machine.Core.Cpu.IFF2 = (byte)(p[0] != 0 ? 1 : 0);
                break;
            case Command.GetSupportedCommands:
                byte[] bits = new byte[7];
                foreach (Command supported in Enum.GetValues<Command>())
                {
                    bits[(int)supported / 8] |= (byte)(1 << (int)supported % 8);
                }

                answer.AddRange(bits);
                break;
            case Command.ReadBankMemory when p.Length >= 5:
                for (int i = 0; i < Word(p, 3); i++)
                {
                    answer.Add(BankAddress(p[0], Word(p, 1) + i) is { } address ? machine.Core.Memory.Peek(address) : (byte)0xff);
                }

                break;
            case Command.WriteBankMemory when p.Length >= 3:
                for (int i = 3; i < p.Length; i++)
                {
                    if (BankAddress(p[0], Word(p, 1) + i - 3) is { } address)
                    {
                        machine.Core.Memory.Poke(new TvcAddress(address), p[i]);
                    }
                }

                machine.OnChanged(hasMoved: false);
                break;
            case Command.ReadMemoryBlocks:
                for (int at = 4; at + 4 <= p.Length; at += 4)
                {
                    for (int i = 0; i < Word(p, at + 2); i++)
                    {
                        answer.Add(machine.Core.Memory.Peek((ushort)(Word(p, at) + i)));
                    }
                }

                break;
            case Command.EnableBreakOnInterrupt:
                BreakOnInterrupt(p.Length > 0 && p[0] != 0);
                break;
            case Command.AddBreakpoint when p.Length >= 2:
                // DeZog checks the condition after the stop
                int id = machine.Debugger.AddExecute(new TvcAddress(Word(p, 0))).Id;
                _breakpoints.Add(id);
                machine.OnChanged(hasMoved: false);
                answer.AddRange([(byte)id, (byte)(id >> 8)]);
                break;
            case Command.RemoveBreakpoint when p.Length >= 2:
                if (_breakpoints.Remove(Word(p, 0)))
                {
                    machine.Debugger.Remove(Word(p, 0));
                    machine.OnChanged(hasMoved: false);
                }

                break;
            case Command.AddWatchpoint when p.Length >= 6:
                answer.Add(AddWatchpoint(Word(p, 0), Word(p, 3), p[5]) ? (byte)0 : (byte)1);
                break;
            case Command.RemoveWatchpoint when p.Length >= 6:
                if (_watchpoints.Remove((Word(p, 0), Word(p, 3), p[5]), out int watchpoint))
                {
                    machine.Debugger.Remove(watchpoint);
                    machine.OnChanged(hasMoved: false);
                }

                break;
            case Command.ReadState:
                answer.AddRange(machine.Session.SaveState());
                break;
            case Command.WriteState:
                try
                {
                    machine.Session.LoadState(p);
                    machine.OnChanged(hasMoved: true);
                }
                catch (Exception ex) when (ex is InvalidDataException or NotSupportedException)
                {
                    // The answer has no error field: the machine stays as it was
                }

                break;
        }

        return notification is null ? [Frame([.. answer])] : [Frame([.. answer]), notification];
    }

    private byte[] Registers()
    {
        Z80Registers r = machine.Registers;
        var bytes = new List<byte>();
        foreach (ushort value in (ushort[])[r.PC, r.SP, r.AF, r.BC, r.DE, r.HL, r.IX, r.IY, r._AF_, r._BC_, r._DE_, r._HL_])
        {
            bytes.AddRange([(byte)value, (byte)(value >> 8)]);
        }

        bytes.AddRange([r.R, r.I, (byte)machine.Core.Cpu.IM, 0, 2, 0, 1]); // two slots, banks 0 and 1

        return [.. bytes];
    }

    private void SetRegister(byte number, ushort value)
    {
        Z80Registers r = machine.Registers;
        byte low = (byte)value;
        switch (number)
        {
            case 0: r.PC = value; break;
            case 1: r.SP = value; break;
            case 2: r.AF = value; break;
            case 3: r.BC = value; break;
            case 4: r.DE = value; break;
            case 5: r.HL = value; break;
            case 6: r.IX = value; break;
            case 7: r.IY = value; break;
            case 8: r._AF_ = value; break;
            case 9: r._BC_ = value; break;
            case 10: r._DE_ = value; break;
            case 11: r._HL_ = value; break;
            case 13: machine.Core.Cpu.IM = (Z80.IMMode)(value & 3); break;
            case 14: r.F = low; break;
            case 15: r.A = low; break;
            case 16: r.C = low; break;
            case 17: r.B = low; break;
            case 18: r.E = low; break;
            case 19: r.D = low; break;
            case 20: r.L = low; break;
            case 21: r.H = low; break;
            case 22: r.XL = low; break;
            case 23: r.XH = low; break;
            case 24: r.YL = low; break;
            case 25: r.YH = low; break;
            case >= 26 and <= 33:
                int pair = (number - 26) / 2;
                ushort old = pair switch { 0 => r._AF_, 1 => r._BC_, 2 => r._DE_, _ => r._HL_ };
                ushort changed = (number & 1) == 0 ? (ushort)(old & 0xff00 | low) : (ushort)(old & 0xff | low << 8);
                switch (pair)
                {
                    case 0: r._AF_ = changed; break;
                    case 1: r._BC_ = changed; break;
                    case 2: r._DE_ = changed; break;
                    default: r._HL_ = changed; break;
                }

                break;
            case 34: r.R = low; break;
            case 35: r.I = low; break;
            default: return;
        }

        machine.OnChanged(hasMoved: true);
    }

    /// <summary>Breakpoints 1 and 2 are DeZog's step targets.</summary>
    private void Continue(byte[] p)
    {
        DropTemporaries();
        foreach (int at in (int[])[0, 3])
        {
            if (at + 2 < p.Length && p[at] != 0)
            {
                _temporaries.Add(machine.Debugger.AddExecute(new TvcAddress(Word(p, at + 1))).Id);
            }
        }

        _stopsAtResume = machine.StopCount;
        _isWaiting = true;
        machine.Resume();
    }

    private byte[] PauseNotification()
    {
        _isWaiting = false;
        Reason reason = Reason.Manual;
        ushort address = machine.Registers.PC;
        string text = string.Empty;
        if (machine.StopCount != _stopsAtResume && machine.LastStop is { } stop)
        {
            reason = Reason.None;
            if (stop.Breakpoint is { } breakpoint)
            {
                int id = breakpoint.Id;
                if (_temporaries.Contains(id))
                {
                    reason = Reason.None;
                }
                else if (_breakpoints.Contains(id))
                {
                    reason = Reason.Breakpoint;
                }
                else if (_watchpoints.ContainsValue(id) && stop.Access is { } access)
                {
                    reason = access.Kind == BreakpointKind.MemoryWrite ? Reason.WatchWrite : Reason.WatchRead;
                    address = access.Address;
                }
                else if (id == _interruptBreakpoint)
                {
                    reason = Reason.Other;
                    text = $"interrupt, handler at {address:X4}h";
                }
                else
                {
                    // Not DeZog's: with reason 2 it would look for its own breakpoint there and continue
                    reason = Reason.Other;
                    text = $"YATE breakpoint #{id} at {address:X4}h";
                }
            }
        }

        DropTemporaries();
        machine.OnChanged(hasMoved: true);

        return Frame([0, NotificationPause, (byte)reason, (byte)address, (byte)(address >> 8), (byte)(address < 0x4000 ? 1 : 2), .. Encoding.ASCII.GetBytes(text), 0]);
    }

    private bool AddWatchpoint(ushort address, ushort size, byte access)
    {
        BreakpointKind? kind = (access & 3) switch
        {
            1 => BreakpointKind.MemoryRead,
            2 => BreakpointKind.MemoryWrite,
            3 => BreakpointKind.MemoryAccess,
            _ => null
        };
        if (kind is null || _watchpoints.ContainsKey((address, size, access)))
        {
            return kind is not null;
        }

        var watchpoint = new Breakpoint { Kind = kind.Value, Address = new TvcAddress(address), Length = Math.Clamp((int)size, 1, 0x10000 - address) };
        _watchpoints[(address, size, access)] = machine.Debugger.Add(watchpoint).Id;
        machine.OnChanged(hasMoved: false);

        return true;
    }

    private void BreakOnInterrupt(bool on)
    {
        if (on && _interruptBreakpoint is null)
        {
            _interruptBreakpoint = machine.Debugger.Add(new Breakpoint { Kind = BreakpointKind.Interrupt }).Id;
        }
        else if (!on && _interruptBreakpoint is { } id)
        {
            machine.Debugger.Remove(id);
            _interruptBreakpoint = null;
        }

        machine.OnChanged(hasMoved: false);
    }

    /// <summary>CLOSE or a lost client: the breakpoints of the session go, and the machine runs on.</summary>
    private void EndSession(bool resume = true)
    {
        foreach (int id in _breakpoints.Concat(_watchpoints.Values))
        {
            machine.Debugger.Remove(id);
        }

        _breakpoints.Clear();
        _watchpoints.Clear();
        DropTemporaries();
        BreakOnInterrupt(false);
        _isWaiting = false;
        if (resume)
        {
            machine.Resume();
        }
    }

    private void DropTemporaries()
    {
        foreach (int id in _temporaries)
        {
            machine.Debugger.Remove(id);
        }

        _temporaries.Clear();
    }

    /// <summary>The ZX48K's banks: 0 is 0000h-3FFFh, 1 is 4000h-FFFFh of the CPU's view.</summary>
    private static ushort? BankAddress(byte bank, int offset) => bank switch
    {
        0 when offset < 0x4000 => (ushort)offset,
        1 when offset < 0xc000 => (ushort)(0x4000 + offset),
        _ => null
    };

    private static ushort Word(byte[] p, int at) => at + 1 < p.Length ? (ushort)(p[at] | p[at + 1] << 8) : (ushort)0;

    /// <summary>A little-endian length of the rest, then the body, which starts with the sequence number.</summary>
    private static byte[] Frame(byte[] body) => [(byte)body.Length, (byte)(body.Length >> 8), (byte)(body.Length >> 16), (byte)(body.Length >> 24), .. body];
}
