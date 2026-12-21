///////////////////////////////////////////////////////////////////////////////
// Copyright (c) 2019-2023 Laszlo Arvai. All rights reserved.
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
// Tape emulation settings
///////////////////////////////////////////////////////////////////////////////
using YATECommon.Settings;

namespace YATE.Settings
{
  internal class TapeSettings : SettingsBase
  {
    /// <summary>
    /// Tape 1 file name
    /// </summary>
    public string Tape1FileName { get; set; }

    /// <summary>
    /// True if Tape 1 filename is assigned
    /// </summary>
    public bool IsTape1Assigned { get; set; }

    /// <summary>
    /// Tape 1 file name
    /// </summary>
    public string Tape2FileName { get; set; }

    /// <summary>
    /// True if Tape 1 filename is assigned
    /// </summary>
    public bool IsTape2Assigned { get; set; }

    /// <summary>
    /// Default constructor
    /// </summary>
    public TapeSettings() : base(SettingsCategory.Emulator, "Tape")
    {
      SetDefaultValues();
    }

    /// <summary>
    /// Sets values to default
    /// </summary>
    override public void SetDefaultValues()
    {
      Tape1FileName = string.Empty;
      IsTape1Assigned = false;
      Tape2FileName = string.Empty;
      IsTape2Assigned = false;
    }
  }
}
