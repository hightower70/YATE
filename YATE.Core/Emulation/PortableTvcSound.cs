using YATE.Core.Emulation.Debug;
using YATE.Core.Emulation.States;

namespace YATE.Core.Emulation;

public sealed class PortableTvcSound : IPortableTvcState
{
    public const int DefaultSampleRate = 44_100;
    private const int PitchDivisor = 0x1000;

    private const int CounterOverflowValue = PitchDivisor;

    /// <summary>With this pitch the generator stands still, without tone and interrupts.</summary>
    private const int StopPitch = 0x0fff;

    private const int PostscalerOverflowValue = 0x0010;

    /// <summary>Leaves room for the filter, which swings an eighth over a step.</summary>
    private const int MaxLevel = 28_000;

    /// <summary>A program can make a frame longer by changing the CRTC registers.</summary>
    private const int MaxFrameLengths = 4;

    private readonly int[] _dacValues =
    {
        0,
        2123,
        4464,
        6587,
        8704,
        10828,
        13168,
        15291,
        17409,
        19532,
        21873,
        23996,
        26113,
        28236,
        30577,
        32700
    };

    private readonly PortableTvcInterrupt _interrupt;
    private readonly Func<ulong> _getCpuTicks;
    private readonly short[] _frameSamples;
    private readonly short[] _completedSamples;
    private readonly PortableExpansionAudioMixer _expansionAudio;
    private readonly StepSynthesizer _synthesizer = new();

    private int _register;
    private int _counter;
    private int _postScaler;
    private ulong _interruptTimestamp;
    private ulong _renderedUntilTState;
    private ulong _totalRenderedSampleFrames;
    private int _frameSampleFrames;
    private int _completedSampleFrames;
    private int _dacValue;
    private byte _port04;
    private byte _port05;
    private byte _port06;

    public PortableTvcSound(PortableTvcPorts ports, PortableTvcInterrupt interrupt, Func<ulong> getCpuTicks, int sampleRate = DefaultSampleRate)
    {
        _interrupt = interrupt;
        _getCpuTicks = getCpuTicks;
        SampleRate = sampleRate;
        _frameSamples = new short[sampleRate / PortableTvcCore.FramesPerSecond * MaxFrameLengths * 2];
        _completedSamples = new short[_frameSamples.Length];
        _expansionAudio = new PortableExpansionAudioMixer(sampleRate, _frameSamples);

        ports.AddPortWriter(0x04, PortWrite04H);
        ports.AddPortWriter(0x05, PortWrite05H);
        ports.AddPortWriter(0x06, PortWrite06H);
        ports.AddPortReader(0x5b, PortRead5BH);
        ports.AddPortReset(0x04, Reset);
        ports.AddPortReset(0x05, Reset);
        ports.AddPortReset(0x06, Reset);
        ports.AddPortReset(0x5b, Reset);

        Reset();
    }

    public int SampleRate { get; }
    public ulong TotalRenderedSampleFrames => _totalRenderedSampleFrames;
    public int LastFrameSampleFrames => _completedSampleFrames;
    public byte Port04 => _port04;
    public byte Port05 => _port05;
    public byte Port06 => _port06;
    public double CurrentBaudRate => CalculateBaudRate(_port04, _port05);

    /// <summary>
    /// Rising edges of TXRXCLK, the post-scaler's b0, on the bus for the serial card. It only counts: a card keeps the
    /// value it saw last. Call <see cref="AdvanceTo"/> first.
    /// </summary>
    public ulong TxRxClockEdges { get; private set; }
    public PortableExpansionAudioMixer ExpansionAudio => _expansionAudio;

    /// <summary>
    /// The interleaved stereo samples of the last completed frame. They stay until the next one is completed, because the
    /// last instruction of a frame can reach into the next.
    /// </summary>
    public ReadOnlySpan<short> FrameSamples => _completedSamples.AsSpan(0, _completedSampleFrames * 2);

