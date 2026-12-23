#nullable enable

using System.Diagnostics;
using YATE.Core.Emulation.Debugging;
using YATE.Core.Emulation.States;
using YATE.Core.Platform;

namespace YATE.Core.Emulation;

public delegate void AudioFrameHandler(ReadOnlySpan<short> samples);

/// <summary>A key to press for a number of frames, at least 1.</summary>
public readonly record struct TypedKey(HostKey Key, HostKeyModifiers Modifiers = HostKeyModifiers.None, int Frames = TypedKey.DefaultFrames)
{
    public const int DefaultFrames = 2;
}

/// <summary>
/// Owns a machine and the thread that runs it in real time. It has no user interface, so the main window, tests
/// and tools drive the machine in the same way. Hold <see cref="SyncRoot"/> while using <see cref="Core"/>.
/// </summary>
public sealed class EmulatorSession : IDisposable
{
    public const int AudioChannelCount = 2;

    private const int AudioQueueSampleFrames = PortableTvcSound.DefaultSampleRate / 2;
    private const int AudioTargetBufferedSampleFrames = PortableTvcSound.DefaultSampleRate / 5;
    private const int AudioStartPrefillSampleFrames = PortableTvcSound.DefaultSampleRate / 10;
    private const int KeyFrames = TypedKey.DefaultFrames;
    private const int QuickStepFrames = 5;
    private const int LoadingPauseFrames = 10; // a program works for a moment between two sectors of a disk
    private const int TapePauseFrames = 50;    // the ROM also stops the tape between two blocks
    private static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(2);

    /// <summary>Somebody waits while the machine runs in real time.</summary>
    /// <param name="StopsMachine">The machine was started for this, so it stops at the end.</param>
    private sealed record LiveRun(Func<bool> IsDone, bool StopsMachine, TaskCompletionSource<DebugStop> Completion);

    private readonly object _startStopLock = new();
    private readonly Queue<TypedKey> _typedKeys = new();
    private volatile LiveRun? _liveRun;
    private IHostAudioOutput? _audioOutput;
    private PortableTvcFastBoot? _fastBoot;
    private CancellationTokenSource? _cancellation;
    private Thread? _thread;
    private TypedKey _typedKey;
    private int _typedKeyFrame;
    private int _loadingFrames;
    private bool _isFast;
    private bool _runsAfterTape;
    private int _tapePauseFrames;

    public EmulatorSession(PortableTvcCore? core = null)
    {
        Core = core ?? new PortableTvcCore();
        Debugger = new TvcDebugger(Core);
        Debugger.Symbols.LoadRomSymbols(Core.Memory);
        History = new MachineHistory(Core);
    }

    /// <summary><see cref="Start"/> was called, directly or by a method that runs in real time. Raised by the caller's thread.</summary>
    public event Action? Started;

    /// <summary>A frame is complete. Raised on the emulation thread.</summary>
    public event Action<HostVideoFrame>? FrameReady;

    /// <summary>Raised about four times a second on the emulation thread, holding <see cref="SyncRoot"/>.</summary>
    public event Action? StatusDue;

    /// <summary>The sound device did not start; the machine runs without sound. Raised on the emulation thread.</summary>
    public event Action<Exception>? AudioFailed;

    /// <summary>
    /// The interleaved stereo samples of a completed frame, valid only during the call. Raised holding
    /// <see cref="SyncRoot"/>.
    /// </summary>
    public event AudioFrameHandler? AudioFrameReady;

    /// <summary>
    /// The debugger or the end of a live run stopped the machine, and the thread has ended. Raised on the emulation thread. Not raised by
    /// <see cref="Stop"/> or by the methods that return a <see cref="DebugStop"/>.
    /// </summary>
    public event Action<DebugStop>? DebugStopped;

    public PortableTvcCore Core { get; }

    /// <summary>
    /// Its breakpoints and goals apply to <see cref="Start"/> and <see cref="Run"/>, but not while a fast boot skips the
    /// logo. Hold <see cref="SyncRoot"/> while using it.
    /// </summary>
    public TvcDebugger Debugger { get; }

    /// <summary>
    /// The recent past of the machine, for <see cref="StepBack"/> and its relatives. Off until
    /// <see cref="MachineHistory.IsEnabled"/> is set. Hold <see cref="SyncRoot"/> while using it.
    /// </summary>
    public MachineHistory History { get; }

