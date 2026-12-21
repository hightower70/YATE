using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Dock.Avalonia.Controls;
using Dock.Model.Core;
using Dock.Model.Mvvm.Controls;
using YATE.AvaloniaHost.Configuration;
using YATE.AvaloniaHost.Debugging;
using YATE.AvaloniaHost.Platform;
using YATE.AvaloniaHost.ViewModels;
using YATE.Core.Emulation.Debugging;

namespace YATE.AvaloniaHost;

/// <summary>The part of the main window that belongs to the debugger: its dock, menus and keys.</summary>
public partial class MainWindow : IDebuggerHost
{
    private readonly Dictionary<string, Tool> _debugTools = new(StringComparer.Ordinal);
    private readonly Dictionary<string, MenuItem> _debugToolMenuItems = new(StringComparer.Ordinal);
    private readonly DebuggerController _debugger;
    private readonly HashSet<Key> _keysDownInTvc = new();
    private ToolDock? _debugDock;

    /// <summary>All windows in the dock of the debugger.</summary>
    private IEnumerable<DebugPaneViewModel> DebugPanes => _debugger.Panes.Append(_languageModel);

    bool IDebuggerHost.IsRunning => _isRunning;

    void IDebuggerHost.Run(Action start, string status)
    {
        _videoDispatchPending = 0;
        _statusDispatchPending = 0;
        ShowRunState(isRunning: true);
        start();
        UpdateDiagnosticsPanel(status);
        _debugger.OnRunning();
    }

    void IDebuggerHost.Pause()
    {
        StopEmulation();
        ShowRunState(isRunning: false);
    }

    void IDebuggerHost.ShowStopped(string status)
    {
        ShowRunState(isRunning: false);
        lock (_coreLock)
        {
            _tvcCore.PublishDebugSnapshotsNow();
        }

        RenderVideoFrame();
        UpdateDiagnosticsPanel(status);
    }

    void IDebuggerHost.ShowPane(DebugPaneViewModel pane) => ActivateDockable(_debugTools[pane.Id]);

    void IDebuggerHost.ShowEditor() => ActivateDockable(_asmEditorTool);

    void IDebuggerHost.ShowDisplay()
    {
        if (_displayDocument is not null)
        {
            _dockFactory.SetActiveDockable(_displayDocument);
            Focus();
        }
    }

    private void ShowRunState(bool isRunning)
    {
        _isRunning = isRunning;
        RunIcon.IsVisible = !isRunning;
        PauseIcon.IsVisible = isRunning;
        ToolTip.SetTip(RunButton, isRunning ? "Pause (Shift+F5)" : "Start");
    }

    /// <summary>Called by the emulation thread.</summary>
    private void OnDebugStopped(DebugStop stop)
    {
        bool isByModel = _modelCalls > 0; // now, because its call may be over when the window comes to it
        Dispatcher.UIThread.Post(() =>
        {
            if (!_session.IsRunning) // it may have been started again in the meantime
            {
                // A text that the user is changing stays in the editor, and the end of a timed run is no place to look at.
                bool disturbs = isByModel && _ideController.EditorViewModel.IsModified;
                if (_stateBeforeFullScreen is not null && stop.Reason != DebugStopReason.LimitReached)
                {
                    SwitchFullScreen(); // to the windows of the debugger
                }

                _debugger.OnStopped(stop, showCode: stop.Reason != DebugStopReason.LimitReached && !disturbs);
            }
        });
    }

    // --- Docking ------------------------------------------------------------------------------------

