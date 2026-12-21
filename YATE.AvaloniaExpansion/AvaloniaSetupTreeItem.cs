using System.Collections.ObjectModel;

namespace YATE.AvaloniaExpansion;

public sealed class AvaloniaSetupTreeItem
{
    public AvaloniaSetupTreeItem(AvaloniaSetupModuleInfo module, AvaloniaSetupPageInfo page, int pageIndex)
        : this(page.PageName, module, page, pageIndex, -1)
    {
    }

    public AvaloniaSetupTreeItem(string displayName, AvaloniaSetupModuleInfo module, AvaloniaSetupPageInfo page, int pageIndex, int slotIndex = -1)
    {
        DisplayName = displayName;
        Module = module;
        Page = page;
        PageIndex = pageIndex;
        SlotIndex = slotIndex;
    }

    public string DisplayName { get; }
    public AvaloniaSetupModuleInfo Module { get; }
    public AvaloniaSetupPageInfo Page { get; }
    public int PageIndex { get; }
    public int SlotIndex { get; }
    public string SlotText => SlotIndex >= 0 ? $"[Slot #{SlotIndex}]" : string.Empty;
    public bool HasSlot => SlotIndex >= 0;
    public ObservableCollection<AvaloniaSetupTreeItem> Children { get; } = new();
}
