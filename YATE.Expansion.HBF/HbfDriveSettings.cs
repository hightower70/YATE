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
// Floppy drive settings
///////////////////////////////////////////////////////////////////////////////
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace YATE.Expansion.HBF
{
  public sealed class HbfDriveSettings : INotifyPropertyChanged
  {
    private int m_emulation_mode;
    private string m_disk_image_file = string.Empty;
    private string m_upm_folder = string.Empty;
    private string m_fat_folder = string.Empty;
    private bool m_write_protected;

    public static string[] DiskEmulationModes { get; } = new string[]
    {
      "No disk",
      "Disk image file",
      "UPM virtual folder",
      "VT-DOS virtual folder",
      "VT-DOS image editor",
      "UPM image editor"
    };

    /// <summary>
    /// Binary disk image 
    /// </summary>
    public string DiskImageFile { get { return m_disk_image_file; } set { m_disk_image_file = value; OnPropertyChanged(); } }
    
    /// <summary>
    /// UPM disk files folder
    /// </summary>
    public string UPMFolder { get { return m_upm_folder; } set { m_upm_folder = value; OnPropertyChanged(); } }

    /// <summary>
    /// FAT disk files folders
    /// </summary>
    public string FATFolder { get { return m_fat_folder; } set { m_fat_folder = value; OnPropertyChanged(); } }

    /// <summary>
    /// Disk emulation mode setting
    /// </summary>
    public int EmulationMode { get { return m_emulation_mode; } set { m_emulation_mode = value; OnPropertyChanged(); } }

    /// <summary>
    /// The TVC must not write to the disk image
    /// </summary>
    public bool WriteProtected { get { return m_write_protected; } set { m_write_protected = value; OnPropertyChanged(); } }

    /// <summary>
    /// Sets default values
    /// </summary>
    public void SetDefaultValues()
    {
      m_emulation_mode = 0;

      DiskImageFile = "";
      UPMFolder = "";
      FATFolder = "";
      WriteProtected = false;
    }

    #region · INotifyPropertyChanged Members ·

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
      PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }

    #endregion
  }
}