    /// <summary>The windows of the debugger share a dock below the documents.</summary>
    private void CreateDebugDock(DebuggerSettings settings)
    {
        IList<IDockable> tools = _dockFactory.CreateList<IDockable>();
        foreach (DebugPaneViewModel pane in DebugPanes)
        {
            var tool = new Tool
            {
                Id = pane.Id,
                Title = pane.Title,
                Context = new DockPaneContent(pane),
                CanClose = true,
                CanFloat = true,
                CanPin = true,
                CanDrag = true,
                CanDrop = true,
                DockCapabilityOverrides = CreateCapabilityOverrides(true, true, true, true, true)
            };
            _debugTools.Add(pane.Id, tool);
            tools.Add(tool);

            var menuItem = new MenuItem { Header = pane.Title };
            menuItem.Click += (_, _) => ToggleDockable(tool);
            _debugToolMenuItems.Add(pane.Id, menuItem);
            DebuggerWindowsMenuItem.Items.Add(menuItem);
        }

        _debugDock = new ToolDock
        {
            Id = "DebugTools",
            Title = "Debugger",
            Alignment = Alignment.Bottom,
            VisibleDockables = tools,
            ActiveDockable = tools[0],
            DefaultDockable = tools[0],
            CanDrag = true,
            CanDrop = true,
            DockCapabilityOverrides = CreateCapabilityOverrides(true, true, true, true, true),
            DockCapabilityPolicy = CreateCapabilityPolicy(true, true, true, true, true),
            Proportion = GetDebugDockProportion(settings)
        };
    }

    private static double GetDebugDockProportion(DebuggerSettings settings)
    {
        // While all its windows are hidden, the documents have the whole height, a share of 1. When a window is shown,
        // both shares are scaled to make 1 together.
        double share = Math.Clamp(settings.Proportion, 0.05, 0.95);

        return settings.Panes.Values.Any(pane => pane.IsVisible) ? share : share / (1 - share);
    }

    private void HideClosedDebugTools(DebuggerSettings settings)
    {
        foreach ((string id, Tool tool) in _debugTools)
        {
            if (!settings.Panes.GetValueOrDefault(id).IsVisible)
            {
                _dockFactory.HideDockable(tool);
            }
        }
    }

    /// <summary>Call this when the cards are in their slots, because a window can show a page of a card.</summary>
    private void RestoreDebugPanes()
    {
        DebuggerSettings settings = _windowPlacementSettings.LoadDebuggerSettings();
        foreach (DebugPaneViewModel pane in _debugger.Panes)
        {
            if (settings.Panes.GetValueOrDefault(pane.Id).State is { } state)
            {
                pane.State = state;
            }
        }
    }

    private void SaveDebugPanes()
    {
        _windowPlacementSettings.SaveDebuggerSettings(new DebuggerSettings(
            _debugDock is { Proportion: > 0 and < 1 } dock && _debugTools.Values.Any(IsDockableVisible)
                ? dock.Proportion
                : _windowPlacementSettings.LoadDebuggerSettings().Proportion,
            DebugPanes.ToDictionary(
                pane => pane.Id,
                pane => new DebugPaneSettings(IsDockableVisible(_debugTools[pane.Id]), pane.State))));
    }

    private void UpdateDebugMenuState()
    {
        foreach ((string id, MenuItem menuItem) in _debugToolMenuItems)
        {
            menuItem.Icon = IsDockableVisible(_debugTools[id]) ? "●" : null;
        }
    }

    // --- Commands -----------------------------------------------------------------------------------

    private void OnDebugContinueClick(object? sender, RoutedEventArgs e) => _ = _debugger.ContinueAsync();
    private void OnDebugBuildAndRunClick(object? sender, RoutedEventArgs e) => _ = _debugger.BuildAndRunAsync();
    private void OnDebugPauseClick(object? sender, RoutedEventArgs e) => PauseByUser();
    private void OnStepClick(object? sender, RoutedEventArgs e) => _debugger.Step(StepKind.Into, IsCodeViewFocused(this));
    private void OnStepOverClick(object? sender, RoutedEventArgs e) => _debugger.Step(StepKind.Over, IsCodeViewFocused(this));
    private void OnStepOutClick(object? sender, RoutedEventArgs e) => _debugger.Step(StepKind.Out, IsCodeViewFocused(this));

