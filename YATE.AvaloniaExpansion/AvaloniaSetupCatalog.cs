using System.Collections.ObjectModel;

namespace YATE.AvaloniaExpansion;

public sealed class AvaloniaSetupCatalog
{
    private readonly List<AvaloniaSetupModuleInfo> _modules = new();

    public IReadOnlyList<AvaloniaSetupModuleInfo> Modules => _modules;

    public void AddModule(AvaloniaSetupModuleInfo module)
    {
        if (module.Pages.Count > 0)
        {
            _modules.Add(module);
        }
    }

    public void AddProvider(IAvaloniaSetupPageProvider provider)
    {
        foreach (AvaloniaSetupModuleInfo module in provider.GetSetupModules())
        {
            AddModule(module);
        }
    }

    public ObservableCollection<AvaloniaSetupTreeItem> BuildTree()
    {
        ObservableCollection<AvaloniaSetupTreeItem> rootItems = new();

        foreach (AvaloniaSetupModuleInfo module in _modules)
        {
            AvaloniaSetupTreeItem moduleItem = new(module.DisplayName, module, module.Pages[0], -1, module.SlotIndex);
            for (int pageIndex = 0; pageIndex < module.Pages.Count; pageIndex++)
            {
                moduleItem.Children.Add(new AvaloniaSetupTreeItem(module, module.Pages[pageIndex], pageIndex));
            }

            rootItems.Add(moduleItem);
        }

        return rootItems;
    }
}