    public object SyncRoot { get; } = new();
    public AudioSampleQueue AudioQueue { get; } = new(AudioQueueSampleFrames, AudioChannelCount);
    public bool IsRunning => _thread is not null;

    /// <summary>It runs at the TVC's speed, not faster while a tape loads or for <see cref="RunFrames"/>.</summary>
    public bool IsInRealTime => IsRunning && !_isFast;

    /// <summary>The machine runs only because <see cref="RunLiveAsync"/> or <see cref="StepLiveAsync"/> was called.</summary>
    public bool IsLiveRun => _liveRun is { StopsMachine: true };

    /// <summary>Skip the start-up logo after the next <see cref="ColdReset"/>.</summary>
    public bool FastBootEnabled { get; set; }

    /// <summary>
    /// Do not wait for the clock, and be silent, while a tape or a disk moves. The machine sees no difference. For
    /// <see cref="Start"/>; the other ways to run are always fast.
    /// </summary>
    public bool FastLoadingEnabled { get; set; }

    /// <summary>The machine was reset cold and has not yet been taken to the BASIC prompt.</summary>
    public bool IsFastBootPending => _fastBoot is not null;

    /// <summary>Replaces the sound device, which the session then owns. Stop the session first.</summary>
    public void SetAudioOutput(IHostAudioOutput? audioOutput)
    {
        ThrowIfRunning();
        _audioOutput?.Dispose();
        _audioOutput = audioOutput;
        AudioQueue.Clear();
    }

    public void Start()
    {
        lock (_startStopLock)
        {
            Stop();
            StartThread();
        }

        Started?.Invoke();
    }

    /// <summary>Stops the thread; the CPU is then between two instructions.</summary>
    public void Stop()
    {
        lock (_startStopLock)
        {
            StopThread();
        }
    }

    private void StartThread()
    {
        AudioQueue.Clear();
        _cancellation = new CancellationTokenSource();
        CancellationToken cancellationToken = _cancellation.Token;
        _thread = new Thread(() => Run(cancellationToken))
        {
            IsBackground = true,
            Name = "TVC emulation",
            Priority = ThreadPriority.AboveNormal
        };
        _thread.Start();
    }

    private void StopThread()
    {
        CancellationTokenSource? cancellation = _cancellation;
        Thread? thread = Interlocked.Exchange(ref _thread, null);
        if (thread is null)
        {
            return;
        }

        cancellation!.Cancel();
        if (thread != Thread.CurrentThread)
        {
            thread.Join(StopTimeout);
        }

        cancellation.Dispose();
        lock (SyncRoot)
        {
            if (!Core.IsInstructionBoundary)
            {
                History.BeforeRun();
                Core.StepInstruction();
                History.AfterRun();
            }

            CompleteLiveRun(DebugStopReason.Cancelled);
        }
    }

    public void Reset()
    {
        lock (SyncRoot)
        {
            Core.Reset();
            Debugger.CancelGoal();
            ReleaseTypedKeys();
        }
    }

    public void ColdReset()
    {
        lock (SyncRoot)
        {
            CancelFastBoot();
            History.Clear();
            Core.ColdReset();
            Debugger.CancelGoal();
            Debugger.Symbols.LoadRomSymbols(Core.Memory); // the ROM may have been changed
            ReleaseTypedKeys();
            if (FastBootEnabled)
            {
                _fastBoot = new PortableTvcFastBoot(Core);
            }
        }
    }

    /// <summary>Executes one instruction. Stepping a machine that is still to boot gives up its fast boot.</summary>
    public uint StepInstruction()
    {
        lock (SyncRoot)
        {
            CancelFastBoot();
            Debugger.CancelGoal();
            History.BeforeRun();
            uint elapsedTStates = Core.StepInstruction();
            History.AfterRun();

            return elapsedTStates;
        }
    }

    /// <summary>
    /// Runs as fast as possible until the debugger stops the machine or <paramref name="maxTStates"/> have passed.
    /// Call this and the steps below only while the session is stopped. A pending fast boot is completed first.
    /// </summary>
    public DebugStop Run(ulong maxTStates, CancellationToken cancellationToken = default)
    {
        ThrowIfRunning();
        CompleteFastBoot(cancellationToken);

        return RunToStop(maxTStates, cancellationToken);
    }

