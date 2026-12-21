#nullable enable

using System.Diagnostics;
using YATE.Core.Platform;

namespace YATE.Core.Emulation;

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
    private const int KeyFrames = 2;
    private static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(2);

    private readonly Queue<HostKey> _typedKeys = new();
    private IHostAudioOutput? _audioOutput;
    private PortableTvcFastBoot? _fastBoot;
    private CancellationTokenSource? _cancellation;
    private Thread? _thread;
    private HostKey _typedKey;
    private int _typedKeyFrame;

    public EmulatorSession(PortableTvcCore? core = null)
    {
        Core = core ?? new PortableTvcCore();
    }

    /// <summary>A frame is complete. Raised on the emulation thread.</summary>
    public event Action<HostVideoFrame>? FrameReady;

    /// <summary>Raised about four times a second on the emulation thread, holding <see cref="SyncRoot"/>.</summary>
    public event Action? StatusDue;

    /// <summary>The sound device did not start; the machine runs without sound. Raised on the emulation thread.</summary>
    public event Action<Exception>? AudioFailed;

    public PortableTvcCore Core { get; }
    public object SyncRoot { get; } = new();
    public AudioSampleQueue AudioQueue { get; } = new(AudioQueueSampleFrames, AudioChannelCount);
    public bool IsRunning => _thread is not null;

    /// <summary>Skip the start-up logo after the next <see cref="ColdReset"/>.</summary>
    public bool FastBootEnabled { get; set; }

    /// <summary>The machine was reset cold and has not yet been taken to the BASIC prompt.</summary>
    public bool IsFastBootPending => _fastBoot is not null;

    /// <summary>Replaces the sound device, which the session then owns. Stop the session first.</summary>
    public void SetAudioOutput(IHostAudioOutput? audioOutput)
    {
        if (IsRunning)
        {
            throw new InvalidOperationException("Stop the session before changing its sound device.");
        }

        _audioOutput?.Dispose();
        _audioOutput = audioOutput;
        AudioQueue.Clear();
    }

    public void Start()
    {
        Stop();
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

    /// <summary>Stops the thread; the CPU is then between two instructions.</summary>
    public void Stop()
    {
        Thread? thread = _thread;
        CancellationTokenSource? cancellation = _cancellation;
        if (thread is null)
        {
            return;
        }

        _thread = null;
        _cancellation = null;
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
                Core.StepInstruction();
            }
        }
    }

    public void Reset()
    {
        lock (SyncRoot)
        {
            Core.Reset();
            ReleaseTypedKeys();
        }
    }

    public void ColdReset()
    {
        lock (SyncRoot)
        {
            CancelFastBoot();
            Core.ColdReset();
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

            return Core.StepInstruction();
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
    public void TypeKeys(params HostKey[] keys)
    {
        lock (SyncRoot)
        {
            foreach (HostKey key in keys)
            {
                _typedKeys.Enqueue(key);
            }
        }
    }

    /// <summary>Runs one frame: typed keys, machine and sound. Call it only while the session is stopped.</summary>
    public PortableTvcFrameResult RunFrame()
    {
        lock (SyncRoot)
        {
            AdvanceTypedKeys();
            PortableTvcFrameResult result = Core.RunFrame();
            AudioQueue.Enqueue(Core.Sound.FrameSamples);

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
        try
        {
            CompleteFastBoot(cancellationToken);
            if (audio is not null && !StartAudio(audio, cancellationToken))
            {
                audio = null;
            }

            RunInRealTime(audio is not null, cancellationToken);
        }
        finally
        {
            audio?.Stop();
        }
    }

    private bool StartAudio(IHostAudioOutput audio, CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested &&
               AudioQueue.BufferedSampleFrames < AudioStartPrefillSampleFrames)
        {
            RunAndPublishFrame();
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
    private void RunInRealTime(bool audioClocked, CancellationToken cancellationToken)
    {
        long frameInterval = Stopwatch.Frequency / PortableTvcCore.FramesPerSecond;
        long statusInterval = Stopwatch.Frequency / 4;
        long nextFrame = Stopwatch.GetTimestamp();
        long nextStatus = nextFrame;

        while (!cancellationToken.IsCancellationRequested)
        {
            long now = Stopwatch.GetTimestamp();
            bool frameDue = audioClocked
                ? AudioQueue.BufferedSampleFrames < AudioTargetBufferedSampleFrames
                : now >= nextFrame;
            bool statusDue = now >= nextStatus;
            if (!frameDue && !statusDue)
            {
                Thread.Sleep(1);
                continue;
            }

            if (frameDue)
            {
                // After a long pause of the host, continue from now instead of catching up.
                nextFrame = Math.Max(nextFrame + frameInterval, now - frameInterval);
                RunAndPublishFrame();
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
    }

    private void RunAndPublishFrame()
    {
        HostVideoFrame? frame = RunFrame().VideoFrame;
        if (frame is not null)
        {
            FrameReady?.Invoke(frame);
        }
    }

    private void AdvanceTypedKeys()
    {
        if (_typedKeyFrame == 0)
        {
            if (!_typedKeys.TryDequeue(out _typedKey))
            {
                return;
            }

            Core.Keyboard.KeyDown(_typedKey, HostKeyModifiers.None);
        }
        else if (_typedKeyFrame == KeyFrames)
        {
            Core.Keyboard.KeyUp(_typedKey, HostKeyModifiers.None);
        }

        _typedKeyFrame = (_typedKeyFrame + 1) % (2 * KeyFrames);
    }

    private void ReleaseTypedKeys()
    {
        // Resetting the machine has already released every key.
        _typedKeys.Clear();
        _typedKeyFrame = 0;
    }

    private void CancelFastBoot()
    {
        _fastBoot?.Cancel();
        _fastBoot = null;
    }
}
