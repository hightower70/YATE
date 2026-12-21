///////////////////////////////////////////////////////////////////////////////
// Copyright (c) 2019 Laszlo Arvai. All rights reserved.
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
// Videoton TV Computer Tape Interface Emulation
///////////////////////////////////////////////////////////////////////////////

using CustomControls;
using YATE.Emulator.Files;

namespace YATE.Emulator.TVCHardware
{
  /// <summary>
  /// Tape hardware emulation
  /// </summary>
  public class TVCTape
  {
    private const int ReadSampleThreshold = 16;


    private TVComputer m_tvc;
    private TapeWavFile m_tape1_wav;
    private TapeWavFile m_tape2_wav;
    private int m_selected_tape;
    private ulong m_timestamp;
    private bool m_read_state;
    private ulong m_sample_timing;

    /// <summary>
    /// Default constructor
    /// </summary>
    /// <param name="in_tvc"></param>
    public TVCTape(TVComputer in_tvc)
    {
      m_tvc = in_tvc;
      m_tape1_wav = new TapeWavFile();
      m_tape2_wav = new TapeWavFile();
      m_selected_tape = 0;
      m_timestamp = 0;
      m_read_state = false;

      // add port access handlers
      m_tvc.Ports.AddPortWriter(0x05, PortWrite05H);
      m_tvc.Ports.AddPortWriter(0x50, PortWrite50H);
      m_tvc.Ports.AddPortReader(0x59, PortRead59H);
    }

    /// <summary>          
    /// Name of the Tape 1 file
    /// </summary>
    public string Tape1FileName { get; set; }

    /// <summary>          
    /// Name of the Tape 2 file
    /// </summary>
    public string Tape2FileName { get; set; }


    /// <summary>
    /// Rewinds tape 1 file to the beginning
    /// </summary>
    public void Tape1Rewind()
    {
      m_tape1_wav.Rewind();
    }

    /// <summary>
    /// Rewinds tape 2 file to the beginning
    /// </summary>
    public void Tape2Rewind()
    {
      m_tape2_wav.Rewind();
    }

    // PORT 05H
    // ========
    //
    // +-------+-------+-------+-------+-------+-------+-------+-------+
    // |                   M O T O R  C O N T R O L                    |
    // +---7---+---6---+---5---+---4---+---3---+---2---+---1---+---0---+
    // |   M1  |   M0  |   +   |   +   |   +   |   +   |   +   |   +   |
    // +-------+-------+-------+-------+-------+-------+-------+-------+
    private void PortWrite05H(ushort in_address, byte in_data)
    {
      // select tape
      if ((in_data & 0x40) != 0)
      {
        m_selected_tape = 1;
        m_timestamp = m_tvc.GetCPUTicks();
        m_sample_timing = 0;
        m_tape1_wav.FileName = Tape1FileName;
      }
      else
      {
        if ((in_data & 0x80) != 0)
        {
          m_selected_tape = 2;
          m_timestamp = m_tvc.GetCPUTicks();
          m_sample_timing = 0;
          m_tape2_wav.FileName = Tape2FileName;
        }
      }

      // deselect tape
      if (m_selected_tape == 1 && (in_data & 0x40) == 0)
      {
        m_selected_tape = 0;
        m_tape1_wav.Close();
      }

      if (m_selected_tape == 2 && (in_data & 0x80) == 0)
      {
        m_selected_tape = 0;
        m_tape2_wav.Close();
      }
    }

    // PORT 50H
    // ========
    //
    // +-------+-------+-------+-------+-------+-------+-------+-------+
    // |                   T A P E  D A T A  O U T                     |
    // +---7---+---6---+---5---+---4---+---3---+---2---+---1---+---0---+
    // |   -   |   -   |   -   |   -   |   -   |   -   |   -   |   -   |
    // +-------+-------+-------+-------+-------+-------+-------+-------+
    private void PortWrite50H(ushort in_address, byte in_data)
    {

    }

    // PORT 59H
    // ========
    //
    // +-------+-------+-------+-------+-------+-------+-------+-------+
    // |         P R I N T E R  A N D  T A P E  I N                    |
    // +---7---+---6---+---5---+---4---+---3---+---2---+---1---+---0---+
    // |   +   |   +   | ECIN  |   +   |   +   |   +   |   +   |   +   |
    // +-------+-------+-------+-------+-------+-------+-------+-------+
    private void PortRead59H(ushort in_address, ref byte inout_data)
    {
      TapeWavFile tape_file;
      int sample;

      // select wav file
      switch (m_selected_tape)
      {
        case 1:
          tape_file = m_tape1_wav;
          break;

        case 2:
          tape_file = m_tape2_wav;
          break;

        default:
          tape_file = null;
          return;
      }

      // read samples
      if (tape_file != null)
      {
        ulong delta_t_cycle = m_tvc.GetTicksSince(m_timestamp);

        m_sample_timing += delta_t_cycle * (ulong)tape_file.SampleRate;

        while (m_sample_timing > (ulong)m_tvc.CPUClock)
        {
          m_sample_timing -= (ulong)m_tvc.CPUClock;

          // read sample
          sample = tape_file.ReadSample();

          // apply threshold
          CompareSample(sample);
        }

        m_timestamp = m_tvc.GetCPUTicks();
      }

      // set output bit
      inout_data = (byte)((inout_data & ~0x20) | ((m_read_state) ? 0x20 : 0x00));
    }

    /// <summary>
    /// Compare sample values to a threshold and sets read value
    /// </summary>
    /// <param name="in_sample"></param>
    private void CompareSample(int in_sample)
    {
      // apply threshold
      if (!m_read_state && in_sample > ReadSampleThreshold)
      {
         m_read_state = true;
      }

      if (m_read_state && in_sample < -ReadSampleThreshold)
      {
        m_read_state = false;
      }
    }
  }
}
