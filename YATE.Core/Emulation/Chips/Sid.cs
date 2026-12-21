using YATE.Core.Emulation.States;

namespace YATE.Core.Emulation.Chips;

/// <summary>
/// Compact emulation of the MOS 6581/8580 SID sound chip (the TVC256k++ "vSID").
///
/// Three voices, each with a 24-bit phase-accumulator oscillator (triangle / sawtooth / pulse /
/// noise, plus ring modulation and hard sync) and a reSID-style ADSR envelope generator. The card
/// documents the vSID as filter-less, so the 6581 analog filter (<see cref="SidFilter"/>) is
/// disabled by default and only engaged when enabled in the card configuration. The chip is clocked
/// cycle-by-cycle and sampled at the host sample rate.
/// </summary>
public sealed class Sid : IPortableTvcState
{
    public const int RegisterCount = 32;
    private const int VoiceCount = 3;
    private const uint DefaultClock = 985337; // vSID clock in Hz (per the card documentation)
    private const uint AccumulatorMask = 0x00FFFFFF;

    // reSID envelope rate-counter periods, indexed by the 4-bit attack/decay/release value.
    private static readonly int[] RatePeriods =
    {
        9, 32, 63, 95, 149, 220, 267, 313, 392, 977, 1954, 3126, 3907, 11720, 19532, 31251
    };

    private enum EnvelopeState
    {
        Attack,
        DecaySustain,
        Release
    }

    private sealed class Voice
    {
        // oscillator
        public ushort Frequency;
        public ushort PulseWidth;   // 12 bit
        public byte Control;
        public uint Accumulator;
        public uint NoiseShift = 0x7FFFF8;
        public bool PreviousMsb;
        public bool PreviousBit19;
        public ushort WaveformOutput; // last 12-bit oscillator output (for OSC3 readback)

        // envelope
        public byte Attack;
        public byte Decay;
        public byte Sustain;
        public byte Release;
        public EnvelopeState State = EnvelopeState.Release;
        public byte Envelope;         // 0..255 (for ENV3 readback)
        public int RateCounter;
        public int RatePeriod = RatePeriods[0];
        public int ExponentialCounter;
        public int ExponentialPeriod = 1;
        public bool HoldZero = true;
        public bool Gate;
    }

    private readonly byte[] _registers = new byte[RegisterCount];
    private readonly Voice[] _voices = { new(), new(), new() };
    private readonly SidFilter _filter = new();

    private uint _clock = DefaultClock;
    private uint _sampleRate = 44_100;
    private uint _cycleAccumulator;
    private byte _volume;          // master volume 0..15
    private bool _voice3Off;       // MODE/VOL bit 7
    private bool _filterEnabled;   // config: engage the (otherwise absent) analog filter

    /// <summary>
    /// Enables the 6581 analog filter. The real vSID is filter-less, so this is off by default and
    /// exposed as a card-configuration option for nicer SID-music playback.
    /// </summary>
    public bool FilterEnabled
    {
        get => _filterEnabled;
        set
        {
            if (value && !_filterEnabled)
            {
                _filter.ResetState(); // start from silence to avoid a transient when switched on
            }

            _filterEnabled = value;
        }
    }

    public void Initialize(uint sampleRate)
    {
        _sampleRate = sampleRate == 0 ? 44_100 : sampleRate;
        _filter.SetClock(_clock);
        Reset();
    }

    public void Reset()
    {
        Array.Clear(_registers, 0, _registers.Length);
        _cycleAccumulator = 0;
        _volume = 0;
        _voice3Off = false;
        _filter.Reset();
        foreach (Voice voice in _voices)
        {
            voice.Frequency = 0;
            voice.PulseWidth = 0;
            voice.Control = 0;
            voice.Accumulator = 0;
            voice.NoiseShift = 0x7FFFF8;
            voice.PreviousMsb = false;
            voice.PreviousBit19 = false;
            voice.WaveformOutput = 0;
            voice.Attack = voice.Decay = voice.Sustain = voice.Release = 0;
            voice.State = EnvelopeState.Release;
            voice.Envelope = 0;
            voice.RateCounter = 0;
            voice.RatePeriod = RatePeriods[0];
            voice.ExponentialCounter = 0;
            voice.ExponentialPeriod = 1;
            voice.HoldZero = true;
            voice.Gate = false;
        }
    }

