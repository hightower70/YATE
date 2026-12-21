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
// Printer capture settings
///////////////////////////////////////////////////////////////////////////////
using YATECommon.Settings;

namespace YATE.Settings
{
  internal class PrinterSettings : SettingsBase
  {
    /// <summary>
    /// Printer capture file name
    /// </summary>
    public string PrinterCaptureFileName { get; set; }

    /// <summary>
    /// True if capture is enabled
    /// </summary>
    public bool IsPrinterCaptureEnabled { get; set; }

    /// <summary>
    /// Default constructor
    /// </summary>
    public PrinterSettings() : base(SettingsCategory.Emulator, "PrinterCapture")
    {
      SetDefaultValues();
    }

    /// <summary>
    /// Sets values to default
    /// </summary>
    override public void SetDefaultValues()
    {
      PrinterCaptureFileName = "";
      IsPrinterCaptureEnabled = false;
    }
  }
}
