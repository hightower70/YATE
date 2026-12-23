using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using YATE.Automation.Capture;
using YATE.AvaloniaHost.Configuration;
using YATE.AvaloniaHost.Dialogs;
using YATE.AvaloniaHost.Platform;
using YATE.AvaloniaHost.Views;
using YATE.Core.Emulation.States;

namespace YATE.AvaloniaHost;

/// <summary>The part of the main window for the full screen, the volume, pictures of the screen and saved games.</summary>
public partial class MainWindow
{
    private const string NoProgramName = "TVC";
    private const int VolumeStep = 10;

    private readonly SavedGameStore _savedGames =
        new(Path.Combine(Path.GetDirectoryName(AvaloniaSettingsPathProvider.GetConfigFileName())!, "SavedGames"));

    private readonly DispatcherTimer _noticeTimer = new() { Interval = TimeSpan.FromSeconds(2.5) };
    private string _programName = NoProgramName;
    private WindowState? _stateBeforeFullScreen;
    private PictureDialog? _pictureDialog;
    private VideoRecorder? _video;
    private bool _isMuted;
    private bool _isNamingGame;

    private void InitializeEverydayControls()
    {
        _noticeTimer.Tick += (_, _) =>
        {
            _noticeTimer.Stop();
            _displayPane.Notice = null;
        };
        VolumeSlider.Value = _windowPlacementSettings.LoadVolume();
        VolumeSlider.ValueChanged += (_, _) => ApplyVolume();
        ApplyVolume();
        ApplyPicture(_windowPlacementSettings.LoadPictureSettings());
    }

    /// <summary>A message over the picture, because in the full screen there is no other place.</summary>
    private void ShowNotice(string text)
    {
        UpdateDiagnosticsPanel(text);
        _displayPane.Notice = text;
        _noticeTimer.Stop();
        _noticeTimer.Start();
    }

    // --- Full screen --------------------------------------------------------------------------------

    private void OnFullScreenClick(object? sender, RoutedEventArgs e) => SwitchFullScreen();

    private void SwitchFullScreen()
    {
        if (_stateBeforeFullScreen is { } state)
        {
            LeaveFullScreen();
            WindowState = state;
            return;
        }

        _stateBeforeFullScreen = WindowState;
        var pane = new EmulatorDisplayPane(isFullScreen: true) { DataContext = _displayPane };
        FullScreenHost.Child = pane;
        FullScreenHost.IsVisible = true;
        WindowFrame.IsVisible = false;
        _toolbars.SetFloatingVisible(false);
        WindowState = WindowState.FullScreen;
        pane.Focus();
        ShowNotice("Alt+Enter returns to the window");
    }

    /// <summary>Shows the window again, in whatever state it is.</summary>
    private void LeaveFullScreen()
    {
        _stateBeforeFullScreen = null;
        FullScreenHost.IsVisible = false;
        FullScreenHost.Child = null;
        WindowFrame.IsVisible = true;
        _toolbars.SetFloatingVisible(true);
        Focus();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == WindowStateProperty)
        {
            UpdateWindowFrame();
        }