    public AudioDebugSnapshot CreateDebugSnapshot()
    {
        short[] waveformSamples = new short[_frameSampleFrames];
        for (int i = 0; i < waveformSamples.Length; i++)
        {
            waveformSamples[i] = _frameSamples[i * 2];
        }

        return new AudioDebugSnapshot(
            _port04,
            _port05,
            _port06,
            _register,
            _counter,
            _postScaler,
            _dacValue,
            SampleRate,
            _frameSampleFrames,
            _totalRenderedSampleFrames,
            waveformSamples);
    }

    public void BeginFrame()
    {
        _frameSampleFrames = 0;
        _expansionAudio.BeginFrame(_renderedUntilTState * (ulong)SampleRate / PortableTvcCore.CpuClock);
    }

    public void EndFrame(ulong cpuTicks)
    {
        AdvanceTo(cpuTicks);
        _frameSamples.AsSpan(0, _frameSampleFrames * 2).CopyTo(_completedSamples);
        _completedSampleFrames = _frameSampleFrames;
    }

    public void Reset()
    {
        _register = 0;
        _counter = 0;
        _postScaler = 0;
        _synthesizer.Reset();
        _interruptTimestamp = _getCpuTicks();
        _renderedUntilTState = _interruptTimestamp;
        _totalRenderedSampleFrames = 0;
        _frameSampleFrames = 0;
        _dacValue = 0;
        _port04 = 0;
        _port05 = 0;
        _port06 = 0;
        UpdateInterruptDue();
    }

    public void SyncState(StateArchive archive)
    {
        archive.Sync(ref _register);
        archive.Sync(ref _counter, 0, CounterOverflowValue - 1);
        archive.Sync(0); // it was the rest of a sample
        archive.Sync(ref _postScaler);
        archive.Sync(ref _interruptTimestamp);
        archive.Sync(ref _renderedUntilTState);
        archive.Sync(ref _totalRenderedSampleFrames);
        archive.Sync(ref _dacValue);
        archive.Sync(ref _port04);
        archive.Sync(ref _port05);
        archive.Sync(ref _port06);
        SyncSamples(archive, ref _frameSampleFrames, _frameSamples);
        SyncSamples(archive, ref _completedSampleFrames, _completedSamples);
        _expansionAudio.SyncState(archive);
        _synthesizer.SyncState(archive);
        UpdateInterruptDue();
    }

    private static void SyncSamples(StateArchive archive, ref int sampleFrames, short[] samples)
    {
        archive.Sync(ref sampleFrames);
        if ((uint)sampleFrames > (uint)samples.Length / 2)
        {
            sampleFrames = 0;
            throw new InvalidDataException("The saved state has an impossible amount of sound.");
        }

        archive.Sync(samples.AsSpan(0, sampleFrames * 2));
    }

    public static double CalculateBaudRate(byte port04, byte port05)
    {
        int pitch = port04 | ((port05 & 0x0f) << 8);
        int divisor = PitchDivisor - pitch;
        if (divisor <= 0)
        {
            return 0.0;
        }

        return (double)PortableTvcCore.CpuClock / divisor / 2.0;
    }

    public void AdvanceTo(ulong cpuTicks)
    {
        if (cpuTicks <= _renderedUntilTState)
        {
            return;
        }

        if (_register != StopPitch)
        {
            AdvanceCounter(cpuTicks);
        }

        RenderUntil(cpuTicks);
        _expansionAudio.SetAvailableFrameSamples(_frameSampleFrames);
        _expansionAudio.AdvanceAll(cpuTicks);
    }

    private void AdvanceCounter(ulong cpuTicks)
    {
        ulong elapsed = cpuTicks - _renderedUntilTState;
        ulong untilOverflow = (ulong)(CounterOverflowValue - _counter);
        if (elapsed < untilOverflow)
        {
            _counter += (int)elapsed;
            return;
        }

        ulong period = (ulong)(CounterOverflowValue - _register);
        ulong overflows = (elapsed - untilOverflow) / period + 1;
        ulong scaler = (ulong)_postScaler;
        TxRxClockEdges += (scaler + overflows + 1) / 2 - (scaler + 1) / 2; // b0 of the post-scaler rises
        _counter = _register + (int)((elapsed - untilOverflow) % period);
        if ((_port05 & 0x10) == 0)
        {
            _postScaler = (int)(((ulong)_postScaler + overflows) % PostscalerOverflowValue);
            return;
        }

        for (ulong time = _renderedUntilTState + untilOverflow; overflows > 0; overflows--, time += period)
        {
            _postScaler = (_postScaler + 1) % PostscalerOverflowValue;
            if ((_postScaler & 0x0007) == 0)
            {
                RenderUntil(time);
                UpdateLevel();
            }
        }
    }

