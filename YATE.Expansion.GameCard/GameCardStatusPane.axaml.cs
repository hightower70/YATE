using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;

namespace YATE.Expansion.GameCard;

public partial class GameCardStatusPane : UserControl
{
    private readonly DispatcherTimer _refreshTimer;

    public GameCardStatusPane()
    {
        InitializeComponent();
        DataContext = new GameCardStatusPaneViewModel();

        _refreshTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(100)
        };
        _refreshTimer.Tick += OnRefreshTick;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (DataContext is GameCardStatusPaneViewModel viewModel)
        {
            viewModel.Refresh();
        }

        _refreshTimer.Start();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _refreshTimer.Stop();
        base.OnDetachedFromVisualTree(e);
    }

    private void OnRefreshTick(object? sender, EventArgs e)
    {
        if (DataContext is GameCardStatusPaneViewModel viewModel)
        {
            viewModel.Refresh();
        }
    }
}
