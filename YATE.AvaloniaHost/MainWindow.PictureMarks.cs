using System;
using System.Collections.Generic;
using Avalonia.Interactivity;
using Avalonia.Threading;
using YATE.Core.Emulation.Debugging;

namespace YATE.AvaloniaHost;

/// <summary>Port accesses and interrupts marked on the picture where the beam was.</summary>
public partial class MainWindow
{
    private DispatcherTimer? _pictureMarksTimer;
    private bool _pictureMarksLogPorts; // the marks switched the port log on, so they switch it off

    private void OnPictureMarksClick(object? sender, RoutedEventArgs e)
    {
        TvcDebugger debugger = _session.Debugger;
        if (_pictureMarksTimer is null)
        {
            lock (_session.SyncRoot)
            {
                _pictureMarksLogPorts = !debugger.IsLoggingPorts;
                debugger.IsLoggingPorts = true;
            }

            _pictureMarksTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
            _pictureMarksTimer.Tick += (_, _) => UpdatePictureMarks();
            _pictureMarksTimer.Start();
            UpdatePictureMarks();
        }
        else
        {
            _pictureMarksTimer.Stop();
            _pictureMarksTimer = null;
            lock (_session.SyncRoot)
            {
                if (_pictureMarksLogPorts)
                {
                    debugger.IsLoggingPorts = false;
                }
            }

            _displayPane.PictureMarks = null;
        }

        PictureMarksMenuItem.Icon = _pictureMarksTimer is null ? null : "●";
    }

    private void UpdatePictureMarks()
    {
        IReadOnlyList<PictureMark> marks;
        lock (_session.SyncRoot)
        {
            marks = PictureMarks.Collect(_session.Core, _session.Debugger, out _);
        }

        _displayPane.PictureMarks = marks;
    }
}
