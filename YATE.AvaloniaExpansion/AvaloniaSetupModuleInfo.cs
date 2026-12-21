using System.Collections.ObjectModel;

namespace YATE.AvaloniaExpansion;

public sealed class AvaloniaSetupModuleInfo
{
    public AvaloniaSetupModuleInfo(
        string displayName,
        object? module,
        IEnumerable<AvaloniaSetupPageInfo> pages,
        int slotIndex = -1,
        IDictionary<string, string>? settings = null)
    {
        DisplayName = displayName;
        Module = module;
        SlotIndex = slotIndex;
        Settings = settings ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        Pages = new ReadOnlyCollection<AvaloniaSetupPageInfo>(pages.ToList());
    }

    public string DisplayName { get; }
    public object? Module { get; }
    public int SlotIndex { get; }
    public IDictionary<string, string> Settings { get; }
    public IReadOnlyList<AvaloniaSetupPageInfo> Pages { get; }
}
