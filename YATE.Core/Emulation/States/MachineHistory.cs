#nullable enable

using YATE.Emulator.Z80CPU;

namespace YATE.Core.Emulation.States;

/// <summary>
/// The recent past of a machine. It holds a snapshot for every half second, every row of keys the program has read since
/// and what the host answered to the cards, which is all the input a running machine gets. Any moment in between is reached
/// by loading a snapshot and running it again, silently, up to that moment. The future of a moment stays reachable until
/// the machine runs on.
/// </summary>
public sealed class MachineHistory
{
    public const int DefaultSeconds = 60;

    private const int SnapshotFrames = PortableTvcCore.FramesPerSecond / 2;

    // With a lot of memory in use, or files read all the time, the history gets shorter instead of larger than this.
    private const long MaxLength = 256 * 1024 * 1024;

    private readonly record struct Input(ulong TState, byte Row, byte Value);

    /// <summary>An answer that was not the usual one, to a call counted from the start of the segment.</summary>
    private readonly record struct Answer(int Call, byte[] Value);

    /// <summary>What the CPU and the counters show. A difference tells that somebody else changed the machine.</summary>
    internal readonly record struct Fingerprint(
        ulong TStates, ulong Instructions, int OutsideChanges, (ushort, ushort, ushort, ushort) Main, (ushort, ushort, ushort, ushort) Shadow,
        (ushort, ushort, ushort, ushort, ushort) Pointers, (byte, byte, bool, Z80.IMMode) Interrupts);

    internal sealed record Mark(byte[] State, byte[] Rows, int Segment, int HostCalls, Fingerprint LastSeen);

    /// <summary>A stretch of time in which nothing but the keys and the answers of the host came from outside.</summary>
    private sealed class Segment(StateSnapshot state, byte[] rows, ulong startClock, ulong startTState, ulong startInstruction)
    {
        public StateSnapshot State { get; } = state;
        public byte[] Rows { get; } = rows;
        public List<Input> Inputs { get; } = new();
        public List<Answer> Answers { get; } = new();
        public long Length { get; set; } = state.OwnLength;

        /// <summary>T-states since the start of the history. Unlike the machine's own count, a reset does not set it back.</summary>
        public ulong StartClock { get; } = startClock;
        public ulong StartTState { get; } = startTState;
        public ulong StartInstruction { get; } = startInstruction;
        public ulong EndTState { get; set; } = startTState;
        public ulong EndInstruction { get; set; } = startInstruction;
        public ulong EndClock => StartClock + EndTState - StartTState;
        public bool IsEmpty => EndInstruction == StartInstruction;
    }

    private readonly PortableTvcCore _core;
    private readonly List<Segment> _segments = new();
    private readonly byte[] _rows = new byte[PortableTvcKeyboard.KeyboardRowCount];
    private int _current = -1;
    private int _nextInput;
    private int _nextAnswer;
    private int _hostCalls;
    private bool _isRecording;
    private bool _isReplaying;
    private Fingerprint _lastSeen;
    private (int, int, int, bool, bool) _configuration;
    private bool _isEnabled;

    public MachineHistory(PortableTvcCore core)
    {
        _core = core;
    }

    /// <summary>How much time to keep.</summary>
    public int Seconds { get; set; } = DefaultSeconds;

    public bool IsEnabled
    {
        get => _isEnabled;
        set
        {
            _isEnabled = value;
            _core.Keyboard.RowFilter = value ? FilterRow : null;
            _core.HostInput.History = value ? this : null;
            Clear();
        }
    }

    /// <summary>Why nothing is being recorded although it is enabled, or null.</summary>
    public string? Obstacle => _core.Expansions.FindWithoutState() is { } expansion
        ? $"The state of the '{expansion.DisplayName}' cannot be saved yet, so the machine cannot go back while this card is in use."
        : null;

    internal bool IsReplaying => _isReplaying;

    public bool IsEmpty => _segments.Count == 0;

    /// <summary>Where the machine is, in T-states of its own time.</summary>
    public ulong Position => _current < 0 ? 0 : _segments[_current].StartClock + _lastSeen.TStates - _segments[_current].StartTState;
    public ulong Start => _segments.Count == 0 ? 0 : _segments[0].StartClock;
    public ulong End => _segments.Count == 0 ? 0 : _segments[^1].EndClock;

