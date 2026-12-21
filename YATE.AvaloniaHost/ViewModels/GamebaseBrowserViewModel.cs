using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using Avalonia.Media.Imaging;
using YATE.AvaloniaHost.Gamebase;

namespace YATE.AvaloniaHost.ViewModels;

public sealed class GamebaseBrowserViewModel : ViewModelBase
{
    private GamebaseEntry? _selectedGame;
    private Bitmap? _screenshot;
    private string _statusText = string.Empty;

    public ObservableCollection<GamebaseEntry> Games { get; } = new();

    public GamebaseEntry? SelectedGame
    {
        get => _selectedGame;
        set
        {
            if (SetProperty(ref _selectedGame, value))
            {
                LoadScreenshot();
                OnPropertyChanged(nameof(HasSelection));
            }
        }
    }

    public Bitmap? Screenshot
    {
        get => _screenshot;
        private set => SetProperty(ref _screenshot, value);
    }

    public string StatusText
    {
        get => _statusText;
        set => SetProperty(ref _statusText, value);
    }

    public bool HasSelection => SelectedGame is not null;

    public string SelectedGamePath => SelectedGame?.GamePath ?? string.Empty;

    public void LoadGames(IReadOnlyList<GamebaseEntry> games)
    {
        Games.Clear();
        foreach (GamebaseEntry game in games)
        {
            Games.Add(game);
        }

        SelectedGame = Games.Count > 0 ? Games[0] : null;
        StatusText = Games.Count == 0 ? "No game found" : $"{Games.Count} games";
    }

    private void LoadScreenshot()
    {
        Bitmap? oldScreenshot = _screenshot;
        Screenshot = null;
        oldScreenshot?.Dispose();

        if (SelectedGame is null || string.IsNullOrWhiteSpace(SelectedGame.ScreenshotPath) || !File.Exists(SelectedGame.ScreenshotPath))
        {
            return;
        }

        try
        {
            Screenshot = new Bitmap(SelectedGame.ScreenshotPath);
        }
        catch
        {
            Screenshot = null;
        }
    }
}
