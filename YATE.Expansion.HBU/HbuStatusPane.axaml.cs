using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;

namespace YATE.Expansion.HBU;

public partial class HbuStatusPane : UserControl
{
    private readonly HbuStatusPaneViewModel _viewModel = new();
    private readonly DispatcherTimer _refreshTimer = new() { Interval = TimeSpan.FromMilliseconds(100) };

    public HbuStatusPane()
    {
        InitializeComponent();
        DataContext = _viewModel;
        _refreshTimer.Tick += (_, _) => _viewModel.Refresh();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _viewModel.Refresh();
        _refreshTimer.Start();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _refreshTimer.Stop();
        base.OnDetachedFromVisualTree(e);
    }
}
