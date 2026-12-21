using YATE.AvaloniaHost.Configuration;
using YATE.AvaloniaHost.ViewModels;
using YATE.AvaloniaHost.Setup;
using YATE.AvaloniaExpansion;
using Avalonia.Interactivity;
using YATE.AvaloniaHost.Dialogs;
using Avalonia.Controls;

namespace YATE.AvaloniaHost.Setup.Pages;

public partial class ExpansionSetupPage : AvaloniaSetupPageBase
{
    private readonly AvaloniaWindowPlacementSettings _settings;
    private Window? _owner;

    public ExpansionSetupPage()
    {
        _settings = new AvaloniaWindowPlacementSettings(AvaloniaSettingsPathProvider.GetConfigFileName());
        InitializeComponent();
    }

    public override void OnSetupPageActivating(AvaloniaSetupPageContext context)
    {
        _owner = context.Owner;
        if (DataContext is not ExpansionSetupViewModel)
        {
            var catalog = new AvaloniaExpansionPluginCatalog(AvaloniaExpansionPluginCatalog.DefaultExpansionDirectory);
            DataContext = new ExpansionSetupViewModel(catalog.Discover(), _settings.LoadExpansionSettings());
        }
    }

    public override void OnSetupPageDeactivating(AvaloniaSetupPageContext context)
    {
        if (context.CommitChanges && DataContext is ExpansionSetupViewModel viewModel)
        {
            AvaloniaExpansionSettings previous = _settings.LoadExpansionSettings();
            AvaloniaExpansionSettings updated = viewModel.ToSettings();
            _settings.SaveExpansionSettings(updated);
            if (!previous.ContentEquals(updated))
            {
                context.RestartRequired = true;
            }
        }
    }

    private async void OnAddExpansionClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not ExpansionSetupViewModel viewModel)
        {
            return;
        }

        var catalog = new AvaloniaExpansionPluginCatalog(AvaloniaExpansionPluginCatalog.DefaultExpansionDirectory);
        var dialog = new AddExpansionDialog(catalog.Discover(), viewModel.ToSettings());
        if (_owner is not null && await dialog.ShowDialog<bool?>(_owner) == true)
        {
            viewModel.AddExpansion(dialog.SelectedExpansion, dialog.SelectedSlotIndex);
        }
    }

    private void OnRemoveExpansionClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is ExpansionSetupViewModel viewModel)
        {
            viewModel.RemoveSelectedExpansion();
        }
    }
}