    public void Clear()
    {
        _segments.Clear();
        _current = -1;
        _isRecording = false;
    }

    private ulong CurrentTStates => _core.Cpu.TotalTState;
    private ulong CurrentInstruction => _core.Diagnostics.TotalInstructions;

    /// <summary>Call it before the machine moves on in any way but <see cref="Replay"/>.</summary>
    internal void BeforeRun()
    {
        if (!_isEnabled)
        {
            return;
        }

        (int, int, int, bool, bool) configuration =
            (_core.Memory.ConfigurationChanges, _core.Expansions.ConfigurationChanges, _core.Tape.TapeChanges, _core.ClockStretchingEnabled, _core.ColourSwitch);
        if (configuration != _configuration)
        {
            _configuration = configuration;
            Clear();
        }

        if (_core.Expansions.FindWithoutState() is not null)
        {
            Clear();
            return;
        }

        if (_current >= 0)
        {
            ForgetFuture();
        }

        if (_current < 0 || TakeFingerprint() != _lastSeen || _core.IsFrameBoundary && IsSnapshotDue())
        {
            BeginSegment();
        }

        _isRecording = true;
    }

    /// <summary>Call it after the machine has moved on.</summary>
    internal void AfterRun()
    {
        if (_current >= 0)
        {
            _segments[_current].EndTState = CurrentTStates;
            _segments[_current].EndInstruction = CurrentInstruction;
            _lastSeen = TakeFingerprint();
        }

        _isRecording = false;
    }

    /// <summary>The answer the host gave to this call, or null for the usual one.</summary>
    internal byte[]? NextAnswer()
    {
        List<Answer> answers = _segments[_current].Answers;
        int call = _hostCalls++;

        return _nextAnswer < answers.Count && answers[_nextAnswer].Call == call ? answers[_nextAnswer++].Value : null;
    }

    /// <param name="answer">Null for the usual one.</param>
    internal void RecordAnswer(byte[]? answer)
    {
        if (!_isRecording)
        {
            return; // for a reset or the user interface, after which a new segment starts if it matters
        }

        if (answer is not null)
        {
            _segments[_current].Answers.Add(new Answer(_hostCalls, answer));
            _segments[_current].Length += answer.Length;
        }

        _hostCalls++;
    }

    /// <summary>Finds the place of the instruction before the present moment, or returns false at the start of the history.</summary>
    internal bool TryFindPreviousInstruction(out HistoryPlace place)
    {
        place = default;
        if (_current < 0)
        {
            return false;
        }

        // If somebody has changed the machine since, this is the moment before that change.
        ulong instruction = _lastSeen.Instructions;
        for (int i = _current; i >= 0; i--)
        {
            Segment segment = _segments[i];
            if (instruction > segment.StartInstruction)
            {
                place = new HistoryPlace(i, instruction - 1);
                return true;
            }

            instruction = i > 0 ? _segments[i - 1].EndInstruction : 0;
        }

        return false;
    }

    /// <summary>The present state, for <see cref="ReturnTo"/> when going back fails or is given up.</summary>
    internal Mark CreateMark() => new(MachineStateFile.SaveValues(_core), [.. _rows], _current, _hostCalls, _lastSeen);

    internal void ReturnTo(Mark mark)
    {
        MachineStateFile.LoadValues(_core, mark.State);
        mark.Rows.CopyTo(_rows, 0);
        (_current, _hostCalls, _lastSeen) = (mark.Segment, mark.HostCalls, mark.LastSeen);
    }

    /// <summary>
    /// The first instruction boundary at or after a moment, limited to what the history holds. Where somebody changed the
    /// machine, it is the moment before the change.
    /// </summary>
    internal HistoryPlace Find(ulong clock)
    {
        clock = Math.Clamp(clock, Start, End);
        int index = _segments.FindIndex(segment => segment.EndClock >= clock);

        return new HistoryPlace(index, ulong.MaxValue, _segments[index].StartTState + clock - _segments[index].StartClock);
    }

    internal HistoryPlace StartOf(int segment) => new(segment, _segments[segment].StartInstruction);

