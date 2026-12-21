using System;
using System.Collections.Generic;
using Avalonia.Controls;
using Avalonia.Interactivity;
using YATE.AvaloniaHost.Configuration;
using YATE.AvaloniaHost.Gamebase;
using YATE.AvaloniaHost.ViewModels;

namespace YATE.AvaloniaHost.Dialogs;

public partial class GamebaseBrowserDialog : Window
{
    private readonly GamebaseBrowserViewModel _viewModel = new();

    public GamebaseBrowserDialog()
    {
        InitializeComponent();
        DataContext = _viewModel;
    }

    public string SelectedFileName { get; private set; } = string.Empty;

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        LoadCatalog();
    }

    private void LoadCatalog()
    {
        try
        {
            var settings = new AvaloniaWindowPlacementSettings(AvaloniaSettingsPathProvider.GetConfigFileName());
            IReadOnlyList<GamebaseEntry> games = new GamebaseCatalogReader().Load(settings.LoadGamebaseSettings());
            _viewModel.LoadGames(games);
        }
        catch (Exception ex)
        {
            _viewModel.StatusText = $"GameBase load failed: {ex.Message}";
        }
    }

    private void OnLoadClick(object? sender, RoutedEventArgs e)
    {
        SelectedFileName = _viewModel.SelectedGamePath;
        Close(!string.IsNullOrWhiteSpace(SelectedFileName));
    }
}
