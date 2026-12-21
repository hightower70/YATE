using YATE.AvaloniaExpansion;
using YATE.AvaloniaHost.Configuration;
using YATE.AvaloniaHost.ViewModels;

namespace YATE.AvaloniaHost.Setup.Pages;

public partial class AudioSetupPage : AvaloniaSetupPageBase
{
    private readonly AvaloniaWindowPlacementSettings _settings;

    public AudioSetupPage()
    {
        _settings = new AvaloniaWindowPlacementSettings(AvaloniaSettingsPathProvider.GetConfigFileName());
        InitializeComponent();
    }

    public override void OnSetupPageActivating(AvaloniaSetupPageContext context)
    {
        if (DataContext is not AudioSetupViewModel)
        {
            DataContext = AudioSetupViewModel.FromSettings(_settings.LoadAudioSettings());
        }
    }

    public override void OnSetupPageDeactivating(AvaloniaSetupPageContext context)
    {
        if (context.CommitChanges && DataContext is AudioSetupViewModel viewModel)
        {
            _settings.SaveAudioSettings(viewModel.ToSettings());
        }
    }
}