    public void SyncState(StateArchive archive)
    {
        archive.Sync(_registers);
        archive.Sync(ref _cycleAccumulator);
        archive.Sync(ref _volume);
        archive.Sync(ref _voice3Off);
        _filter.SyncState(archive);
        foreach (Voice voice in _voices)
        {
            archive.Sync(ref voice.Frequency);
            archive.Sync(ref voice.PulseWidth);
            archive.Sync(ref voice.Control);
            archive.Sync(ref voice.Accumulator);
            archive.Sync(ref voice.NoiseShift);
            archive.Sync(ref voice.PreviousMsb);
            archive.Sync(ref voice.PreviousBit19);
            archive.Sync(ref voice.WaveformOutput);
            archive.Sync(ref voice.Attack);
            archive.Sync(ref voice.Decay);
            archive.Sync(ref voice.Sustain);
            archive.Sync(ref voice.Release);
            archive.Sync(ref voice.State);
            archive.Sync(ref voice.Envelope);
            archive.Sync(ref voice.RateCounter);
            archive.Sync(ref voice.RatePeriod);
            archive.Sync(ref voice.ExponentialCounter);
            archive.Sync(ref voice.ExponentialPeriod);
            archive.Sync(ref voice.HoldZero);
            archive.Sync(ref voice.Gate);
        }
    }

    /// <summary>Writes a SID register (0..24). vSID keeps all registers, so writes are stored.</summary>
    public void WriteRegister(int register, byte value)
    {
        if ((uint)register >= RegisterCount)
        {
            return;
        }

        _registers[register] = value;

        if (register < 21)
        {
            Voice voice = _voices[register / 7];
            switch (register % 7)
            {
                case 0: voice.Frequency = (ushort)((voice.Frequency & 0xFF00) | value); break;
                case 1: voice.Frequency = (ushort)((voice.Frequency & 0x00FF) | (value << 8)); break;
                case 2: voice.PulseWidth = (ushort)((voice.PulseWidth & 0x0F00) | value); break;
                case 3: voice.PulseWidth = (ushort)((voice.PulseWidth & 0x00FF) | ((value & 0x0F) << 8)); break;
                case 4: WriteControl(voice, value); break;
                case 5:
                    voice.Attack = (byte)(value >> 4);
                    voice.Decay = (byte)(value & 0x0F);
                    if (voice.State == EnvelopeState.Attack)
                    {
                        voice.RatePeriod = RatePeriods[voice.Attack];
                    }
                    else if (voice.State == EnvelopeState.DecaySustain)
                    {
                        voice.RatePeriod = RatePeriods[voice.Decay];
                    }

                    break;
                case 6:
                    voice.Sustain = (byte)(value >> 4);
                    voice.Release = (byte)(value & 0x0F);
                    if (voice.State == EnvelopeState.Release)
                    {
                        voice.RatePeriod = RatePeriods[voice.Release];
                    }

                    break;
            }
        }
        else if (register == 21)
        {
            _filter.WriteFcLo(value);
        }
        else if (register == 22)
        {
            _filter.WriteFcHi(value);
        }
        else if (register == 23)
        {
            _filter.WriteResFilt(value);
        }
        else if (register == 24)
        {
            _volume = (byte)(value & 0x0F);
            _voice3Off = (value & 0x80) != 0;
            _filter.WriteModeVol(value);
        }
    }

    /// <summary>Reads back a SID register. vSID is fully readable, unlike the real SID.</summary>
    public byte ReadRegister(int register)
    {
        if ((uint)register >= RegisterCount)
        {
            return 0;
        }

        return register switch
        {
            0x1B => (byte)(_voices[2].WaveformOutput >> 4), // OSC3
            0x1C => _voices[2].Envelope,                    // ENV3
            _ => _registers[register]
        };
    }

