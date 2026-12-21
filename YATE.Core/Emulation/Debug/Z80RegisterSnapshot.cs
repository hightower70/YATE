namespace YATE.Core.Emulation.Debug;

public sealed record Z80RegisterSnapshot(
    ushort AF,
    ushort BC,
    ushort DE,
    ushort HL,
    ushort AFAlt,
    ushort BCAlt,
    ushort DEAlt,
    ushort HLAlt,
    ushort IX,
    ushort IY,
    ushort PC,
    ushort SP,
    ushort IR,
    ushort WZ)
{
    public byte F => (byte)(AF & 0xff);
    public bool Sign => (F & 0x80) != 0;
    public bool Zero => (F & 0x40) != 0;
    public bool Flag5 => (F & 0x20) != 0;
    public bool HalfCarry => (F & 0x10) != 0;
    public bool Flag3 => (F & 0x08) != 0;
    public bool ParityOverflow => (F & 0x04) != 0;
    public bool Subtract => (F & 0x02) != 0;
    public bool Carry => (F & 0x01) != 0;
}