        // The system can end the full screen too.
        if (change.Property == WindowStateProperty && _stateBeforeFullScreen is not null &&
            change.GetNewValue<WindowState>() is WindowState.Normal or WindowState.Maximized)
        {
            LeaveFullScreen();
        }
    }

    // --- Picture ------------------------------------------------------------------------------------

    private void OnSharpPictureClick(object? sender, RoutedEventArgs e) => ChoosePicture(PictureStyle.Sharp);

    private void OnScanLinesPictureClick(object? sender, RoutedEventArgs e) => ChoosePicture(PictureStyle.ScanLines);

    private void OnCrtPictureClick(object? sender, RoutedEventArgs e) => ChoosePicture(PictureStyle.Crt);

    private void OnPalTvPictureClick(object? sender, RoutedEventArgs e) => ChoosePicture(PictureStyle.PalTv);

    private void OnBlackAndWhiteTvPictureClick(object? sender, RoutedEventArgs e) => ChoosePicture(PictureStyle.BlackAndWhiteTv);

    private void OnNextPictureClick(object? sender, RoutedEventArgs e) =>
        ChoosePicture((PictureStyle)(((int)_displayPane.PictureSettings.Style + 1) % Enum.GetValues<PictureStyle>().Length));

    private void ChoosePicture(PictureStyle style)
    {
        ChangePicture(_displayPane.PictureSettings with { Style = style });
        ShowNotice(style switch
        {
            PictureStyle.Sharp => "Sharp picture",
            PictureStyle.ScanLines => "Scan lines",
            PictureStyle.Crt when TvcScreen.HasShaders => "CRT TV",
            PictureStyle.Crt => "CRT TV needs a graphics card: only scan lines are shown",
            PictureStyle.PalTv when TvcScreen.HasShaders => TvcScreen.HasColourSignal ? "PAL TV" : "PAL TV, without colour: the switch at the back is on black and white",
            PictureStyle.PalTv => "PAL TV needs a graphics card: only scan lines are shown",
            _ when TvcScreen.HasShaders => "Black and white TV",
            _ => "Black and white TV needs a graphics card: only grey scan lines are shown"
        });
    }

    private void OnAdjustPictureClick(object? sender, RoutedEventArgs e)
    {
        if (_pictureDialog is not null)
        {
            _pictureDialog.Activate();
            return;
        }

        _pictureDialog = new PictureDialog(_displayPane.PictureSettings);
        _pictureDialog.SettingsChanged += ApplyPicture;
        _pictureDialog.Closed += (_, _) =>
        {
            _pictureDialog = null;
            SavePicture();
        };
        _pictureDialog.Show(this);
    }

    private void ChangePicture(PictureSettings settings)
    {
        ApplyPicture(settings);
        SavePicture();
        _pictureDialog?.Show(settings);
    }

    private void ApplyPicture(PictureSettings settings)
    {
        _displayPane.PictureSettings = settings;
        SharpPictureMenuItem.Icon = settings.Style == PictureStyle.Sharp ? "●" : null;
        ScanLinesPictureMenuItem.Icon = settings.Style == PictureStyle.ScanLines ? "●" : null;
        CrtPictureMenuItem.Icon = settings.Style == PictureStyle.Crt ? "●" : null;
        PalTvPictureMenuItem.Icon = settings.Style == PictureStyle.PalTv ? "●" : null;
        BlackAndWhiteTvPictureMenuItem.Icon = settings.Style == PictureStyle.BlackAndWhiteTv ? "●" : null;
    }

    private void SavePicture()
    {
        try
        {
            _windowPlacementSettings.SavePictureSettings(_displayPane.PictureSettings);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            UpdateDiagnosticsPanel($"Settings not saved: {ex.Message}");
        }
    }

    // --- Volume -------------------------------------------------------------------------------------

    private void OnMuteClick(object? sender, RoutedEventArgs e) => SwitchMute();

    private void OnLouderClick(object? sender, RoutedEventArgs e) => ChangeVolume(VolumeStep);

    private void OnQuieterClick(object? sender, RoutedEventArgs e) => ChangeVolume(-VolumeStep);

    private void SwitchMute()
    {
        _isMuted = !_isMuted;
        ApplyVolume();
        ShowVolume();
    }

    private void ChangeVolume(int change)
    {
        _isMuted = false;
        VolumeSlider.Value += change;
        ApplyVolume();
        ShowVolume();
    }

    private void ApplyVolume()
    {
        double volume = VolumeSlider.Value / VolumeSlider.Maximum;
        _audioQueue.Volume = _isMuted ? 0 : (float)(volume * volume); // the ear hears it more evenly
        SpeakerIcon.IsVisible = !_isMuted;
        MutedIcon.IsVisible = _isMuted;
        MuteMenuItem.Icon = _isMuted ? "●" : null;
    }

    private void ShowVolume() => ShowNotice(_isMuted ? "Sound off" : $"Volume {VolumeSlider.Value:0}%");

    // --- Pictures of the screen ---------------------------------------------------------------------

    private static string ScreenshotFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "YATE");

    private void OnScreenshotClick(object? sender, RoutedEventArgs e) => TakeScreenshot();

    private static string VideoFolder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.MyVideos) is { Length: > 0 } videos ? videos : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        "YATE");

    private async void OnVideoFolderClick(object? sender, RoutedEventArgs e) => await OpenFolderAsync(VideoFolder);

    private async void OnRecordVideoClick(object? sender, RoutedEventArgs e)
    {
        if (_video is null)
        {
            StartVideo();
        }
        else
        {
            await StopVideoAsync();
        }
    }

    private void StartVideo()
    {
        try
        {
            string time = DateTime.Now.ToString("yyyy-MM-dd HH-mm-ss", CultureInfo.InvariantCulture);
            string path = Path.Combine(VideoFolder, $"{SavedGameStore.ToFileName(_programName)} {time}");
            string file = path + ".mp4";
            for (int i = 2; File.Exists(file); i++)
            {
                file = $"{path} ({i}).mp4";
            }

            _video = VideoRecorder.Start(_session, file);
            RecordVideoMenuItem.Header = "Stop _Recording the Video";
            RecordVideoMenuItem.Icon = "●";
            ShowNotice($"Recording the video with {_video.EncoderName.Split(" (")[0]}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            ShowNotice($"No video: {ex.Message}");
        }
    }

    private async Task StopVideoAsync()
    {
        if (_video is not { } video)
        {
            return;
        }

        _video = null;
        RecordVideoMenuItem.Header = "_Record Video";
        RecordVideoMenuItem.Icon = null;
        ShowNotice("Writing the video...");
        try
        {
            await Task.Run(video.Stop);
            ShowNotice($"Video: {Path.GetFileName(video.Path)}, {video.Duration.TotalSeconds:0.0} s");
        }
        catch (IOException ex)
        {
            ShowNotice(ex.Message);
        }
        finally
        {
            video.Dispose();
        }
    }

    private async void OnScreenshotFolderClick(object? sender, RoutedEventArgs e) => await OpenFolderAsync(ScreenshotFolder);

    private void TakeScreenshot()
    {
        try
        {
            byte[] picture = GetPicture();
            Directory.CreateDirectory(ScreenshotFolder);
            string time = DateTime.Now.ToString("yyyy-MM-dd HH-mm-ss", CultureInfo.InvariantCulture);
            string path = Path.Combine(ScreenshotFolder, $"{SavedGameStore.ToFileName(_programName)} {time}");
            string file = path + ".png";
            for (int i = 2; File.Exists(file); i++)
            {
                file = $"{path} ({i}).png";
            }

            File.WriteAllBytes(file, picture);
            ShowNotice($"Screenshot: {Path.GetFileName(file)}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ShowNotice($"No screenshot: {ex.Message}");
        }
    }

    private byte[] GetPicture()
    {
        Screenshot screenshot;
        lock (_coreLock)
        {
            screenshot = Screenshot.Take(_tvcCore);
        }

        return screenshot.ToPngAsDisplayed();
    }

    // --- Saved games --------------------------------------------------------------------------------

    private void OnSaveGameClick(object? sender, RoutedEventArgs e) => SaveGame();

    private void OnLoadNewestGameClick(object? sender, RoutedEventArgs e) => LoadNewestGame();

    /// <summary>The machine waits until the save has a name.</summary>
    private async void SaveGame()
    {
        if (_isNamingGame || _isStartingFile || _isSetupOpen)
        {
            return;
        }

        _isNamingGame = true;
        bool wasRunning = PauseForUser();
        try
        {
            byte[] state = _session.SaveState();
            byte[] picture = GetPicture();
            string game = _programName;
            string? name = _savedGames.GetNextName(game);
            do
            {
                name = await new TextPromptDialog("Save Game", $"Name of this save of {game}:", name).ShowDialog<string?>(this);
            }
            while (name is not null && _savedGames.Contains(game, name) &&
                   !await new ConfirmationDialog("Save Game", $"{game} already has a save \"{name}\". Replace it?", "Replace").ShowDialog<bool>(this));

            if (name is not null)
            {
                ShowNotice($"Saved: {_savedGames.Save(game, name, state, picture).Name}");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            ShowNotice($"Game not saved: {ex.Message}");
        }
        finally
        {
            _isNamingGame = false;
            (FullScreenHost.Child ?? this).Focus(); // it went with the dialogs
            ResumeForUser(wasRunning);
        }
    }

    private void LoadNewestGame()
    {
        if (GetSaves(_programName).FirstOrDefault() is { } save)
        {
            LoadGame(save);
        }
        else
        {
            ShowNotice($"{_programName} has no saves yet");
        }
    }

    private void LoadGame(SavedGame save)
    {
        if (_isNamingGame || _isStartingFile || _isSetupOpen)
        {
            return;
        }

        if (LoadState(save.File))
        {
            _programName = save.Game;
            EnsureEmulationRunning();
            ShowNotice($"Loaded: {save.Name}");
        }
        else if (_statusMessage is { } message)
        {
            ShowNotice(message.Text);
        }
    }

    private void OnSavedGamesMenuOpened(object? sender, RoutedEventArgs e)
    {
        if (e.Source != SavedGamesMenuItem)
        {
            return;
        }

        SavedGamesMenuItem.Items.Clear();
        foreach (SavedGame save in GetSaves(_programName))
        {
            SavedGamesMenuItem.Items.Add(CreateItem(save));
        }

        if (SavedGamesMenuItem.Items.Count == 0)
        {
            SavedGamesMenuItem.Items.Add(new MenuItem { Header = CreateText($"None of {_programName} yet"), IsEnabled = false });
        }

        SavedGamesMenuItem.Items.Add(new Separator());
        string current = SavedGameStore.ToFileName(_programName);
        foreach (string game in ReadSavedGames(_savedGames.GetGames).Where(game => !game.Equals(current, StringComparison.OrdinalIgnoreCase)))
        {
            SavedGamesMenuItem.Items.Add(new MenuItem { Header = CreateText(game), ItemsSource = GetSaves(game).Select(CreateItem).ToArray() });
        }

        var folderItem = new MenuItem { Header = "Open the _Folder" };
        folderItem.Click += async (_, _) => await OpenFolderAsync(_savedGames.Folder);
        SavedGamesMenuItem.Items.Add(folderItem);

        MenuItem CreateItem(SavedGame save)
        {
            var item = new MenuItem { Header = CreateText($"{save.Name}    {save.Time:g}") };
            item.Click += (_, _) => LoadGame(save);
            item.PointerEntered += (_, _) => ShowPicture(item, save);

            return item;
        }

        static TextBlock CreateText(string text) => new() { Text = text }; // a text of its own keeps underscores
    }

    /// <summary>The picture is read only when someone looks at the save.</summary>
    private static void ShowPicture(Control item, SavedGame save)
    {
        if (save.PictureFile is null || ToolTip.GetTip(item) is not null)
        {
            return;
        }

        try
        {
            using FileStream file = File.OpenRead(save.PictureFile);
            ToolTip.SetPlacement(item, PlacementMode.Right);
            ToolTip.SetTip(item, new Image { Source = Bitmap.DecodeToWidth(file, 320), Width = 320 });
        }
        catch (Exception)
        {
            // A damaged picture does not matter.
        }
    }

    private IReadOnlyList<SavedGame> GetSaves(string game) => ReadSavedGames(() => _savedGames.GetSaves(game));

    private IReadOnlyList<T> ReadSavedGames<T>(Func<IReadOnlyList<T>> read)
    {
        try
        {
            return read();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            UpdateDiagnosticsPanel($"Saved games not readable: {ex.Message}");
            return [];
        }
    }

    private async Task OpenFolderAsync(string folder)
    {
        try
        {
            if (!await Launcher.LaunchDirectoryInfoAsync(Directory.CreateDirectory(folder)))
            {
                ShowNotice($"The folder is {folder}");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ShowNotice($"Folder not opened: {ex.Message}");
        }
    }
}
