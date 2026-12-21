using System;
using System.IO;
using System.Threading.Tasks;
using Avalonia.Interactivity;
using Avalonia.Threading;
using YATE.Automation;
using YATE.AvaloniaHost.Debugging;
using YATE.AvaloniaHost.LanguageModel;

namespace YATE.AvaloniaHost;

/// <summary>The part of the main window that shares its machine with a language model.</summary>
public partial class MainWindow : IMachineHost
{
    private readonly LanguageModelPaneViewModel _languageModel;
    private volatile int _modelCalls;
    private bool _isSetupOpen;

    /// <summary>The machine runs for the user, not only for a call of a language model.</summary>
    private bool IsRunningForUser => _isRunning && !_session.IsLiveRun;

    string IMachineHost.Description
    {
        get
        {
            lock (_coreLock)
            {
                return $"{_tvcCore.Memory.CreateStatusSnapshot().HardwareVersion}, with the ROM and the cards the user has chosen";
            }
        }
    }

    Task<T> IMachineHost.InvokeAsync<T>(Func<Task<T>> action) => Dispatcher.UIThread.InvokeAsync(async () =>
    {
        if (_isSetupOpen)
        {
            throw new InvalidOperationException("The user is changing the setup of the TVC. Try again later.");
        }

        _modelCalls++;
        try
        {
            return await action();
        }
        finally
        {
            _modelCalls--;
            ShowChangedRunState();
        }
    });

    void IMachineHost.OnMachineChanged(bool hasMoved) => OnMachineChanged(hasMoved, "Used by the language model");

    private void OnMachineChanged(bool hasMoved, string stoppedText)
    {
        if (hasMoved && !_session.IsRunning)
        {
            ((IDebuggerHost)this).ShowStopped(stoppedText);
            _debugger.OnPaused();
        }
        else
        {
            ShowChangedRunState();
            _debugger.RefreshPanes();
        }
    }

    void IMachineHost.CheckCanWrite(string file)
    {
        if (IsOpenInEditor(file) && _ideController.EditorViewModel.IsModified)
        {
            throw new InvalidOperationException(
                $"{Path.GetFileName(file)} is open in the emulator's editor, with unsaved changes of the user. Ask the user to save it, then read it again.");
        }
    }

    void IMachineHost.OnFileWritten(string file)
    {
        if (IsOpenInEditor(file))
        {
            _ = _ideController.EditorViewModel.LoadFileAsync(file);
        }
    }

    void IMachineHost.RestoreJoysticks()
    {
        lock (_coreLock)
        {
            ConfigureJoysticks();
        }
    }

    private bool IsOpenInEditor(string file) =>
        _ideController.EditorViewModel.CurrentFile is { } open &&
        string.Equals(Path.GetFullPath(open), Path.GetFullPath(file), StringComparison.OrdinalIgnoreCase);

    /// <summary>Something else than the window may have started or stopped the machine.</summary>
    private void ShowChangedRunState()
    {
        if (_session.IsRunning == _isRunning)
        {
            return;
        }

        if (_isRunning)
        {
            ((IDebuggerHost)this).ShowStopped("Stopped");
            _debugger.OnPaused();
        }
        else
        {
            ((IDebuggerHost)this).Run(() => { }, "Running");
        }
    }

    private void ConnectLanguageModel()
    {
        _languageModel.PropertyChanged += (_, _) => UpdateModelButton();
        UpdateModelButton();
        _languageModel.Restore();
    }

    private void UpdateModelButton()
    {
        PauseModelButton.IsVisible = _languageModel.IsOn;
        PauseModelButton.Content = _languageModel.PauseText;
    }

    private void OnPauseModelClick(object? sender, RoutedEventArgs e) => _languageModel.TogglePause();
}
