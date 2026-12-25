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

    private HbsStatusPaneViewModel? ViewModel => DataContext as HbsStatusPaneViewModel;

    protected override void OnAttachedToVisualTree(Avalonia.VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Refresh();
        _refreshTimer.Start();
    }

    protected override void OnDetachedFromVisualTree(Avalonia.VisualTreeAttachmentEventArgs e)
    {
        _refreshTimer.Stop();
        base.OnDetachedFromVisualTree(e);
    }

    private void OnRefreshTick(object? sender, EventArgs e) => Refresh();

    private void Refresh()
    {
        ViewModel?.Refresh();
        LineView.Show(HbsSerialLineStore.Line, HbsSerialLineStore.Error);
    }
}
