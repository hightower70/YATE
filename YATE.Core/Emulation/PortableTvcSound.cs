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
    private const int DefaultVolume = 127;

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

    private int _register;
    private int _counter;
    private int _counterIncrement;
    private int _counterIncrementRemainder;
    private int _counterFraction;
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

        _counterIncrement = PortableTvcCore.CpuClock / SampleRate;
        _counterIncrementRemainder = PortableTvcCore.CpuClock % SampleRate;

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
        _counterFraction = 0;
        _postScaler = 0;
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
        archive.Sync(ref _counter);
        archive.Sync(ref _counterFraction);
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

        ulong targetSampleFrame = cpuTicks * (ulong)SampleRate / PortableTvcCore.CpuClock;
        ulong currentSampleFrame = _renderedUntilTState * (ulong)SampleRate / PortableTvcCore.CpuClock;

        ulong sampleFramesToRender = targetSampleFrame > currentSampleFrame
            ? targetSampleFrame - currentSampleFrame
            : 0;

        for (ulong i = 0; i < sampleFramesToRender; i++)
        {
            RenderOneSampleFrame();
        }

        _expansionAudio.SetAvailableFrameSamples(_frameSampleFrames);
        _expansionAudio.AdvanceAll(cpuTicks);
        _renderedUntilTState = cpuTicks;
    }

    /// <summary>When the generator requests its next interrupt.</summary>
    internal ulong InterruptDue { get; private set; } = ulong.MaxValue;

    /// <summary>
    /// To be called as soon as <see cref="InterruptDue"/> is reached: the ROM measures the tape signal from this
    /// interrupt, and the rest of a scanline would be too long a delay.
    /// </summary>
    internal void RaiseInterrupt()
    {
        _interrupt.GenerateCursorSoundInterrupt();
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
    }

    private void SetPitch(int pitch)
    {
        if (_register == StopPitch && pitch != StopPitch)
        {
            _interruptTimestamp = _getCpuTicks(); // the counter starts again
        }

        _register = pitch;
        UpdateInterruptDue();
    }

    private void PortWrite06H(ushort address, byte data)
    {
        AdvanceTo(_getCpuTicks());

        _port06 = data;
        _dacValue = _dacValues[(data >> 2) & 0x0f];
    }

    private void PortRead5BH(ushort address, ref byte data)
    {
        ulong timestamp = _getCpuTicks();
        AdvanceTo(timestamp);

        _counter = _register;
        _postScaler = 0;
        _interruptTimestamp = timestamp;
        UpdateInterruptDue();
    }

    private void RenderOneSampleFrame()
    {
        _counter += _counterIncrement;
        _counterFraction += _counterIncrementRemainder;
        if (_counterFraction >= SampleRate)
        {
            _counterFraction -= SampleRate;
            _counter++;
        }

        while (_counter >= CounterOverflowValue)
        {
            if (_register == StopPitch)
            {
                _counter = 0;
            }
            else
            {
                _counter = _counter - CounterOverflowValue + _register;
                _postScaler++;
                if (_postScaler >= PostscalerOverflowValue)
                {
                    _postScaler -= PostscalerOverflowValue;
                }
            }
        }

        int dacValue = _dacValue * DefaultVolume / 128;
        int sample = (_port05 & 0x10) != 0
            ? ((_postScaler & 0x0008) == 0 ? -dacValue : dacValue)
            : dacValue;

        short pcmSample = ClampToInt16(sample);
        if (_frameSampleFrames < _frameSamples.Length / 2)
        {
            int sampleIndex = _frameSampleFrames * 2;
            _frameSamples[sampleIndex] = pcmSample;
            _frameSamples[sampleIndex + 1] = pcmSample;
            _frameSampleFrames++;
            _expansionAudio.SetAvailableFrameSamples(_frameSampleFrames);
        }

        _totalRenderedSampleFrames++;
    }

    private static short ClampToInt16(int sample)
    {
        if (sample > short.MaxValue)
        {
            return short.MaxValue;
        }

        if (sample < short.MinValue)
        {
            return short.MinValue;
        }

        return (short)sample;
    }
}