    private static void WriteControl(Voice voice, byte value)
    {
        bool newGate = (value & 0x01) != 0;
        if (newGate && !voice.Gate)
        {
            voice.State = EnvelopeState.Attack;
            voice.RatePeriod = RatePeriods[voice.Attack];
            voice.HoldZero = false;
        }
        else if (!newGate && voice.Gate)
        {
            voice.State = EnvelopeState.Release;
            voice.RatePeriod = RatePeriods[voice.Release];
        }

        if (newGate != voice.Gate)
        {
            voice.RateCounter = 0;
            voice.ExponentialCounter = 0;
        }

        voice.Gate = newGate;
        voice.Control = value;
    }

    public void RenderAudioStream(ref int left, ref int right)
    {
        _cycleAccumulator += _clock;
        int cycles = (int)(_cycleAccumulator / _sampleRate);
        _cycleAccumulator -= (uint)cycles * _sampleRate;

        for (int i = 0; i < cycles; i++)
        {
            ClockOscillators();
            ClockEnvelopes();

            if (_filterEnabled)
            {
                // Feed the per-cycle voice outputs (centred, envelope-applied) into the filter.
                _filter.Clock(
                    (_voices[0].WaveformOutput - 2048) * _voices[0].Envelope,
                    (_voices[1].WaveformOutput - 2048) * _voices[1].Envelope,
                    (_voices[2].WaveformOutput - 2048) * _voices[2].Envelope);
            }
        }

        int sample;
        if (_filterEnabled)
        {
            // The filter's output already includes routing, voice-3 muting and the filter/non-filter mix.
            sample = _filter.Output();
        }
        else
        {
            sample = 0;
            for (int v = 0; v < VoiceCount; v++)
            {
                if (v == 2 && _voice3Off)
                {
                    continue;
                }

                Voice voice = _voices[v];
                int waveform = voice.WaveformOutput;              // 0..4095
                sample += (waveform - 2048) * voice.Envelope;     // centre and apply envelope
            }
        }

        // sample range: 3 voices * 2048 * 255 ~= ±1.56M; scale down and apply master volume. The
        // filter path uses the same 20-bit scale so switching the filter on/off keeps the level.
        int output = sample * _volume / (15 * 48);
        left += output;
        right += output;
    }

    private void ClockOscillators()
    {
        for (int v = 0; v < VoiceCount; v++)
        {
            Voice voice = _voices[v];
            bool test = (voice.Control & 0x08) != 0;

            uint previousAccumulator = voice.Accumulator;
            if (test)
            {
                voice.Accumulator = 0;
            }
            else
            {
                voice.Accumulator = (voice.Accumulator + voice.Frequency) & AccumulatorMask;
            }

            // Hard sync: reset this voice when the sync source (previous voice) MSB rises.
            if ((voice.Control & 0x02) != 0)
            {
                Voice source = _voices[(v + VoiceCount - 1) % VoiceCount];
                bool sourceMsb = (source.Accumulator & 0x800000) != 0;
                if (sourceMsb && !source.PreviousMsb)
                {
                    voice.Accumulator = 0;
                }
            }

            // Noise LFSR advances when accumulator bit 19 rises.
            bool bit19 = (voice.Accumulator & 0x080000) != 0;
            if (bit19 && !voice.PreviousBit19)
            {
                ClockNoise(voice);
            }

            voice.PreviousBit19 = bit19;
            voice.WaveformOutput = GenerateWaveform(v, voice);
            voice.PreviousMsb = (voice.Accumulator & 0x800000) != 0;
        }
    }

    private static void ClockNoise(Voice voice)
    {
        uint shift = voice.NoiseShift;
        uint bit0 = (((shift >> 22) ^ (shift >> 17)) & 0x1);
        voice.NoiseShift = ((shift << 1) | bit0) & 0x7FFFFF;
    }