    /// <summary>When the generator requests its next interrupt.</summary>
    internal ulong InterruptDue { get; private set; } = ulong.MaxValue;

    /// <summary>
    /// To be called as soon as <see cref="InterruptDue"/> is reached: the ROM measures the tape signal from this
    /// interrupt, and the rest of a scanline would be too long a delay.
    /// </summary>
    internal void RaiseInterrupt()
    {
        _interrupt.GenerateCursorSoundInterrupt(TvcInterruptSources.Sound);
        _interruptTimestamp += (_getCpuTicks() - _interruptTimestamp) / InterruptPeriod * InterruptPeriod;
        UpdateInterruptDue();
    }

    private ulong InterruptPeriod => (ulong)((CounterOverflowValue - _register) * PostscalerOverflowValue);

    private void UpdateInterruptDue() =>
        InterruptDue = (_port05 & 0x20) != 0 && _register != StopPitch ? _interruptTimestamp + InterruptPeriod : ulong.MaxValue;

    private void PortWrite04H(ushort address, byte data)
    {
        AdvanceTo(_getCpuTicks());

        _port04 = data;
        SetPitch((_register & 0x0f00) | data);
    }

    private void PortWrite05H(ushort address, byte data)
    {
        AdvanceTo(_getCpuTicks());

        _port05 = data;
        SetPitch((_register & 0x00ff) | ((data << 8) & 0x0f00));
        UpdateLevel();
    }

    private void SetPitch(int pitch)
    {
        if (_register == StopPitch && pitch != StopPitch)
        {
            _interruptTimestamp = _getCpuTicks(); // the counter starts again
            _counter = pitch;
        }

        _register = pitch;
        UpdateInterruptDue();
    }

    private void PortWrite06H(ushort address, byte data)
    {
        AdvanceTo(_getCpuTicks());

        _port06 = data;
        _dacValue = _dacValues[(data >> 2) & 0x0f];
        UpdateLevel();
    }

    private void PortRead5BH(ushort address, ref byte data)
    {
        ulong timestamp = _getCpuTicks();
        AdvanceTo(timestamp);

        _counter = _register;
        _postScaler = 0;
        _interruptTimestamp = timestamp;
        UpdateLevel();
        UpdateInterruptDue();
    }

    private void RenderUntil(ulong cpuTicks)
    {
        ulong sampleFrames = cpuTicks * (ulong)SampleRate / PortableTvcCore.CpuClock - _renderedUntilTState * (ulong)SampleRate / PortableTvcCore.CpuClock;
        _renderedUntilTState = cpuTicks;
        for (ulong i = 0; i < sampleFrames; i++)
        {
            short sample = (short)Math.Clamp(_synthesizer.NextSample(), short.MinValue, short.MaxValue);
            if (_frameSampleFrames < _frameSamples.Length / 2)
            {
                _frameSamples[_frameSampleFrames * 2] = sample;
                _frameSamples[_frameSampleFrames * 2 + 1] = sample;
                _frameSampleFrames++;
            }
        }

        _totalRenderedSampleFrames += sampleFrames;
    }

    /// <summary>The tone switches the amplitude on and off, from now on.</summary>
    private void UpdateLevel()
    {
        long time = (long)(_renderedUntilTState * (ulong)SampleRate % PortableTvcCore.CpuClock);
        bool isLow = (_port05 & 0x10) != 0 && (_postScaler & 0x0008) == 0;
        _synthesizer.SetLevel(isLow ? 0 : _dacValue * MaxLevel / _dacValues[^1], StepSynthesizer.GetPhase(time, PortableTvcCore.CpuClock));
    }
}
