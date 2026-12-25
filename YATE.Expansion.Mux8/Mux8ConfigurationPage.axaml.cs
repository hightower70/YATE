using YATE.AvaloniaExpansion;

namespace YATE.Expansion.Mux8;

public partial class Mux8ConfigurationPage : AvaloniaSetupPageBase
{
    public Mux8ConfigurationPage()
    {
        InitializeComponent();
    }

    public override void OnSetupPageActivating(AvaloniaSetupPageContext context)
    {
        if (DataContext is not Mux8ConfigurationViewModel)
        {
            var viewModel = Mux8ConfigurationViewModel.FromSettings(context.ModuleSettings, context.HostServices?.GetAvailableSerialPorts() ?? []);
            viewModel.Save(context.ModuleSettings); // with the default values, to see later what the user changes
            DataContext = viewModel;
        }
    }

    public override void OnSetupPageDeactivating(AvaloniaSetupPageContext context)
    {
        if (DataContext is Mux8ConfigurationViewModel viewModel)
        {
            SaveSettings(context, viewModel.Save);
        }
    }
}
