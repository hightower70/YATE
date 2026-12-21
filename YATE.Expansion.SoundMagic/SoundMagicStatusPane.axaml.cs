using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;

namespace YATE.Expansion.SoundMagic;

public partial class SoundMagicStatusPane : UserControl
{
    private readonly DispatcherTimer _refreshTimer;

    public SoundMagicStatusPane()
    {
        InitializeComponent();
        DataContext = new SoundMagicStatusPaneViewModel();

        _refreshTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(100)
        };
        _refreshTimer.Tick += OnRefreshTick;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (DataContext is SoundMagicStatusPaneViewModel viewModel)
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
        if (DataContext is SoundMagicStatusPaneViewModel viewModel)
        {
            viewModel.Refresh();
        }
    }

    private void OnSaaVoicePreviousClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is SoundMagicStatusPaneViewModel viewModel)
        {
            viewModel.PreviousSaaVoice();
        }
    }

    private void OnSaaVoiceNextClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is SoundMagicStatusPaneViewModel viewModel)
        {
            viewModel.NextSaaVoice();
        }
    }

    private void OnYmVoicePreviousClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is SoundMagicStatusPaneViewModel viewModel)
        {
            viewModel.PreviousYmVoice();
        }
    }

    private void OnYmVoiceNextClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is SoundMagicStatusPaneViewModel viewModel)
        {
            viewModel.NextYmVoice();
        }
    }
}
