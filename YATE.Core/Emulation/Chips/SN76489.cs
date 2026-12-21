///////////////////////////////////////////////////////////////////////////////
// Copyright (c) 2019-2025 Laszlo Arvai. All rights reserved.
//
// This library is free software; you can redistribute it and/or modify it 
// under the terms of the GNU Lesser General Public License as published
// by the Free Software Foundation; either version 2.1 of the License, 
// or (at your option) any later version.
//
// This library is distributed in the hope that it will be useful,
// but WITHOUT ANY WARRANTY; without even the implied warranty of
// MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the GNU
// Lesser General Public License for more details.
//
// You should have received a copy of the GNU Lesser General Public
// License along with this library; if not, write to the Free Software
// Foundation, Inc., 51 Franklin Street, Fifth Floor, Boston,
// MA 02110-1301  USA
///////////////////////////////////////////////////////////////////////////////
// File description
// ----------------
// SN76489 Sound Chip Emulation
///////////////////////////////////////////////////////////////////////////////

using YATE.Core.Emulation.Debug;
using YATE.Core.Emulation.States;

namespace YATE.Core.Emulation.Chips;

/// <summary>
/// SN76489 Sound Chip Emulation Class
/// </summary>
public sealed class SN76489 : IPortableTvcState
{
    #region · Constants ·
    private const int ClockDivisor = 16;
    private const int NoiseInitialState = 0x800;
    private const int NoiseDefaultTap = 0x0009;
    private const int NumberOfRegisters = 8;
    private const int NumberOfChannels = 4;
    private const int NumberOfToneChannels = 3;

    // Amplitude table with 2db steps. Max amplitude is 8000
    private readonly ushort[] _amplitudeTable = { 8000, 6355, 5048, 4009, 3185, 2530, 2010, 1596, 1268, 1007, 800, 635, 505, 401, 318, 0 };

    #endregion

    #region · Data members ·
    private uint _clockFrequency;
    private uint _clockCounter;
    private uint _sampleRate;

    private byte _registerIndex;
    private readonly ushort[] _registers = new ushort[NumberOfRegisters];

    private readonly ushort[] _frequency = new ushort[NumberOfToneChannels];
    private readonly ushort[] _counter = new ushort[NumberOfToneChannels];
    private readonly sbyte[] _output = new sbyte[NumberOfToneChannels];

    private readonly ushort[] _amplitude = new ushort[NumberOfChannels];

    private byte _noiseControl;
    private ushort _noiseCounter;
    private sbyte _noiseOutput;
    private ushort _noiseShiftRegister;
    private ushort _noiseTap;

    private readonly short[] _sample = new short[NumberOfChannels];

    private readonly StepSynthesizer _synthesizer = new();
    #endregion

    #region · Public members ·

    /// <summary>
    /// Initializes sound chip
    /// </summary>
    /// <param name="sampleRate">Sample rate in Hz</param>
    /// <param name="clockFrequency">Clock frequency in Hz</param>
    public void Initialize(uint sampleRate, uint clockFrequency)
    {
        _sampleRate = sampleRate;
        _clockFrequency = clockFrequency;
        Reset();
    }

    /// <summary>
    /// Resets SN76489
    /// </summary>
    public void Reset()
    {
        _clockCounter = 0;

        // reset registers
        Array.Fill(_registers, (ushort)0);
        Array.Fill(_frequency, (ushort)0);
        Array.Fill(_counter, (ushort)0);
        Array.Fill(_output, (sbyte)1);
        Array.Fill(_amplitude, (ushort)0);

        _noiseShiftRegister = NoiseInitialState;
        _noiseOutput = (sbyte)(_noiseShiftRegister & 1);
        _noiseTap = NoiseDefaultTap;
        _noiseControl = 0;
        _noiseCounter = 0;
    }

    public void SyncState(StateArchive archive)
    {
        archive.Sync(ref _clockCounter);
        archive.Sync(ref _registerIndex);
        archive.Sync(_registers);
        archive.Sync(_frequency);
        archive.Sync(_counter);
        archive.Sync(_output);
        archive.Sync(_amplitude);
        archive.Sync(ref _noiseControl);
        archive.Sync(ref _noiseCounter);
        archive.Sync(ref _noiseOutput);
        archive.Sync(ref _noiseShiftRegister);
        archive.Sync(ref _noiseTap);
        archive.Sync(_sample);
        archive.Sync(false); // there was a stereo mode,
        archive.Sync(new sbyte[NumberOfChannels]); // which no card used
        _synthesizer.SyncState(archive);
    }