    /// <summary>Like <see cref="Run"/>, for a number of frames. A frame that is already partly done counts as one.</summary>
    public DebugStop RunFrames(int frames, CancellationToken cancellationToken = default)
    {
        ThrowIfRunning();
        CompleteFastBoot(cancellationToken);
        for (int i = 0; i < frames && !cancellationToken.IsCancellationRequested; i++)
        {
            lock (SyncRoot)
            {
                if (RunDebuggedFrame(ulong.MaxValue) is { } stop)
                {
                    return stop;
                }
            }
        }

        lock (SyncRoot)
        {
            return Debugger.CreateStop(
                cancellationToken.IsCancellationRequested ? DebugStopReason.Cancelled : DebugStopReason.LimitReached);
        }
    }

    public DebugStop RunTo(TvcAddress address, ulong maxTStates, CancellationToken cancellationToken = default)
    {
        ThrowIfRunning();
        CompleteFastBoot(cancellationToken);
        lock (SyncRoot)
        {
            Debugger.StartRunTo(address);
        }

        return RunToStop(maxTStates, cancellationToken);
    }

    /// <summary>Executes one instruction; see <see cref="TvcDebugger.StepInto"/>.</summary>
    public DebugStop StepInto()
    {
        ThrowIfRunning();
        lock (SyncRoot)
        {
            CancelFastBoot();
            History.BeforeRun();
            DebugStop stop = Debugger.StepInto(out bool frameCompleted);
            History.AfterRun();
            QueueAudio(frameCompleted);

            return stop;
        }
    }

    /// <summary>Executes one instruction and any call it makes; see <see cref="TvcDebugger.StepOver"/>.</summary>
    public DebugStop StepOver(ulong maxTStates, CancellationToken cancellationToken = default)
    {
        ThrowIfRunning();
        lock (SyncRoot)
        {
            CancelFastBoot();
            History.BeforeRun();
            DebugStop? stop = Debugger.StepOver(out bool frameCompleted);
            History.AfterRun();
            QueueAudio(frameCompleted);
            if (stop is not null)
            {
                return stop;
            }
        }

        return RunToStop(maxTStates, cancellationToken);
    }

    /// <summary>Runs until the current routine has returned.</summary>
    public DebugStop StepOut(ulong maxTStates, CancellationToken cancellationToken = default)
    {
        ThrowIfRunning();
        lock (SyncRoot)
        {
            CancelFastBoot();
            Debugger.StartStepOut();
        }

        return RunToStop(maxTStates, cancellationToken);
    }

    /// <summary>Makes a step now, of an instruction or a source line; see <see cref="TvcDebugger.StartStep"/>.</summary>
    public DebugStop Step(StepKind kind, Func<ushort, object?>? getLine, ulong maxTStates, CancellationToken cancellationToken = default)
    {
        PrepareStep(kind, getLine);

        return RunToStop(maxTStates, cancellationToken);
    }

    /// <summary>
    /// Makes a step at once if it is short, and returns where it ended. Otherwise returns null and goes on in real time,
    /// because a call can wait for a key: <see cref="DebugStopped"/> tells when it is done, <see cref="Stop"/> gives it up.
    /// </summary>
    public DebugStop? StartStep(StepKind kind, Func<ushort, object?>? getLine = null)
    {
        PrepareStep(kind, getLine);
        if (TryQuickStep() is { } stop)
        {
            return stop;
        }

        Start();

        return null;
    }

    /// <summary>
    /// Goes back to before the last instruction. The moments after it stay in the history until the machine runs on.
    /// Returns <see cref="DebugStopReason.HistoryStart"/> if nothing earlier is known. Like the methods below, it needs the
    /// <see cref="History"/> and a stopped session.
    /// </summary>
    /// <param name="over">Go back over a call or an interrupt that has just returned, instead of into it.</param>
    /// <param name="getLine">
    /// If the CPU is in a source line, go back to where the line before began; see <see cref="TvcDebugger.StartStep"/>.
    /// Calls without source are then always gone over.
    /// </param>
    public DebugStop StepBack(bool over = false, Func<ushort, object?>? getLine = null) =>
        GoBack(() => Debugger.StepBack(History, over, getLine));

