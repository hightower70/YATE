using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using YATE.AvaloniaHost.Configuration;
using YATE.Core.Emulation;
using YATE.Core.Emulation.Files;
using YATE.Core.Emulation.States;
using YATE.Core.Platform;

namespace YATE.AvaloniaHost;

/// <summary>The part of the main window that starts dropped and recent files and gives LOAD and SAVE a folder.</summary>
public partial class MainWindow
{
    private const int MaxRecentFiles = 10;

    private LoadingSettings _loadingSettings = LoadingSettings.Default;
    private bool _isStartingFile;

    private void InitializeLoading()
    {
        _loadingSettings = _windowPlacementSettings.LoadLoadingSettings();
        _session.FastLoadingEnabled = _loadingSettings.FullSpeed;
        _tvcCore.Cassette.Folder = Directory.Exists(_loadingSettings.CassetteFolder) ? _loadingSettings.CassetteFolder : null;
        _tvcCore.Cassette.Message += message => Dispatcher.UIThread.Post(() => UpdateDiagnosticsPanel(message));
        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DragOverEvent, OnFileDragOver);
        AddHandler(DragDrop.DropEvent, OnFileDrop);
    }

    private void SaveLoadingSettings(LoadingSettings settings)
    {
        _loadingSettings = settings;
        try
        {
            _windowPlacementSettings.SaveLoadingSettings(settings);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            UpdateDiagnosticsPanel($"Settings not saved: {ex.Message}");
        }
    }

    // --- Drag and drop ------------------------------------------------------------------------------

    private void OnFileDragOver(object? sender, DragEventArgs e)
    {
        e.DragEffects = !_isSetupOpen && e.DataTransfer.Contains(DataFormat.File) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private async void OnFileDrop(object? sender, DragEventArgs e)
    {
        e.Handled = true;
        if (!_isSetupOpen && e.DataTransfer.TryGetFiles()?.FirstOrDefault()?.TryGetLocalPath() is { } file)
        {
            await StartFileAsync(file);
        }
    }

    // --- Recent files -------------------------------------------------------------------------------

    private void OnRecentMenuOpened(object? sender, RoutedEventArgs e)
    {
        if (e.Source != RecentMenuItem)
        {
            return;
        }

        RecentMenuItem.Items.Clear();
        foreach (string file in _loadingSettings.RecentFiles)
        {
            var item = new MenuItem { Header = new TextBlock { Text = Path.GetFileName(file) } }; // a text of its own keeps underscores
            ToolTip.SetTip(item, file);
            item.Click += async (_, _) => await StartFileAsync(file);
            RecentMenuItem.Items.Add(item);
        }

        if (RecentMenuItem.Items.Count == 0)
        {
            RecentMenuItem.Items.Add(new MenuItem { Header = "None yet", IsEnabled = false });
        }
    }

    /// <summary>For every program that is now in the machine.</summary>
    private void AddRecentFile(string file)
    {
        file = Path.GetFullPath(file);
        _programName = _savedGames.FindGame(file) ?? Path.GetFileNameWithoutExtension(file);
        IEnumerable<string> others = _loadingSettings.RecentFiles.Where(other => !other.Equals(file, StringComparison.OrdinalIgnoreCase));
        SaveLoadingSettings(_loadingSettings with { RecentFiles = others.Prepend(file).Take(MaxRecentFiles).ToArray() });
    }

    // --- Starting -----------------------------------------------------------------------------------

    /// <summary>Starts a program, a cartridge or a tape on a TVC that is switched off and on, or continues a saved state.</summary>
    private async Task StartFileAsync(string file)
    {
        if (_isStartingFile)
        {
            return;
        }

        _isStartingFile = true;
        bool wasRunning = false;
        string name = Path.GetFileName(file);
        try
        {
            switch (Path.GetExtension(file).ToLowerInvariant())
            {
                case MachineStateFile.Extension or WinTvcSnapshot.Extension:
                    if (!LoadState(file))
                    {
                        return;
                    }

                    break;

                case ".cas" or ".zip" or ".dsk" or ".img" or ".bas" or ".txt":
                    PortableProgramStorage program = await Task.Run(() => ReadProgram(file));
                    wasRunning = PauseForUser();
                    await PowerOnToBasicAsync();
                    lock (_coreLock)
                    {
                        _tvcCore.Memory.LoadProgram(program);
                        _tvcCore.Cassette.ProgramFile = file;
                        _session.TypeKeys(HostKey.R, HostKey.U, HostKey.N, HostKey.Return);
                    }

                    break;

                case ".wav" or ".ttp":
                    TapeSignal signal = await Task.Run(() => PortableTvcTapeFile.Load(file));
                    wasRunning = PauseForUser();
                    await PowerOnToBasicAsync();
                    lock (_coreLock)
                    {
                        _tvcCore.Tape.Insert(signal);
                        _session.LoadTapeAndRun();
                    }

                    break;

                case ".crt" or ".rom" or ".bin":
                    byte[] cartridge = await File.ReadAllBytesAsync(file);
                    wasRunning = PauseForUser();
                    InsertCartridge(cartridge);
                    break;

                default:
                    UpdateDiagnosticsPanel($"{name} is not a file for the TVC");
                    return;
            }

            AddRecentFile(file);
            EnsureEmulationRunning();
            UpdateDiagnosticsPanel($"Started: {name}");
            Activate();
        }
        catch (Exception ex)
        {
            ResumeForUser(wasRunning);
            UpdateDiagnosticsPanel($"{name} not started: {ex.Message}");
        }
        finally
        {
            _isStartingFile = false;
        }
    }

    private static PortableProgramStorage ReadProgram(string file) => Path.GetExtension(file).ToLowerInvariant() is ".bas" or ".txt"
        ? PortableTvcBasicProgram.Tokenize(File.ReadAllText(file, Encoding.UTF8))
        : PortableTvcProgramFileLoader.Load(file);

    /// <summary>Whatever ran before is gone, also a cartridge and a tape. The session must be stopped.</summary>
    private async Task PowerOnToBasicAsync()
    {
        lock (_coreLock)
        {
            if (_hasCartridgeFile)
            {
                _tvcCore.Memory.ClearCartridge();
                _hasCartridgeFile = false;
            }

            _tvcCore.Tape.Eject();
            bool fastBoot = _session.FastBootEnabled;
            _session.FastBootEnabled = true;
            _session.ColdReset();
            _session.FastBootEnabled = fastBoot;
            _debugger.OnColdReset();
        }

        _audioQueue.Clear();
        await Task.Run(() => _session.CompleteFastBoot());
        lock (_coreLock)
        {
            if (_tvcCore.Memory.GetBasicProgramPointers().Lomem < 0x100)
            {
                throw new InvalidOperationException("BASIC is not running. Remove the cartridge or card that starts instead of it.");
            }

            _session.Debugger.ClearProfile(); // it measures the program, not the start of the TVC
        }
    }

    private void InsertCartridge(byte[] content)
    {
        lock (_coreLock)
        {
            _tvcCore.Memory.LoadCartridge(content);
            _hasCartridgeFile = true;
            _session.ColdReset();
            _debugger.OnColdReset();
        }

        _audioQueue.Clear();
        RenderVideoFrame();
    }

    // --- The cassette folder ------------------------------------------------------------------------

    private void ShowCassetteFolder()
    {
        string? folder = _tvcCore.Cassette.Folder;
        CassetteFolderMenuItem.Header = folder is null ? "Use a _Folder for LOAD and SAVE..." : "Change the _Folder for LOAD and SAVE...";
        ToolTip.SetTip(CassetteFolderMenuItem, folder);
        CassetteFolderOffMenuItem.IsEnabled = folder is not null;
        FastLoadingMenuItem.Icon = _loadingSettings.FullSpeed ? "●" : null;
    }

    private async void OnCassetteFolderClick(object? sender, RoutedEventArgs e)
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Folder for LOAD and SAVE" });
        if (folders.FirstOrDefault()?.TryGetLocalPath() is { } folder)
        {
            UseCassetteFolder(folder);
        }
    }

    private void OnCassetteFolderOffClick(object? sender, RoutedEventArgs e) => UseCassetteFolder(null);

    private void UseCassetteFolder(string? folder)
    {
        bool hasTape;
        lock (_coreLock)
        {
            _tvcCore.Cassette.Folder = folder;
            hasTape = _tvcCore.Tape.Signal is not null || _tvcCore.Tape.IsRecording;
        }

        SaveLoadingSettings(_loadingSettings with { CassetteFolder = folder ?? string.Empty });
        UpdateDiagnosticsPanel(folder is null ? "LOAD and SAVE use the tape again"
            : hasTape ? $"LOAD and SAVE will use {folder} when the tape is ejected"
            : $"LOAD and SAVE use {folder}");
    }

    private void OnFastLoadingClick(object? sender, RoutedEventArgs e)
    {
        bool fullSpeed = !_loadingSettings.FullSpeed;
        lock (_coreLock)
        {
            _session.FastLoadingEnabled = fullSpeed;
        }

        SaveLoadingSettings(_loadingSettings with { FullSpeed = fullSpeed });
        UpdateDiagnosticsPanel(fullSpeed ? "Tapes and disks load at full speed" : "Tapes and disks load at the speed of the TVC");
    }
}
