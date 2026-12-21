namespace YATE.AvaloniaHost.ViewModels;

public sealed class DockPaneContent
{
    public DockPaneContent(object viewModel)
    {
        ViewModel = viewModel;
    }

    public object ViewModel { get; }
}
