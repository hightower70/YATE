namespace YATE.Core.Emulation.Debug;

public sealed class MemoryStatusSnapshot
{
    public MemoryStatusSnapshot(
        byte port02,
        byte port03,
        byte port0f,
        string hardwareVersion,
        string page0MappedName,
        string page1MappedName,
        string page2MappedName,
        string page3MappedName,
        int extensionSlot,
        int visibleVideoPage,
        int page1VideoPage,
        int page2VideoPage)
    {
        Port02 = port02;
        Port03 = port03;
        Port0F = port0f;
        HardwareVersion = hardwareVersion;
        Page0MappedName = page0MappedName;
        Page1MappedName = page1MappedName;
        Page2MappedName = page2MappedName;
        Page3MappedName = page3MappedName;
        ExtensionSlot = extensionSlot;
        VisibleVideoPage = visibleVideoPage;
        Page1VideoPage = page1VideoPage;
        Page2VideoPage = page2VideoPage;
    }

    public byte Port02 { get; }
    public byte Port03 { get; }
    public byte Port0F { get; }
    public string HardwareVersion { get; }
    public string Page0MappedName { get; }
    public string Page1MappedName { get; }
    public string Page2MappedName { get; }
    public string Page3MappedName { get; }
    public int ExtensionSlot { get; }
    public int VisibleVideoPage { get; }
    public int Page1VideoPage { get; }
    public int Page2VideoPage { get; }
}
