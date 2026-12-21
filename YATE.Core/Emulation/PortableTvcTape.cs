#nullable enable

using YATE.Core.Emulation.States;

namespace YATE.Core.Emulation;

/// <summary>
/// A tape recorder at the TVC's cassette connector. The program switches its motor (port 05h, bits 6 and 7) and reads the
/// signal (port 59h, bit 5); every access to ports 50h to 57h turns the output signal over. The tape moves while its motor
/// is on and a key of the recorder is down.
/// </summary>
public sealed class PortableTvcTape : IPortableTvcState
{
    private const byte MotorBits = 0xc0;
    private const byte InputBit = 0x20;
    private const int FirstOutputPort = 0x50;
    private const int LastOutputPort = 0x57;

    private readonly Func<ulong> _getCpuTicks;
    private readonly List<uint> _recorded = new();
    private TapeSignal? _signal;
    private int _run;
    private ulong _runPosition;
    private ulong _position;
    private ulong _lastTicks;
    private bool _isMotorOn;
    private bool _isPlaying;

    // Going back in time leaves the later part of a recording in the list, so that one can also go forward again.
    private bool _isRecording;
    private ulong _recordingId;
    private int _recordedRuns;
    private uint _recordedLength;

    public PortableTvcTape(PortableTvcPorts ports, Func<ulong> getCpuTicks)
    {
        _getCpuTicks = getCpuTicks;
        ports.AddPortWriter(0x05, PortWrite05H);
        ports.AddPortReader(0x59, PortRead59H);
        for (ushort port = FirstOutputPort; port <= LastOutputPort; port++)
        {
            ports.AddPortWriter(port, (_, _) => TurnOutputOver());
            ports.AddPortReader(port, (ushort _, ref byte _) => TurnOutputOver());
        }
    }

    /// <summary>Counts the changes of the tape itself, after which the past cannot be repeated.</summary>
    internal int TapeChanges { get; private set; }

    /// <summary>Counts what the user did with the keys.</summary>
    internal int OutsideChanges { get; private set; }

    public TapeSignal? Signal => _signal;
    public bool IsPlaying => _isPlaying;
    public bool IsRecording => _isRecording;
    public bool IsMotorOn => _isMotorOn;
    public bool IsMoving => _isMotorOn && (_isPlaying || _isRecording);
    public bool HasRecording => _recordedRuns > 0;

    /// <summary>In T-states since the start of the tape.</summary>
    public ulong Position
    {
        get
        {
            Advance();

            return _position;
        }
    }

    /// <summary>Puts a tape in, at its start, and presses PLAY.</summary>
    public void Insert(TapeSignal signal)
    {
        Stop();
        _signal = signal;
        TapeChanges++;
        Rewind();
        Play();
    }

    public void Eject()
    {
        Stop();
        _signal = null;
        TapeChanges++;
        Rewind();
    }

    /// <summary>Presses PLAY. The tape moves when the program switches the motor on.</summary>
    public void Play()
    {
        Advance();
        OutsideChanges++;
        _isRecording = false;
        _isPlaying = _signal is not null && _run < _signal.RunCount;
    }

    public void Stop()
    {
        Advance();
        OutsideChanges++;
        _isPlaying = false;
        _isRecording = false;
    }

    public void Rewind()
    {
        Advance();
        OutsideChanges++;
        _run = 0;
        _runPosition = 0;
        _position = 0;
    }

    /// <summary>Presses RECORD on an empty tape.</summary>
    public void Record()
    {
        Eject();
        _recorded.Clear();
        _recordedRuns = 0;
        _recordedLength = 0;
        _recordingId = (ulong)Random.Shared.NextInt64();
        _isRecording = true;
    }

    /// <summary>What was recorded last, or null if nothing was.</summary>
    public TapeSignal? GetRecording(string name)
    {
        Advance();

        return _recordedRuns == 0 ? null : new TapeSignal(name, _recorded.Take(_recordedRuns).Append(_recordedLength));
    }

    internal void Reset()
    {
        _lastTicks = _getCpuTicks();
        _isMotorOn = false;
    }

    public void SyncState(StateArchive archive)
    {
        archive.Sync(ref _lastTicks);
        archive.Sync(ref _isMotorOn);
        ulong tape = _signal?.Fingerprint ?? 0;
        bool sameTape = archive.Sync(tape) == tape;
        bool isPlaying = archive.Sync(_isPlaying);
        int run = archive.Sync(_run);
        ulong runPosition = archive.Sync(_runPosition);
        ulong position = archive.Sync(_position);
        if (sameTape && (uint)run <= (uint)(_signal?.RunCount ?? 0))
        {
            // Another tape stays as it is, because a state does not contain the tape.
            (_isPlaying, _run, _runPosition, _position) = (isPlaying && _signal is not null, run, runPosition, position);
        }

        bool sameRecording = archive.Sync(_recordingId) == _recordingId;
        bool isRecording = archive.Sync(_isRecording);
        int recordedRuns = archive.Sync(_recordedRuns);
        uint recordedLength = archive.Sync(_recordedLength);
        if (sameRecording && (uint)recordedRuns <= (uint)_recorded.Count)
        {
            (_isRecording, _recordedRuns, _recordedLength) = (isRecording, recordedRuns, recordedLength);
        }
    }

    private void PortWrite05H(ushort address, byte data)
    {
        Advance();
        _isMotorOn = (data & MotorBits) != 0;
    }

    private void PortRead59H(ushort address, ref byte data)
    {
        if (_signal is null)
        {
            return;
        }

        Advance();
        if ((_run & 1) == 0)
        {
            data &= unchecked((byte)~InputBit);
        }
    }

    private void TurnOutputOver()
    {
        Advance();
        if (!_isRecording || !_isMotorOn)
        {
            return;
        }

        if (_recordedRuns < _recorded.Count && _recorded[_recordedRuns] != _recordedLength)
        {
            _recorded.RemoveRange(_recordedRuns, _recorded.Count - _recordedRuns);
        }

        if (_recordedRuns == _recorded.Count)
        {
            _recorded.Add(_recordedLength);
        }

        _recordedRuns++;
        _recordedLength = 0;
    }

    private void Advance()
    {
        ulong now = _getCpuTicks();
        ulong elapsed = now > _lastTicks ? now - _lastTicks : 0;
        _lastTicks = now;
        if (!_isMotorOn || elapsed == 0)
        {
            return;
        }

        if (_isRecording)
        {
            _recordedLength += (uint)elapsed;
        }

        if (!_isPlaying)
        {
            return;
        }

        _runPosition += elapsed;
        _position += elapsed;
        while (_run < _signal!.RunCount && _runPosition >= _signal[_run])
        {
            _runPosition -= _signal[_run];
            _run++;
        }

        if (_run == _signal.RunCount)
        {
            _position = _signal.Length;
            _runPosition = 0;
            _isPlaying = false;
        }
    }
}
