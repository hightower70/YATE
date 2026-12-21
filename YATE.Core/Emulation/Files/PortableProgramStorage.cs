namespace YATE.Core.Emulation.Files;

public sealed class PortableProgramStorage
{
    public const int StorageSize = 65536;

    public enum ProgramType
    {
        Ascii,
        Program
    }

    public PortableProgramStorage()
    {
        Data = new byte[StorageSize];
    }

    public byte[] Data { get; }
    public ushort Length { get; set; }
    public bool CopyProtect { get; set; }
    public bool AutoStart { get; set; }
    public ProgramType FileType { get; set; } = ProgramType.Program;

    public void SetFileTypeByte(byte fileType)
    {
        FileType = fileType switch
        {
            0x00 => ProgramType.Ascii,
            0x01 => ProgramType.Program,
            _ => FileType
        };
    }
}
