using YATE.AvaloniaHost.Tape;
using YATE.Core.Emulation;

namespace YATE.AvaloniaHost;

/// <summary>The part of the main window that lends the tape deck to the tape container.</summary>
public partial class MainWindow : ITapeFilesHost
{
    private TapeFilesPaneViewModel? _tapeFilesPane;

    private TapeFilesPaneViewModel TapeFilesPane
    {
        get
        {
            if (_tapeFilesPane is null)
            {
                _tapeFilesPane = new TapeFilesPaneViewModel(_debugger, this);
                Closed += (_, _) => _tapeFilesPane.StopRecording(); // the audio input
            }

            return _tapeFilesPane;
        }
    }

    void ITapeFilesHost.InsertTape(TapeSignal signal) =>
        UseTape(tape => tape.Insert(signal), $"Tape inserted: {signal.Name}. Type LOAD to read it");

    TapeSignal? ITapeFilesHost.GetRecording()
    {
        lock (_coreLock)
        {
            return _tvcCore.Tape.GetRecording("Recording");
        }
    }
}