    /// <summary>
    /// Goes back to the last place where one of the breakpoints stops the machine. With a watchpoint this finds who changed
    /// an address last. Without a hit the machine goes to the start of the history.
    /// </summary>
    /// <exception cref="OperationCanceledException">It was given up; the machine is where it was.</exception>
    public DebugStop RunBack(CancellationToken cancellationToken = default) => GoBack(() => Debugger.RunBack(History, cancellationToken));

    /// <summary>Goes to a moment between <see cref="MachineHistory.Start"/> and <see cref="MachineHistory.End"/>.</summary>
    public DebugStop GoTo(ulong clock) => GoBack(() => Debugger.GoTo(History, clock));

    private DebugStop GoBack(Func<DebugStop> move)
    {
        ThrowIfRunning();
        lock (SyncRoot)
        {
            StopTyping();
            if (History.IsEmpty)
            {
                return Debugger.CreateStop(DebugStopReason.HistoryStart);
            }

            MachineHistory.Mark mark = History.CreateMark();
            try
            {
                return move();
            }
            catch
            {
                History.ReturnTo(mark);
                throw;
            }
        }
    }

    /// <summary>The machine as the content of a file; see <see cref="MachineStateFile"/>. It may run.</summary>
    /// <exception cref="NotSupportedException">A card cannot save its state yet.</exception>
    public byte[] SaveState()
    {
        lock (SyncRoot)
        {
            return MachineStateFile.Save(Core);
        }
    }

    /// <summary>
    /// Continues from a saved state. The history keeps the time before it, so one can go back to before the loading.
    /// </summary>
    /// <exception cref="InvalidDataException">The file is damaged or belongs to another machine; nothing has changed.</exception>
    /// <exception cref="NotSupportedException">A card cannot load a state yet.</exception>
    public void LoadState(byte[] file)
    {
        lock (SyncRoot)
        {
            MachineStateFile.Load(Core, file);
            CancelFastBoot();
            Debugger.CancelGoal();
            StopTyping();
        }
    }

    /// <summary>Takes a WinTVC snapshot (.tvs) on a machine switched off and on, see <see cref="WinTvcSnapshot"/>.</summary>
    /// <exception cref="InvalidDataException">It is not one; the machine is as it was.</exception>
    public void LoadWinTvcSnapshot(byte[] file)
    {
        lock (SyncRoot)
        {
            if (WinTvcSnapshot.Check(file) is { } error)
            {
                throw new InvalidDataException(error);
            }

            CancelFastBoot();
            History.Clear();
            WinTvcSnapshot.Load(Core, file);
            Debugger.CancelGoal();
            StopTyping();
        }
    }

    private DebugStop? TryQuickStep()
    {
        lock (SyncRoot)
        {
            for (int i = 0; i < QuickStepFrames; i++)
            {
                if (RunDebuggedFrame(ulong.MaxValue) is { } stop)
                {
                    return stop;
                }
            }
        }

        return null;
    }

    /// <summary>Runs in real time until the instruction at an address is next.</summary>
    public void StartRunTo(TvcAddress address)
    {
        ThrowIfRunning();
        lock (SyncRoot)
        {
            Debugger.StartRunTo(address);
        }

        Start();
    }

    /// <summary>
    /// Runs in real time, with picture and sound, until <paramref name="isDone"/> is true or the debugger stops the
    /// machine. A machine that was running already goes on afterwards. <see cref="Stop"/> and
    /// <paramref name="cancellationToken"/> end the wait with <see cref="DebugStopReason.Cancelled"/>.
    /// </summary>
    /// <param name="prepare">Called at the start holding <see cref="SyncRoot"/>, for example to set a goal of the debugger.</param>
    /// <param name="isDone">Called after each frame holding <see cref="SyncRoot"/>.</param>
    public async Task<DebugStop> RunLiveAsync(Action? prepare, Func<bool> isDone, CancellationToken cancellationToken = default)
    {
        LiveRun run;
        lock (_startStopLock)
        {
            lock (SyncRoot)
            {
                if (_liveRun is not null)
                {
                    throw new InvalidOperationException("Another call is running the machine.");
                }

                prepare?.Invoke();
                run = new LiveRun(isDone, !IsRunning, new TaskCompletionSource<DebugStop>(TaskCreationOptions.RunContinuationsAsynchronously));
                _liveRun = run;
            }

            if (run.StopsMachine)
            {
                StartThread();
            }
        }

        if (run.StopsMachine)
        {
            Started?.Invoke();
        }

        using (cancellationToken.Register(() => CancelLiveRun(run)))
        {
            return await run.Completion.Task;
        }
    }

