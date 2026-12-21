using YATE.Core.Emulation.Debug;

namespace YATE.AvaloniaHost.ViewModels;

public sealed class MemoryStatusPaneViewModel : ViewModelBase
{
    private string _port02 = "00";
    private string _port03 = "00";
    private string _port0f = "00";
    private string _hardwareVersion = string.Empty;
    private string _page0MappedName = string.Empty;
    private string _page1MappedName = string.Empty;
    private string _page2MappedName = string.Empty;
    private string _page3MappedName = string.Empty;
    private string _extensionSlot = "0";
    private string _visibleVideoPage = "0";
    private string _page1VideoPage = "0";
    private string _page2VideoPage = "0";

    public string Port02 { get => _port02; private set => SetProperty(ref _port02, value); }
    public string Port03 { get => _port03; private set => SetProperty(ref _port03, value); }
    public string Port0F { get => _port0f; private set => SetProperty(ref _port0f, value); }
    public string HardwareVersion { get => _hardwareVersion; private set => SetProperty(ref _hardwareVersion, value); }
    public string Page0MappedName { get => _page0MappedName; private set => SetProperty(ref _page0MappedName, value); }
    public string Page1MappedName { get => _page1MappedName; private set => SetProperty(ref _page1MappedName, value); }
    public string Page2MappedName { get => _page2MappedName; private set => SetProperty(ref _page2MappedName, value); }
    public string Page3MappedName { get => _page3MappedName; private set => SetProperty(ref _page3MappedName, value); }
    public string ExtensionSlot { get => _extensionSlot; private set => SetProperty(ref _extensionSlot, value); }
    public string VisibleVideoPage { get => _visibleVideoPage; private set => SetProperty(ref _visibleVideoPage, value); }
    public string Page1VideoPage { get => _page1VideoPage; private set => SetProperty(ref _page1VideoPage, value); }
    public string Page2VideoPage { get => _page2VideoPage; private set => SetProperty(ref _page2VideoPage, value); }

    public void Update(MemoryStatusSnapshot snapshot)
    {
        Port02 = snapshot.Port02.ToString("X2");
        Port03 = snapshot.Port03.ToString("X2");
        Port0F = snapshot.Port0F.ToString("X2");
        HardwareVersion = snapshot.HardwareVersion;
        Page0MappedName = snapshot.Page0MappedName;
        Page1MappedName = snapshot.Page1MappedName;
        Page2MappedName = snapshot.Page2MappedName;
        Page3MappedName = snapshot.Page3MappedName;
        ExtensionSlot = snapshot.ExtensionSlot.ToString();
        VisibleVideoPage = snapshot.VisibleVideoPage.ToString();
        Page1VideoPage = snapshot.Page1VideoPage.ToString();
        Page2VideoPage = snapshot.Page2VideoPage.ToString();
    }
}
