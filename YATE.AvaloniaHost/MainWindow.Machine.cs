using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using YATE.AvaloniaHost.Debugging;
using YATE.Core.Emulation;
using YATE.Core.Emulation.Files;
using YATE.Core.Emulation.States;

namespace YATE.AvaloniaHost;

/// <summary>The part of the main window for saved states, rewinding and the tape.</summary>
public partial class MainWindow
{
    private const int RewindSeconds = 5;

    private static readonly FilePickerFileType StateFiles = new("Saved states (YATE, WinTVC)") { Patterns = ["*" + MachineStateFile.Extension, "*" + WinTvcSnapshot.Extension] };
    private static readonly FilePickerFileType TapeFiles = new("Tapes") { Patterns = ["*.cas", "*.CAS", "*.ttp", "*.TTP", "*.wav", "*.WAV"] };
    private static readonly FilePickerFileType SoundFiles = new("Sound files") { Patterns = ["*.wav"] };

    private async void OnSaveStateMenuItemClick(object? sender, RoutedEventArgs e)
    {
        try
        {
            byte[] state = _session.SaveState(); // the moment of the click, not that of the file name
            if (await PickFileToSaveAsync("Save State", StateFiles, "tvc" + MachineStateFile.Extension) is { } file)
            {
                await File.WriteAllBytesAsync(file, state);
                UpdateDiagnosticsPanel($"State saved: {Path.GetFileName(file)}");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            UpdateDiagnosticsPanel($"State not saved: {ex.Message}");
        }
    }

    private async void OnLoadStateMenuItemClick(object? sender, RoutedEventArgs e)
    {
        if (await PickFileToOpenAsync("Load State", StateFiles) is { } file && LoadState(file))
        {
            AddRecentFile(file);
        }
    }

    private bool LoadState(string file)
    {
        bool wasRunning = PauseForUser();
        try
        {
            if (Path.GetExtension(file).Equals(WinTvcSnapshot.Extension, StringComparison.OrdinalIgnoreCase))
            {
                _session.LoadWinTvcSnapshot(File.ReadAllBytes(file));
            }
            else
            {
                _session.LoadState(File.ReadAllBytes(file));
            }

            ShowMoment($"State loaded: {Path.GetFileName(file)}");

            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException)
        {
            UpdateDiagnosticsPanel($"State not loaded: {ex.Message}");

            return false;
        }
        finally
        {
            ResumeForUser(wasRunning);
        }
    }

    private void OnRewindMenuItemClick(object? sender, RoutedEventArgs e) => Rewind();

    private void Rewind()
    {
        bool wasRunning = PauseForUser();
        MachineHistory history = _session.History;
        if (history.IsEmpty)
        {
            UpdateDiagnosticsPanel(history.Obstacle ?? "There is nothing to go back to yet");
        }
        else
        {
            const ulong distance = RewindSeconds * (ulong)PortableTvcCore.CpuClock;
            ulong now = history.Position;
            _session.GoTo(now - history.Start > distance ? now - distance : history.Start);
            ShowMoment($"Went back {(double)(now - history.Position) / PortableTvcCore.CpuClock:0.0} seconds");
        }

        ResumeForUser(wasRunning);
    }

    /// <summary>The stopped machine is at another moment.</summary>
    private void ShowMoment(string status)
    {
        _audioQueue.Clear();
        ((IDebuggerHost)this).ShowStopped(status);
        _debugger.OnPaused();
    }

    // --- Tape ---------------------------------------------------------------------------------------

    private void OnTapeMenuOpened(object? sender, RoutedEventArgs e)
    {
        lock (_coreLock)
        {
            PortableTvcTape tape = _tvcCore.Tape;
            TapeStatusMenuItem.Header = tape.IsRecording ? "Recording"
                : tape.Signal is not { } signal ? "No tape"
                : $"{signal.Name}: {TimeSpan.FromSeconds((double)tape.Position / PortableTvcCore.CpuClock):m\\:ss} of {signal.Duration:m\\:ss}{(tape.IsPlaying ? ", PLAY" : string.Empty)}";
            TapePlayMenuItem.IsEnabled = TapeRewindMenuItem.IsEnabled = TapeEjectMenuItem.IsEnabled = tape.Signal is not null;
            TapeStopMenuItem.IsEnabled = tape.IsPlaying || tape.IsRecording;
            TapeSaveMenuItem.IsEnabled = tape.HasRecording;
        }

        ShowCassetteFolder();
    }

    private async void OnTapeInsertClick(object? sender, RoutedEventArgs e)
    {
        if (await PickFileToOpenAsync("Insert Tape", TapeFiles) is { } file)
        {
            await InsertTapeAsync(file);
        }
    }

    private async Task InsertTapeAsync(string file)
    {
        try
        {
            TapeSignal signal = await Task.Run(() => PortableTvcTapeFile.Load(file));
            UseTape(tape => tape.Insert(signal), $"Tape inserted: {signal.Name}. Type LOAD to read it");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            UpdateDiagnosticsPanel($"Tape not inserted: {ex.Message}");
        }
    }

    private void OnTapePlayClick(object? sender, RoutedEventArgs e) => UseTape(tape => tape.Play(), "Tape: PLAY");
    private void OnTapeStopClick(object? sender, RoutedEventArgs e) => UseTape(tape => tape.Stop(), "Tape stopped");
    private void OnTapeRewindClick(object? sender, RoutedEventArgs e) => UseTape(tape => tape.Rewind(), "Tape rewound");
    private void OnTapeEjectClick(object? sender, RoutedEventArgs e) => UseTape(tape => tape.Eject(), "Tape ejected");
    private void OnTapeRecordClick(object? sender, RoutedEventArgs e) => UseTape(tape => tape.Record(), "Recording on an empty tape. Use SAVE in the TVC");

    private async void OnTapeSaveClick(object? sender, RoutedEventArgs e)
    {
        if (await PickFileToSaveAsync("Save Recording", SoundFiles, "tape.wav") is not { } file)
        {
            return;
        }

        TapeSignal? recording;
        lock (_coreLock)
        {
            recording = _tvcCore.Tape.GetRecording(Path.GetFileNameWithoutExtension(file));
        }

        try
        {
            if (recording is not null)
            {
                await Task.Run(() => File.WriteAllBytes(file, PortableTvcTapeFile.ToWav(recording)));
                UpdateDiagnosticsPanel($"Recording saved: {Path.GetFileName(file)}");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            UpdateDiagnosticsPanel($"Recording not saved: {ex.Message}");
        }
    }

    private void UseTape(Action<PortableTvcTape> action, string status)
    {
        lock (_coreLock)
        {
            action(_tvcCore.Tape);
        }

        UpdateDiagnosticsPanel(status);
    }

    // --- Files --------------------------------------------------------------------------------------

    private async Task<string?> PickFileToOpenAsync(string title, FilePickerFileType type)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title,
            FileTypeFilter = [type, FilePickerFileTypes.All]
        });

        return files.FirstOrDefault()?.TryGetLocalPath();
    }

    private async Task<string?> PickFileToSaveAsync(string title, FilePickerFileType type, string suggestedName)
    {
        IStorageFile? file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = title,
            DefaultExtension = Path.GetExtension(suggestedName).TrimStart('.'),
            SuggestedFileName = suggestedName,
            FileTypeChoices = [type]
        });

        return file?.TryGetLocalPath();
    }
}
