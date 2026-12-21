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
// Tape Emulation Manager, UI controller
///////////////////////////////////////////////////////////////////////////////
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using YATE.Forms;
using YATE.Settings;
using YATECommon;
using YATECommon.Settings;
using System.Windows;
using YATE.Emulator.TVCHardware;

namespace YATE.Managers
{
  public class TapeManager : ITapeManager, INotifyPropertyChanged
  {
    private ExecutionManager m_execution_manager;
    private MainWindow m_main_window;
    private string m_tape1_file_remove_menu_text;
    private string m_tape2_file_remove_menu_text;

    /// <summary>
    /// Tape 1 file close menu item text to bind menuitem
    /// </summary>
    public string RemoveTape1FileMenuItemText
    {
      get { return m_tape1_file_remove_menu_text; }
      set { m_tape1_file_remove_menu_text = value; OnPropertyChanged("RemoveTape1FileMenuItemText"); }
    }

    /// <summary>
    /// Tape 2 file close menu item text to bind menuitem
    /// </summary>
    public string RemoveTape2FileMenuItemText
    {
      get { return m_tape2_file_remove_menu_text; }
      set { m_tape2_file_remove_menu_text = value; OnPropertyChanged("RemoveTape2FileMenuItemText"); }
    }

    /// <summary>
    /// Initializes Printer Manager class
    /// </summary>
    /// <param name="in_main_window">Main window reference</param>
    /// <param name="in_execution_control">Execution manager reference</param>
    public void Initialize(MainWindow in_main_window, ExecutionManager in_execution_control)
    {
      m_main_window = in_main_window;
      m_execution_manager = in_execution_control;

      // Get tape file names
      TapeSettings settings = SettingsFile.Default.GetSettings<TapeSettings>();

      // set tape 1 filename
      if(settings.IsTape1Assigned && !string.IsNullOrEmpty(settings.Tape1FileName))
      {
        SetTape1FileCloseMenuItemText(settings.Tape1FileName);
        m_execution_manager.TVC.Tape.Tape1FileName = settings.Tape1FileName;
      }
      else
      {
        SetTape1FileCloseMenuItemText(string.Empty);
        m_execution_manager.TVC.Tape.Tape1FileName = string.Empty;
      }

      // set tape 2 filename
      if (settings.IsTape2Assigned && !string.IsNullOrEmpty(settings.Tape2FileName))
      {
        SetTape2FileCloseMenuItemText(settings.Tape2FileName);
        m_execution_manager.TVC.Tape.Tape2FileName = settings.Tape2FileName;
      }
      else
      {
        SetTape2FileCloseMenuItemText(string.Empty);
        m_execution_manager.TVC.Tape.Tape2FileName = string.Empty;
      }
    }

    /// <summary>
    /// Enabled Tape 1 file
    /// </summary>
    public void OnTape1Assigned()
    {
      Microsoft.Win32.SaveFileDialog dlg = new Microsoft.Win32.SaveFileDialog
      {
        DefaultExt = ".wav",
        Filter = "Wave file (*.wav)|*.WAV|Tape file (*.ttp)|*TTP|All files (*.*)|*.*"
      };

      // Get tape 1 file folder
      TapeSettings settings = SettingsFile.Default.GetSettings<TapeSettings>();

      if (settings != null && !string.IsNullOrEmpty(settings.Tape1FileName))
      {
        dlg.InitialDirectory = Path.GetDirectoryName(settings.Tape1FileName);
        dlg.FileName = Path.GetFileName(settings.Tape1FileName);
      }

      // Show open file dialog box
      bool? result = null;
      result = dlg.ShowDialog();

      // Process open file dialog box results
      if (result == true)
      {
        string file_name = dlg.FileName;

        m_execution_manager.TVC.Tape.Tape1FileName = file_name;

        SetTape1FileCloseMenuItemText(file_name);

        // save cartidge file name
        settings.IsTape1Assigned = true;
        settings.Tape1FileName = file_name;
        SettingsFile.Default.SetSettings(settings);
        SettingsFile.Default.Save();
      }
    }

