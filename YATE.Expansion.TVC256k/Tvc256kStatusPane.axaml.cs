using System;
using Avalonia.Controls;
using Avalonia.Threading;

namespace YATE.Expansion.TVC256k;

public partial class Tvc256kStatusPane : UserControl
{
    private readonly DispatcherTimer _refreshTimer;

    public Tvc256kStatusPane()
    {
        InitializeComponent();
        DataContext = new Tvc256kStatusPaneViewModel();

        _refreshTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(100)
        };
        _refreshTimer.Tick += OnRefreshTick;
    }

    protected override void OnAttachedToVisualTree(Avalonia.VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        (DataContext as Tvc256kStatusPaneViewModel)?.Refresh();
        _refreshTimer.Start();
    }

    protected override void OnDetachedFromVisualTree(Avalonia.VisualTreeAttachmentEventArgs e)
    {
        _refreshTimer.Stop();
        base.OnDetachedFromVisualTree(e);
    }

    private void OnRefreshTick(object? sender, EventArgs e)
    {
        (DataContext as Tvc256kStatusPaneViewModel)?.Refresh();
    }

    private void OnVoicePreviousClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        (DataContext as Tvc256kStatusPaneViewModel)?.SelectPreviousVoice();
    }

    private void OnVoiceNextClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        (DataContext as Tvc256kStatusPaneViewModel)?.SelectNextVoice();
    }

    private void OnSpritePreviousClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        (DataContext as Tvc256kStatusPaneViewModel)?.SelectPreviousSprite();
    }

    private void OnSpriteNextClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        (DataContext as Tvc256kStatusPaneViewModel)?.SelectNextSprite();
    }
}