    private ushort GenerateWaveform(int voiceIndex, Voice voice)
    {
        byte waveformSelect = (byte)(voice.Control & 0xF0);
        if (waveformSelect == 0)
        {
            return 0;
        }

        int output = 0x0FFF;

        // Triangle
        if ((voice.Control & 0x10) != 0)
        {
            uint msbSource = voice.Accumulator;
            if ((voice.Control & 0x04) != 0)
            {
                // ring modulation: XOR the MSB with the sync source's MSB
                Voice source = _voices[(voiceIndex + VoiceCount - 1) % VoiceCount];
                msbSource ^= source.Accumulator & 0x800000;
            }

            uint value = (msbSource & 0x800000) != 0 ? ~voice.Accumulator : voice.Accumulator;
            output &= (int)((value >> 11) & 0x0FFF);
        }

        // Sawtooth
        if ((voice.Control & 0x20) != 0)
        {
            output &= (int)(voice.Accumulator >> 12);
        }

        // Pulse
        if ((voice.Control & 0x40) != 0)
        {
            bool test = (voice.Control & 0x08) != 0;
            int pulse = test || (voice.Accumulator >> 12) >= voice.PulseWidth ? 0x0FFF : 0x0000;
            output &= pulse;
        }

        // Noise
        if ((voice.Control & 0x80) != 0)
        {
            uint shift = voice.NoiseShift;
            int noise =
                (int)(((shift & 0x400000) >> 11) |
                      ((shift & 0x100000) >> 10) |
                      ((shift & 0x010000) >> 7) |
                      ((shift & 0x002000) >> 5) |
                      ((shift & 0x000800) >> 4) |
                      ((shift & 0x000080) >> 1) |
                      ((shift & 0x000010) << 1) |
                      ((shift & 0x000004) << 2));
            output &= noise;
        }

        return (ushort)output;
    }

    private void ClockEnvelopes()
    {
        foreach (Voice voice in _voices)
        {
            if (++voice.RateCounter < voice.RatePeriod) // a new, shorter period may already be over
            {
                continue;
            }

            voice.RateCounter = 0;

            if (voice.State != EnvelopeState.Attack && ++voice.ExponentialCounter < voice.ExponentialPeriod)
            {
                continue;
            }

            voice.ExponentialCounter = 0;
            if (voice.HoldZero)
            {
                continue;
            }

            switch (voice.State)
            {
                case EnvelopeState.Attack:
                    voice.Envelope++;
                    if (voice.Envelope == 0xFF)
                    {
                        voice.State = EnvelopeState.DecaySustain;
                        voice.RatePeriod = RatePeriods[voice.Decay];
                    }

                    break;

                case EnvelopeState.DecaySustain:
                    if (voice.Envelope > voice.Sustain * 0x11)
                    {
                        voice.Envelope--;
                    }

                    break;

                case EnvelopeState.Release:
                    voice.Envelope--;
                    break;
            }

            UpdateExponentialPeriod(voice);
        }
    }

    private static void UpdateExponentialPeriod(Voice voice)
    {
        voice.ExponentialPeriod = voice.Envelope switch
        {
            0xFF => 1,
            0x5D => 2,
            0x36 => 4,
            0x1A => 8,
            0x0E => 16,
            0x06 => 30,
            0x00 => 1,
            _ => voice.ExponentialPeriod
        };

        if (voice.Envelope == 0x00)
        {
            voice.HoldZero = true;
        }
    }

    public SidDebugSnapshot CreateDebugSnapshot()
    {
        var voices = new SidVoiceSnapshot[VoiceCount];
        for (int v = 0; v < VoiceCount; v++)
        {
            Voice voice = _voices[v];
            voices[v] = new SidVoiceSnapshot(
                voice.Frequency,
                voice.PulseWidth,
                voice.Control,
                voice.Attack,
                voice.Decay,
                voice.Sustain,
                voice.Release,
                voice.Envelope,
                voice.State.ToString());
        }

        return new SidDebugSnapshot(_volume, _voice3Off, voices);
    }
}

public sealed record SidVoiceSnapshot(
    ushort Frequency,
    ushort PulseWidth,
    byte Control,
    byte Attack,
    byte Decay,
    byte Sustain,
    byte Release,
    byte Envelope,
    string EnvelopeState);

public sealed record SidDebugSnapshot(byte Volume, bool Voice3Off, SidVoiceSnapshot[] Voices);