    /// <summary>
    /// Writes SN76489 Register
    /// </summary>
    /// <param name="data">Data to write into the register</param>
    public void WriteRegister(byte data)
    {
        byte registerIndex;

        // determine register value
        if ((data & 0x80) != 0)
        {
            registerIndex = _registerIndex = (byte)((data >> 4) & 0x07);
            _registers[registerIndex] = (ushort)((_registers[registerIndex] & 0x03f0) | (data & 0x0f));
        }
        else
        {
            registerIndex = _registerIndex;
            _registers[registerIndex] = (ushort)((_registers[registerIndex] & 0x000f) | ((data & 0x3f) << 4));
        }

        // update register
        switch (registerIndex)
        {
            case 0: // tone 0: frequency
            case 2: // tone 1: frequency
            case 4: // tone 2: frequency
                _frequency[registerIndex / 2] = _registers[registerIndex];
                break;

            case 1: // tone 0: attenuation
            case 3: // tone 1: attenuation
            case 5: // tone 2: attenuation
            case 7: // Noise attenuation 
                _amplitude[registerIndex / 2] = _amplitudeTable[data & 0x0f];
                break;

            case 6: // Noise control register
                _noiseControl = (byte)(data & 0x07);          // set noise register
                _noiseShiftRegister = NoiseInitialState;       // reset shift register
                _noiseOutput = (sbyte)(_noiseShiftRegister & 1);  // set output
                break;
        }
    }

    /// <summary>
    /// Renders audio stream
    /// </summary>
    /// <param name="left">Left channel output sample value</param>
    /// <param name="right">Right channel output sample value</param>
    public void RenderAudioStream(ref int left, ref int right)
    {
        // update ClockCounter
        uint clock = _clockFrequency / ClockDivisor;
        uint before = _clockCounter;
        _clockCounter += clock;
        int clockCycles = (int)(_clockCounter / _sampleRate);
        _clockCounter -= (uint)clockCycles * _sampleRate;

        // handle channels 0,1,2
        for (int i = 0; i < NumberOfToneChannels; i++)
        {
            if (_frequency[i] <= 1)
            {
                _output[i] = 1;
                SetSample(i, _amplitude[i], 0);
                continue;
            }

            SetSample(i, _output[i] * _amplitude[i], 0);
            int remaining = clockCycles;
            while (_counter[i] <= remaining)
            {
                remaining -= _counter[i];
                _counter[i] = _frequency[i];
                _output[i] = (sbyte)(-_output[i]);
                SetSample(i, _output[i] * _amplitude[i], GetPhase(clockCycles - remaining));
            }

            _counter[i] -= (ushort)remaining;
        }

        // handle noise
        SetSample(3, _noiseOutput * _amplitude[3], 0);
        int noiseRemaining = clockCycles;
        while (_noiseCounter <= noiseRemaining)
        {
            noiseRemaining -= _noiseCounter;
            _noiseCounter = (_noiseControl & 3) switch
            {
                0 => 2 * 16,
                1 => 4 * 16,
                2 => 8 * 16,
                _ => (ushort)Math.Max(1, _frequency[2] * 2)
            };

            // update shift register
            _noiseShiftRegister = (ushort)((_noiseShiftRegister >> 1) | (((_noiseControl & 4) != 0 ? CalculateParity(_noiseShiftRegister & _noiseTap) : _noiseShiftRegister & 1) << 15));
            _noiseOutput = (sbyte)((_noiseShiftRegister & 1) == 0 ? -1 : 1);
            SetSample(3, _noiseOutput * _amplitude[3], GetPhase(clockCycles - noiseRemaining));
        }

        _noiseCounter -= (ushort)noiseRemaining;

        int sample = _synthesizer.NextSample();
        left += sample;
        right += sample;

        int GetPhase(int cycles) => StepSynthesizer.GetPhase((long)cycles * _sampleRate - before, clock);
    }

    private void SetSample(int channel, int value, int phase)
    {
        _synthesizer.AddStep(value - _sample[channel], phase);
        _sample[channel] = (short)value;
    }

    /// <summary>
    /// Creates a snapshot for diagnostics and UI inspection.
    /// </summary>
    public SN76489DebugSnapshot CreateDebugSnapshot()
    {
        return new SN76489DebugSnapshot(
            _registerIndex,
            (ushort[])_registers.Clone(),
            (ushort[])_frequency.Clone(),
            (ushort[])_counter.Clone(),
            (ushort[])_amplitude.Clone(),
            _noiseControl,
            _noiseCounter,
            (short[])_sample.Clone());
    }

    /// <summary>
    /// Calculates parity of a ushort for noise generation
    /// </summary>
    /// <param name="value"></param>
    /// <returns></returns>
    private static ushort CalculateParity(int value)
    {
        uint v = (uint)value;

        v ^= v >> 8;
        v ^= v >> 4;
        v ^= v >> 2;
        v ^= v >> 1;

        return (ushort)(v & 1);
    }

    #endregion
}