    /// <summary>Like <see cref="RunLiveAsync"/> for a step. The machine must be stopped. A short step is made at once.</summary>
    public Task<DebugStop> StepLiveAsync(StepKind kind, Func<ushort, object?>? getLine, Func<bool> isDone, CancellationToken cancellationToken = default)
    {
        PrepareStep(kind, getLine);

        return TryQuickStep() is { } stop ? Task.FromResult(stop) : RunLiveAsync(null, isDone, cancellationToken);
    }

    private void CancelLiveRun(LiveRun run)
    {
        lock (_startStopLock)
        {
            if (_liveRun != run)
            {
                return;
            }

            if (run.StopsMachine)
            {
                StopThread();
            }

            lock (SyncRoot)
            {
                CompleteLiveRun(DebugStopReason.Cancelled);
            }
        }
    }

    private void CompleteLiveRun(DebugStopReason reason)
    {
        if (_liveRun is not null)
        {
            StopTyping();
            CompleteLiveRun(Debugger.CreateStop(reason));
        }
    }

    private void CompleteLiveRun(DebugStop stop)
    {
        LiveRun? run = Interlocked.Exchange(ref _liveRun, null);
        run?.Completion.TrySetResult(stop);
    }

    private void PrepareStep(StepKind kind, Func<ushort, object?>? getLine)
    {
        ThrowIfRunning();
        lock (SyncRoot)
        {
            CancelFastBoot();
            Debugger.StartStep(kind, getLine);
        }
    }

