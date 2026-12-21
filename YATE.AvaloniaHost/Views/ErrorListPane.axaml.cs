using Avalonia.Controls;
using Avalonia.Input;
using YATE.AvaloniaHost.Ide;
using YATE.AvaloniaHost.ViewModels;

namespace YATE.AvaloniaHost.Views;

/// <summary>Thin, recreatable view over <see cref="ErrorListPaneViewModel"/> (the diagnostics live in the
/// VM so the pane can be docked/floated anywhere).</summary>
public partial class ErrorListPane : UserControl
{
    public ErrorListPane()
    {
        InitializeComponent();
    }

    private void OnErrorDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (DataContext is ErrorListPaneViewModel viewModel)
        {
            viewModel.Activate(ErrorList.SelectedItem as DiagnosticListItem);
        }
    }
}
