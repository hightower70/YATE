using System;
using Avalonia.Controls;
using Avalonia.Threading;

namespace YATE.Expansion.HBS;

public partial class HbsStatusPane : UserControl
{
    private readonly DispatcherTimer _refreshTimer;

    public HbsStatusPane()
    {
        InitializeComponent();
        DataContext = new HbsStatusPaneViewModel();

        _refreshTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(250)
        };
        _refreshTimer.Tick += OnRefreshTick;
    }

    protected override void OnAttachedToVisualTree(Avalonia.VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        (DataContext as HbsStatusPaneViewModel)?.Refresh();
        _refreshTimer.Start();
    }

    protected override void OnDetachedFromVisualTree(Avalonia.VisualTreeAttachmentEventArgs e)
    {
        _refreshTimer.Stop();
        base.OnDetachedFromVisualTree(e);
    }

    private void OnRefreshTick(object? sender, EventArgs e)
    {
        (DataContext as HbsStatusPaneViewModel)?.Refresh();
    }
}