    /// <summary>Takes a cold machine to the BASIC prompt now. Does nothing if no fast boot is pending.</summary>
    public void CompleteFastBoot(CancellationToken cancellationToken = default)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            // The lock is released after each frame, so the user interface stays responsive.
            lock (SyncRoot)
            {
                if (_fastBoot is null)
                {
                    return;
                }

                if (!_fastBoot.RunFrame())
                {
                    _fastBoot = null;
                    return;
                }
            }
        }
    }

    /// <summary>Types keys one after the other while the machine runs, timed in emulated frames.</summary>
    public void TypeKeys(params HostKey[] keys) => TypeKeys(keys.Select(key => new TypedKey(key)));

    public void TypeKeys(IEnumerable<TypedKey> keys)
    {
        lock (SyncRoot)
        {
            foreach (TypedKey key in keys)
            {
                _typedKeys.Enqueue(key);
            }
        }
    }

    /// <summary>
    /// Types LOAD for the tape in the recorder, and RUN when it is loaded, unless the program starts itself.
    /// </summary>
    public void LoadTapeAndRun()
    {
        lock (SyncRoot)
        {
            TypeKeys(HostKey.L, HostKey.O, HostKey.A, HostKey.D, HostKey.Return);
            _runsAfterTape = true;
            _tapePauseFrames = -1;
        }
    }

    /// <summary>Some keys given to <see cref="TypeKeys(IEnumerable{TypedKey})"/> are still to be pressed or released.</summary>
    public bool IsTyping => _typedKeys.Count > 0 || _typedKeyFrame > 0;

    /// <summary>
    /// Runs one frame without the debugger: typed keys, machine and sound. Call it only while the session is stopped.
    /// </summary>
    public PortableTvcFrameResult RunFrame()
    {
        lock (SyncRoot)
        {
            if (Core.IsFrameBoundary)
            {
                AdvanceTypedKeys();
            }

            History.BeforeRun();
            PortableTvcFrameResult result = Core.RunFrame();
            History.AfterRun();
            QueueAudio(frameCompleted: true);

            return result;
        }
    }

    public void Dispose()
    {
        Stop();
        _audioOutput?.Dispose();
        _audioOutput = null;
    }

    private void Run(CancellationToken cancellationToken)
    {
        IHostAudioOutput? audio = _audioOutput;
        DebugStop? stop = null;
        _isFast = false;
        try
        {
            CompleteFastBoot(cancellationToken);
            if (audio is not null && !StartAudio(audio, ref stop, cancellationToken))
            {
                audio = null;
            }

            stop ??= RunInRealTime(audio is not null, cancellationToken);
        }
        finally
        {
            audio?.Stop();
            _isFast = false;
        }

        // If Stop was called at the same moment, the caller already knows that the machine is stopped.
        if (stop is not null && Interlocked.CompareExchange(ref _thread, null, Thread.CurrentThread) == Thread.CurrentThread)
        {
            DebugStopped?.Invoke(stop);
            CompleteLiveRun(stop);
        }
    }

    private DebugStop RunToStop(ulong maxTStates, CancellationToken cancellationToken)
    {
        ulong start = Core.TotalTStates;
        while (true)
        {
            lock (SyncRoot)
            {
                ulong elapsed = Core.TotalTStates - start;
                if (elapsed >= maxTStates)
                {
                    return Debugger.CreateStop(DebugStopReason.LimitReached);
                }

                if (cancellationToken.IsCancellationRequested)
                {
                    return Debugger.CreateStop(DebugStopReason.Cancelled);
                }

                if (RunDebuggedFrame(maxTStates - elapsed) is { } stop)
                {
                    return stop;
                }
            }
        }
    }

    private DebugStop? RunDebuggedFrame(ulong maxTStates)
    {
        if (Core.IsFrameBoundary)
        {
            AdvanceTypedKeys();
        }

        History.BeforeRun();
        DebugStop? stop = Debugger.RunFrame(out bool frameCompleted, maxTStates);
        History.AfterRun();
        QueueAudio(frameCompleted);

        return stop;
    }

    private void QueueAudio(bool frameCompleted)
    {
        if (frameCompleted)
        {
            if (!_isFast)
            {
                AudioQueue.Enqueue(Core.Sound.FrameSamples);
            }

            AudioFrameReady?.Invoke(Core.Sound.FrameSamples);
        }
    }

    private void ThrowIfRunning()
    {
        if (IsRunning)
        {
            throw new InvalidOperationException("Stop the session first.");
        }
    }

    private bool StartAudio(IHostAudioOutput audio, ref DebugStop? stop, CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested &&
               AudioQueue.BufferedSampleFrames < AudioStartPrefillSampleFrames)
        {
            stop = RunAndPublishFrame();
            if (stop is not null)
            {
                return false;
            }
        }

        try
        {
            audio.Start((buffer, sampleFrames) => AudioQueue.Dequeue(buffer, sampleFrames));
            return true;
        }
        catch (Exception ex)
        {
            AudioFailed?.Invoke(ex);
            return false;
        }
    }

    /// <summary>The sound device sets the pace; without one, the clock does.</summary>
    private DebugStop? RunInRealTime(bool audioClocked, CancellationToken cancellationToken)
    {
        long frameInterval = Stopwatch.Frequency / PortableTvcCore.FramesPerSecond;
        long statusInterval = Stopwatch.Frequency / 4;
        long nextFrame = Stopwatch.GetTimestamp();
        long nextStatus = nextFrame;

        while (!cancellationToken.IsCancellationRequested)
        {
            long now = Stopwatch.GetTimestamp();
            bool isPictureDue = now >= nextFrame;
            bool frameDue = _isFast || audioClocked
                ? _isFast || AudioQueue.BufferedSampleFrames < AudioTargetBufferedSampleFrames
                : isPictureDue;
            bool statusDue = now >= nextStatus;
            if (!frameDue && !statusDue)
            {
                Thread.Sleep(1);
                continue;
            }

            if (frameDue)
            {
                // After a long pause of the host, continue from now instead of catching up. A fast machine shows only the
                // pictures that are due.
                if (!_isFast || isPictureDue)
                {
                    nextFrame = Math.Max(nextFrame + frameInterval, now - frameInterval);
                }

                if (RunAndPublishFrame(!_isFast || isPictureDue) is { } stop)
                {
                    return stop;
                }
            }

            if (statusDue)
            {
                nextStatus = now + statusInterval;
                lock (SyncRoot)
                {
                    StatusDue?.Invoke();
                }
            }
        }

        return null;
    }

    private DebugStop? RunAndPublishFrame(bool publish = true)
    {
        HostVideoFrame? frame;
        lock (SyncRoot)
        {
            if (Debugger.IsActive)
            {
                if (RunDebuggedFrame(ulong.MaxValue) is { } stop)
                {
                    return stop;
                }

                frame = Core.Video.GetCompletedFrame();
            }
            else
            {
                frame = RunFrame().VideoFrame;
            }

            _loadingFrames = Core.IsLoading ? LoadingPauseFrames : Math.Max(0, _loadingFrames - 1);
            _isFast = FastLoadingEnabled && _loadingFrames > 0;
        }

        if (publish && frame is not null)
        {
            FrameReady?.Invoke(frame);
        }

        return CheckLiveRun();
    }

    private DebugStop? CheckLiveRun()
    {
        if (_liveRun is null)
        {
            return null;
        }

        lock (SyncRoot)
        {
            if (_liveRun is not { } run || !run.IsDone())
            {
                return null;
            }

            if (run.StopsMachine)
            {
                return Debugger.CreateStop(DebugStopReason.LimitReached);
            }

            CompleteLiveRun(DebugStopReason.LimitReached);

            return null;
        }
    }

    private void AdvanceTypedKeys()
    {
        if (_runsAfterTape && IsTapeLoaded())
        {
            const ushort autoStart = 0x19df + 4; // in the program's header, where LOAD keeps it
            _runsAfterTape = false;
            if (Core.Memory.Peek(new TvcAddress(autoStart, TvcBank.U0)) == 0)
            {
                TypeKeys(HostKey.R, HostKey.U, HostKey.N, HostKey.Return);
            }
        }

        if (_typedKeyFrame == 0)
        {
            if (!_typedKeys.TryDequeue(out _typedKey))
            {
                return;
            }

            HostKey modifierKey = ModifierKey(_typedKey.Modifiers);
            Core.Keyboard.KeyDown(modifierKey, _typedKey.Modifiers);
            Core.Keyboard.KeyDown(_typedKey.Key, _typedKey.Modifiers);
        }
        else if (_typedKeyFrame == _typedKey.Frames)
        {
            Core.Keyboard.KeyUp(_typedKey.Key, _typedKey.Modifiers);
            Core.Keyboard.KeyUp(ModifierKey(_typedKey.Modifiers), _typedKey.Modifiers);
        }

        _typedKeyFrame = (_typedKeyFrame + 1) % (_typedKey.Frames + KeyFrames);
    }

    private bool IsTapeLoaded()
    {
        if (Core.Tape.IsMotorOn)
        {
            _tapePauseFrames = 0;
        }
        else if (_tapePauseFrames >= 0)
        {
            _tapePauseFrames++;
        }

        return _tapePauseFrames > TapePauseFrames;
    }

    /// <summary>
    /// The key the TVC has to see as well. AltGr, which is Alt with Control, only selects a character of the PC keyboard;
    /// the key mapping turns it into the right TVC keys.
    /// </summary>
    private static HostKey ModifierKey(HostKeyModifiers modifiers) => modifiers switch
    {
        HostKeyModifiers.Shift => HostKey.LeftShift,
        HostKeyModifiers.Control => HostKey.LeftCtrl,
        HostKeyModifiers.Alt => HostKey.LeftAlt,
        _ => HostKey.None
    };

    /// <summary>Releases the key that is down and forgets the others.</summary>
    private void StopTyping()
    {
        if (_typedKeyFrame > 0)
        {
            Core.Keyboard.KeyUp(_typedKey.Key, _typedKey.Modifiers);
            Core.Keyboard.KeyUp(ModifierKey(_typedKey.Modifiers), _typedKey.Modifiers);
        }

        ReleaseTypedKeys();
    }

    private void ReleaseTypedKeys()
    {
        // Resetting the machine has already released every key.
        _typedKeys.Clear();
        _typedKeyFrame = 0;
        _runsAfterTape = false;
    }

    private void CancelFastBoot()
    {
        _fastBoot?.Cancel();
        _fastBoot = null;
    }
}
