namespace YATE.Core.Emulation.Debug;

public sealed class M6845RegisterSnapshot
{
    public M6845RegisterSnapshot(byte[] registers, byte registerAddress)
    {
        Registers = registers;
        RegisterAddress = registerAddress;
    }

    public byte[] Registers { get; }

    public byte RegisterAddress { get; }
}
