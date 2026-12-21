#nullable enable

using YATE.Core.Emulation.States;
using YATE.Emulator.Z80CPU;

namespace YATE.Core.Emulation;

/// <summary>
/// The time the CPU loses at the video memory. The TVC gives the video memory in turns of 320 ns to the CPU and to the
/// picture, and holds the CPU's clock for 1 to 4 half periods until it is the CPU's turn. It stands between the CPU and
/// the memory while it is in use. The timing is that of the TVC's hardware book (2.2.4, figures 20 to 22), as FreeTVC's
/// documents quote it; nobody has compared it with a real machine yet.
/// </summary>
internal sealed class ClockStretching(PortableTvcMemory memory, Z80 cpu) : IZ80Memory, IPortableTvcState
{
    private const int OpcodeFetchLength = 4;
    private const int MemoryCycleLength = 3;

    // Half periods to wait, by where in its cycle of four the video memory is when the CPU's access starts.
    private static readonly int[] s_accessWaits = [2, 1, 4, 3];
    private static readonly int[] s_opcodeFetchWaits = [3, 2, 1, 4];

    private readonly IZ80Memory _memory = memory;
    private int _oddHalfPeriod;
    private int _waited;
    private int _length;
    private int _accesses;
    private int _prefix;
    private int _opcode;

    public byte Read(ushort address, bool m1State = false)
    {
        if (m1State)
        {
            byte opcode = _memory.Read(address, true);
            BeginStep(opcode);
            Wait(address, s_opcodeFetchWaits);
            _length = OpcodeFetchLength;

            return opcode;
        }

        Access(address);

        return _memory.Read(address);
    }

    public void Write(ushort address, byte value)
    {
        Access(address);
        _memory.Write(address, value);
    }

    public void SetCPU(Z80 cpu)
    {
    }

    /// <summary>Call it before the CPU accepts an interrupt, which writes to the stack without fetching an opcode.</summary>
    public void BeginInterrupt()
    {
        const int acknowledgeLength = 7;
        _prefix = 0;
        _opcode = 0;
        _accesses = 0;
        _length = acknowledgeLength;
    }

    /// <summary>The whole T-states lost so far in this instruction.</summary>
    public ulong LostTStates => (ulong)(_oddHalfPeriod + _waited >> 1);

    /// <summary>The whole T-states lost since the last call. A half one is kept for the next.</summary>
    public ulong TakeLostTStates()
    {
        int halves = _oddHalfPeriod + _waited;
        _oddHalfPeriod = halves & 1;
        _waited = 0;

        return (ulong)(halves >> 1);
    }

    public void SyncState(StateArchive archive)
    {
        archive.Sync(ref _oddHalfPeriod);
        archive.Sync(ref _prefix);
        archive.Sync(ref _opcode);
    }

    private void BeginStep(byte opcode)
    {
        // The CPU runs a prefix as a step of its own; DD CB and FD CB come in one step, and CB is the opcode then.
        _prefix = cpu.InstructionDone ? 0 : _opcode;
        _opcode = opcode;
        _accesses = 0;
        _length = 0;
    }

    private void Access(ushort address)
    {
        _length += InternalTStatesBefore(_prefix, _opcode, _accesses);
        Wait(address, s_accessWaits);
        _length += MemoryCycleLength;
        _accesses++;
    }

    private void Wait(ushort address, int[] waits)
    {
        if (memory.IsVideoMemoryMapped(address))
        {
            int phase = (int)((cpu.TotalTState + (ulong)_length) * 2) + _oddHalfPeriod + _waited;
            _waited += waits[phase & 3];
        }
    }

    /// <summary>
    /// The T-states in which an instruction does something else before its nth access to the memory after the opcode.
    /// </summary>
    private static int InternalTStatesBefore(int prefix, int opcode, int access)
    {
        switch (prefix)
        {
            case 0xcb:
                return access == 1 ? 1 : 0; // SET 0,(HL): 4 4 4 3

            case 0xed:
                return opcode switch
                {
                    0x67 or 0x6f when access == 1 => 4,                 // RRD: 4 4 3 4 3
                    0xa2 or 0xaa or 0xb2 or 0xba when access == 0 => 5, // INI: 4 5 4 3, the port comes first
                    0xa3 or 0xab or 0xb3 or 0xbb when access == 0 => 1, // OUTI: 4 5 3 4
                    _ => 0
                };

            case 0xdd or 0xfd when opcode == 0xcb:
                return access switch { 2 => 2, 3 => 1, _ => 0 }; // SET 0,(IX+d): 4 4 3 5 4 3

            case 0xdd or 0xfd when opcode == 0x36:
                return access == 2 ? 2 : 0; // LD (IX+d),n: 4 4 3 5 3

            case 0xdd or 0xfd when opcode is 0x34 or 0x35:
                return access switch { 1 => 5, 2 => 1, _ => 0 }; // INC (IX+d): 4 4 3 5 4 3

            case 0xdd or 0xfd when opcode is >= 0x40 and < 0xc0 && opcode != 0x76 && ((opcode & 7) == 6 || (opcode & 0xf8) == 0x70):
                return access == 1 ? 5 : 0; // LD r,(IX+d): 4 4 3 5 3
        }

        return opcode switch
        {
            0x34 or 0x35 => access == 1 ? 1 : 0,         // INC (HL): 4 4 3
            0xe3 => access == 2 ? 1 : 0,                 // EX (SP),HL: 4 3 4 3 5
            0xcd => access == 2 ? 1 : 0,                 // CALL nn: 4 3 4 3 3
            0x10 => access == 0 ? 1 : 0,                 // DJNZ: 5 3 5
            >= 0xc0 => (opcode & 7) switch
            {
                4 => access == 2 ? 1 : 0,                // CALL cc,nn
                0 or 7 => access == 0 ? 1 : 0,           // RET cc: 5 3 3, RST: 5 3 3
                5 => access == 0 ? 1 : 0,                // PUSH: 5 3 3
                _ => 0
            },
            _ => 0
        };
    }
}