    /// <summary>
    /// Takes the machine back to the start of the place's segment and runs it to that place.
    /// </summary>
    /// <param name="execute">Executes one instruction.</param>
    internal void Replay(HistoryPlace place, Action execute, CancellationToken cancellationToken = default)
    {
        Segment segment = _segments[place.Segment];
        bool rendering = _core.Video.RenderingEnabled;
        _isReplaying = true;
        _core.Printer.IsMuted = true;
        try
        {
            MachineStateFile.LoadValues(_core, segment.State.ToArray());
            _core.Video.RenderingEnabled = false;
            segment.Rows.CopyTo(_rows, 0);
            _nextInput = 0;
            _nextAnswer = 0;
            _hostCalls = 0;
            _current = place.Segment;
            ulong lastInstruction = Math.Min(place.Instruction, segment.EndInstruction);
            while (CurrentInstruction < lastInstruction && CurrentTStates < place.TState)
            {
                cancellationToken.ThrowIfCancellationRequested();
                execute();
            }

            _lastSeen = TakeFingerprint();
        }
        finally
        {
            _isReplaying = false;
            _core.Printer.IsMuted = false;
            _core.Video.RenderingEnabled = rendering;
            _core.Video.RedrawAll();
        }
    }

    private void ForgetFuture()
    {
        _segments.RemoveRange(_current + 1, _segments.Count - _current - 1);
        Segment segment = _segments[_current];
        if (_lastSeen.TStates < segment.EndTState)
        {
            segment.EndTState = _lastSeen.TStates;
            segment.EndInstruction = _lastSeen.Instructions;
            segment.Inputs.RemoveAll(input => input.TState >= segment.EndTState);
            segment.Answers.RemoveAll(answer => answer.Call >= _hostCalls);
        }
    }

    private bool IsSnapshotDue() => CurrentTStates - _segments[_current].StartTState >= SnapshotFrames * _core.FrameTStates;

    private void BeginSegment()
    {
        ulong clock = End;
        if (_segments.Count > 0 && _segments[^1].IsEmpty)
        {
            _segments.RemoveAt(_segments.Count - 1);
        }

        var state = new StateSnapshot(MachineStateFile.SaveValues(_core), _segments.Count > 0 ? _segments[^1].State : null);
        _segments.Add(new Segment(state, [.. _rows], clock, CurrentTStates, CurrentInstruction));
        ulong duration = (ulong)Seconds * PortableTvcCore.CpuClock;
        long length = _segments.Sum(segment => segment.Length);
        while (_segments.Count > 1 && (_segments[1].StartClock + duration <= clock || length > MaxLength))
        {
            length -= _segments[0].Length;
            _segments.RemoveAt(0);
        }

        _hostCalls = 0;
        _current = _segments.Count - 1;
        _lastSeen = TakeFingerprint();
    }

    private byte FilterRow(int row, byte value)
    {
        if (_isReplaying)
        {
            List<Input> inputs = _segments[_current].Inputs;
            for (; _nextInput < inputs.Count && inputs[_nextInput].TState <= CurrentTStates; _nextInput++)
            {
                _rows[inputs[_nextInput].Row] = inputs[_nextInput].Value;
            }

            return _rows[row];
        }

        if (_current >= 0 && _rows[row] != value)
        {
            _rows[row] = value;
            _segments[_current].Inputs.Add(new Input(CurrentTStates, (byte)row, value));
        }

        return value;
    }

    private Fingerprint TakeFingerprint()
    {
        Z80 cpu = _core.Cpu;
        Z80Registers r = cpu.Registers;

        return new Fingerprint(
            cpu.TotalTState, CurrentInstruction, _core.Memory.OutsideChanges + _core.Tape.OutsideChanges, (r.AF, r.BC, r.DE, r.HL), (r._AF_, r._BC_, r._DE_, r._HL_),
            (r.IX, r.IY, r.PC, r.SP, r.IR), (cpu.IFF1, cpu.IFF2, cpu.Halted, cpu.IM));
    }
}

/// <summary>A moment of a <see cref="MachineHistory"/>: after an instruction or at a T-state of a segment, whichever comes first.</summary>
internal readonly record struct HistoryPlace(int Segment, ulong Instruction, ulong TState = ulong.MaxValue);