    /// <summary>
    /// Enabled Tape 2 file
    /// </summary>
    public void OnTape2Assigned()
    {
      Microsoft.Win32.SaveFileDialog dlg = new Microsoft.Win32.SaveFileDialog
      {
        DefaultExt = ".wav",
        Filter = "Wave file (*.wav)|*.WAV|Tape file (*.ttp)|*TTP|All files (*.*)|*.*"
      };

      // Get tape 1 file folder
      TapeSettings settings = SettingsFile.Default.GetSettings<TapeSettings>();

      if (settings != null && !string.IsNullOrEmpty(settings.Tape1FileName))
      {
        dlg.InitialDirectory = Path.GetDirectoryName(settings.Tape1FileName);
        dlg.FileName = Path.GetFileName(settings.Tape1FileName);
      }

      // Show open file dialog box
      bool? result = null;
      result = dlg.ShowDialog();

      // Process open file dialog box results
      if (result == true)
      {
        string file_name = dlg.FileName;

        m_execution_manager.TVC.Tape.Tape1FileName = file_name;

        SetTape1FileCloseMenuItemText(file_name);

        // save cartidge file name
        settings.IsTape1Assigned = true;
        settings.Tape1FileName = file_name;
        SettingsFile.Default.SetSettings(settings);
        SettingsFile.Default.Save();
      }
    }

    /// <summary>
    /// Closes Tape 1 file
    /// </summary>
    public void OnTape1Close()
    {
      m_execution_manager.TVC.Tape.Tape1FileName = null;
      SetTape1FileCloseMenuItemText(string.Empty);

      TapeSettings settings = SettingsFile.Default.GetSettings<TapeSettings>();

      settings.IsTape1Assigned = false;
      SettingsFile.Default.SetSettings(settings);
      SettingsFile.Default.Save();
    }

    /// <summary>
    /// Closes Tape 1 file
    /// </summary>
    public void OnTape2Close()
    {
      m_execution_manager.TVC.Tape.Tape2FileName = null;
      SetTape2FileCloseMenuItemText(string.Empty);

      TapeSettings settings = SettingsFile.Default.GetSettings<TapeSettings>();

      settings.IsTape2Assigned = false;
      SettingsFile.Default.SetSettings(settings);
      SettingsFile.Default.Save();
    }

    /// <summary>
    /// Rewinds tape 1 file
    /// </summary>
    public void OnTape1Rewind()
    {
      m_execution_manager.TVC.Tape.Tape1Rewind();
    }

    /// <summary>
    /// Rewinds tape 2 file
    /// </summary>
    public void OnTape2Rewind()
    {
      m_execution_manager.TVC.Tape.Tape2Rewind();
    }

    /// <summary>
    /// Sets 'Tape 1 Close' menu item text
    /// </summary>
    /// <param name="in_tape1_file_name"></param>
    private void SetTape1FileCloseMenuItemText(string in_tape1_file_name)
    {
      if (string.IsNullOrEmpty(in_tape1_file_name))
        RemoveTape1FileMenuItemText = (string)Application.Current.FindResource("srCloseTape1FileMenu");
      else
        RemoveTape1FileMenuItemText = string.Format((string)Application.Current.FindResource("srCloseTape1FileMenuParam"), Path.GetFileName(in_tape1_file_name));
    }

    /// <summary>
    /// Sets 'Tape 2 Close' menu item text
    /// </summary>
    /// <param name="in_tape2_file_name"></param>
    private void SetTape2FileCloseMenuItemText(string in_tape2_file_name)
    {
      if (string.IsNullOrEmpty(in_tape2_file_name))
        RemoveTape2FileMenuItemText = (string)Application.Current.FindResource("srCloseTape2FileMenu");
      else
        RemoveTape2FileMenuItemText = string.Format((string)Application.Current.FindResource("srCloseTape2FileMenuParam"), Path.GetFileName(in_tape2_file_name));
    }


    #region · INotifyPropertyChanged Members ·

    public event PropertyChangedEventHandler PropertyChanged;

    protected virtual void OnPropertyChanged([CallerMemberName] string propertyName = null)
    {
      PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }

    #endregion
  }
}