    private void OnStepBackClick(object? sender, RoutedEventArgs e) => _debugger.StepBack(over: false, IsCodeViewFocused(this));
    private void OnStepBackOverClick(object? sender, RoutedEventArgs e) => _debugger.StepBack(over: true, IsCodeViewFocused(this));
    private void OnRunBackClick(object? sender, RoutedEventArgs e) => _debugger.RunBack();

    private void OnRunClick(object? sender, RoutedEventArgs e)
    {
        if (_isRunning)
        {
            PauseByUser();
        }
        else
        {
            ((IDebuggerHost)this).Run(_session.Start, "Running");
        }
    }

    private void PauseByUser()
    {
        if (_isRunning)
        {
            StopEmulation();
            ((IDebuggerHost)this).ShowStopped("Stopped");
            _debugger.OnPaused();
        }
    }

    /// <summary>Handles the keys for commands, in the main window and in floating ones.</summary>
    private void HandleDebugKey(TopLevel window, KeyEventArgs e)
    {
        if (e is { Key: Key.Enter, KeyModifiers: KeyModifiers.Alt }) // not for the TVC, which knows both keys
        {
            SwitchFullScreen();
            e.Handled = true;
            return;
        }

        Action? command = (e.Key, e.KeyModifiers) switch
        {
            (Key.F5, KeyModifiers.None) => () => _ = _debugger.ContinueAsync(),
            (Key.F5, KeyModifiers.Control) => () => _ = _debugger.BuildAndRunAsync(),
            (Key.F5, KeyModifiers.Shift) => PauseByUser,
            (Key.F5, KeyModifiers.Control | KeyModifiers.Shift) => _debugger.RunBack,
            (Key.F6, KeyModifiers.None) => SaveGame,
            (Key.F6, KeyModifiers.Shift) => LoadNewestGame,
            (Key.F7, KeyModifiers.None) => () => ChangeVolume(-VolumeStep),
            (Key.F8, KeyModifiers.None) => () => ChangeVolume(VolumeStep),
            (Key.F8, KeyModifiers.Shift) => SwitchMute,
            (Key.F9, KeyModifiers.Control) => Rewind,
            (Key.F10, KeyModifiers.Control | KeyModifiers.Shift) => () => _debugger.StepBack(over: true, IsCodeViewFocused(window)),
            (Key.F11, KeyModifiers.Control) => () => _debugger.StepBack(over: false, IsCodeViewFocused(window)),
            (Key.F10, KeyModifiers.None) => () => _debugger.Step(StepKind.Over, IsCodeViewFocused(window)),
            (Key.F11, KeyModifiers.None) => () => _debugger.Step(StepKind.Into, IsCodeViewFocused(window)),
            (Key.F11, KeyModifiers.Shift) => () => _debugger.Step(StepKind.Out, IsCodeViewFocused(window)),
            (Key.F12, KeyModifiers.None) => TakeScreenshot,
            _ => null
        };
        if (command is null || (ReferenceEquals(window, this) && IsKeyOfTvc(e)))
        {
            return;
        }

        command();
        e.Handled = true;
    }

    /// <summary>The user's key map can give a function key to the TVC.</summary>
    private bool IsKeyOfTvc(KeyEventArgs e)
    {
        lock (_coreLock)
        {
            return IsDisplayDocumentActive() && !IsKeyboardFocusInEditableControl() &&
                   _tvcCore.Keyboard.IsMapped(AvaloniaHostKeyMapper.ToHostKey(e.Key), AvaloniaHostKeyMapper.ToHostKeyModifiers(e.KeyModifiers));
        }
    }

    /// <summary>Whoever works in the disassembly or a listing steps by instruction, not by source line.</summary>
    private static bool IsCodeViewFocused(TopLevel window) =>
        (window.FocusManager?.GetFocusedElement() as Visual)?.FindAncestorOfType<CodeView>(includeSelf: true) is not null;
}
