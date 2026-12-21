using System.Collections.ObjectModel;
using YATE.AvaloniaExpansion;

namespace YATE.AvaloniaHost.ViewModels;

public sealed class SetupDialogViewModel : ViewModelBase
{
    public SetupDialogViewModel(AvaloniaSetupCatalog catalog)
    {
        RootItems = catalog.BuildTree();
    }

    public ObservableCollection<AvaloniaSetupTreeItem> RootItems { get; private set; }

    public void ReplaceCatalog(AvaloniaSetupCatalog catalog)
    {
        RootItems = catalog.BuildTree();
        OnPropertyChanged(nameof(RootItems));
    }
}
