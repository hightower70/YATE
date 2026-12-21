#nullable enable

namespace YATE.Core.Emulation;

/// <summary>
/// When within an instruction the CPU writes, or reads a port. The CPU counts the time of an instruction only as a whole, but the beam goes
/// on by up to nine characters meanwhile.
/// </summary>
internal static class WriteTiming
{
    /// <summary>From the start of a bus cycle until the byte arrives, as FreeTVC counts it.</summary>
    private const int Latency = 2;

    private const int WriteCycleLength = 3;

    /// <returns>
    /// T-states since the start of the opcode, or of the opcode after the prefix.
    /// </returns>
    /// <param name="isSecond">For the second byte of a 16-bit write.</param>
    public static int GetDelay(byte prefix, byte opcode, bool isSecond) =>
        GetFirstCycle(prefix, opcode) + (isSecond ? WriteCycleLength : 0) + Latency;

    /// <summary>When the CPU accepts an interrupt, it writes the return address after seven T-states.</summary>
    public static int GetInterruptDelay(bool isSecond) => 7 + (isSecond ? WriteCycleLength : 0) + Latency;

    private static int GetFirstCycle(byte prefix, byte opcode)
    {
        switch (prefix)
        {
            case 0xcb:
                return 8; // SET 0,(HL): 4 4 3

            case 0xed:
                return opcode switch
                {
                    0x43 or 0x53 or 0x63 or 0x73 => 10,  // LD (nn),BC: 4 3 3 3 3
                    0x67 or 0x6f => 11,                  // RRD: 4 3 4 3
                    0xa0 or 0xa8 or 0xb0 or 0xb8 => 7,   // LDI: 4 3 5
                    0xa2 or 0xaa or 0xb2 or 0xba => 9,   // INI: 5 4 3; it reads the port 4 T-states before
                    0xa3 or 0xab or 0xb3 or 0xbb => 8,   // OUTI: 5 3 4
                    _ => 4                               // OUT (C),r: 4 4
                };

            case 0xdd or 0xfd when opcode is 0xcb or 0x34 or 0x35:
                return 16; // SET 0,(IX+d): 4 3 5 4 3, INC (IX+d) too

            case 0xdd or 0xfd when opcode is 0x36 or >= 0x70 and <= 0x77:
                return 12; // LD (IX+d),r: 4 3 5 3
        }

        return opcode switch
        {
            0x22 or 0x32 => 10,                      // LD (nn),HL: 4 3 3 3 3
            0x34 or 0x35 => 8,                       // INC (HL): 4 4 3
            0x36 or 0xd3 or 0xdb => 7,               // LD (HL),n: 4 3 3, OUT (n),A and IN A,(n): 4 3 4
            0xcd or 0xe3 => 11,                      // CALL nn, EX (SP),HL: 4 3 4 3 3
            >= 0xc0 when (opcode & 7) == 4 => 11,    // CALL cc,nn
            >= 0xc0 when (opcode & 7) is 5 or 7 => 5, // PUSH, RST: 5 3 3
            _ => 4                                   // LD (HL),r: 4 3
        };
    }
}
