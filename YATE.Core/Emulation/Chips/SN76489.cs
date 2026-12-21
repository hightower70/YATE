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

using System.Runtime.CompilerServices;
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

    private bool _stereoMode = false;
    private readonly sbyte[] _panning = new sbyte[NumberOfChannels]; // -127 ... 0 ... 127 (Left-Center-Right)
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
        Array.Fill(_panning, (sbyte)0);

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
        archive.Sync(ref _stereoMode);
        archive.Sync(_panning);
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
    /// Sets panning for stereo output
    /// </summary>
    /// <param name="channel">Channel index to change panning [0..3]</param>
    /// <param name="panning">Panning value [-127..127]</param>
    public void SetPanning(byte channel, sbyte panning)
    {
        _panning[channel] = panning;
    }

    /// <summary>
    /// Renders audio stream
    /// </summary>
    /// <param name="left">Left channel output sample value</param>
    /// <param name="right">Right channel output sample value</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void RenderAudioStream(ref int left, ref int right)
    {
        // update ClockCounter
        _clockCounter += _clockFrequency / ClockDivisor;
        ushort clockCycles = (ushort)(_clockCounter / _sampleRate);
        _clockCounter -= clockCycles * _sampleRate;

        // handle channels 0,1,2
        for (byte i = 0; i < 3; i++)
        {
            if (_frequency[i] == 0 || _frequency[i] == 1)
            {
                _output[i] = 1;
            }
            else
            {
                if (_counter[i] < clockCycles)
                {
                    // run clock_cycle number of sound generation cycle
                    ushort clock = clockCycles;
                    while (_counter[i] < clock)
                    {
                        // update output
                        _output[i] = (sbyte)(-_output[i]);

                        // update counter
                        clock -= _counter[i];
                        _counter[i] = _frequency[i];
                    }
                    _counter[i] -= clock;
                }
                else
                {
                    _counter[i] -= clockCycles;
                }
            }

            // calculate sample
            _sample[i] = (short)(_output[i] * _amplitude[i]);
        }

        // handle noise divisor (counter)
        byte noiseRegisterShiftCount = 0;
        {
            noiseRegisterShiftCount = 0;

            if (_noiseCounter < clockCycles)
            {
                ushort noiseDivisor = (_noiseControl & 3) switch
                {
                    0 => 2 * ClockDivisor * 16,
                    1 => 4 * ClockDivisor * 16,
                    2 => 8 * ClockDivisor * 16,
                    3 => (ushort)(_frequency[2] * ClockDivisor * 2),
                    _ => 2048
                };

                _noiseCounter = (ushort)(noiseDivisor / ClockDivisor + _noiseCounter - clockCycles);
                noiseRegisterShiftCount = 1;
            }
            else
            {
                _noiseCounter -= clockCycles;
            }
        }

        // handle noise register
        while (noiseRegisterShiftCount > 0)
        {
            // update shift register
            _noiseShiftRegister = (ushort)((_noiseShiftRegister >> 1) | (((_noiseControl & 4) != 0 ? CalculateParity(_noiseShiftRegister & _noiseTap) : _noiseShiftRegister & 1) << 15));

            noiseRegisterShiftCount--;
        }

        // update output
        _noiseOutput = (sbyte)((_noiseShiftRegister & 1) == 0 ? -1 : 1);

        // add noise output to the sample
        _sample[3] = (short)(_noiseOutput * _amplitude[3]);

        // generate sample output
        if (_stereoMode)
        {
            // stereo output

            // left channel
            int sampleSum = 0;
            for (byte i = 0; i < 4; i++)
            {
                ushort sampleWeight = (ushort)(127 - _panning[i]);
                if (sampleWeight > 254)
                    sampleWeight = 254;

                sampleSum += _sample[i] * sampleWeight / 254;
            }
            left += sampleSum;

            // right channel
            sampleSum = 0;
            for (byte i = 0; i < 4; i++)
            {
                ushort sampleWeight = (ushort)(_panning[i] + 127);
                if (sampleWeight < 0)
                    sampleWeight = 0;

                sampleSum += (short)(_sample[i] * sampleWeight / 254);
            }
            right += sampleSum;
        }
        else
        {
            // mono output
            int sampleSum = _sample[0] + _sample[1] + _sample[2] + _sample[3];

            // sum of all channel
            left += sampleSum;
            right += sampleSum;
        }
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
