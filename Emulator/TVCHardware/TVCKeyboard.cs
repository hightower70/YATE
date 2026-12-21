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
// Videoton TV Computer Keyboard Emulation
///////////////////////////////////////////////////////////////////////////////
using System;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using YATECommon;
using YATECommon.Helpers;
using YATECommon.Platform;
using YATECommon.Settings;

namespace YATE.Emulator.TVCHardware
{
  /// <summary>
  /// TVC keyboard hardware emulation
  /// </summary>
  public class TVCKeyboard
  {
    #region · Constants ·

    public const int KeyboardRowCount = 16;   // Number of keyboard row in hardware
    private const int PressedKeyCount = 16;   // Number of simulataniously pressed keys handled by the system
    private const int KeyboardInjectionRate = 40; // injected string rate key/ms

    #endregion

    #region · Types ·

    /// <summary>
    /// Requested modifiers for the given key combination on the TVC keyboard hardware
    /// </summary>
    [Flags]
    private enum KeyModifiers
    {
      None = 0,

      RemoveShift = 0x0001,
      AddShift = 0x0002,
      KeepShift = 0x0004,

      RemoveCtrl = 0x0010,
      AddCtrl = 0x0020,
      KeepCtrl = 0x0040,

      RemoveAlt = 0x0100,
      AddAlt = 0x0200,
      KeepAlt = 0x0400,

      RemoveAll = RemoveShift | RemoveCtrl | RemoveAlt,
      KeepAll = KeepShift | KeepCtrl | KeepAlt
    };

    /// <summary>
    /// Storage of one mapped host key to TVC key.
    /// </summary>
    private class KeyMappingEntry
    {
      /// <summary>Host key code</summary>
      public HostKey HostKey;
      /// <summary>Host modifier code</summary>
      public HostKeyModifiers HostModifiers;

      /// <summary>TVC key row</summary>
      public int Row;
      /// <summary> TVC key column</summary>
      public int Column;
      /// <summary> TVC required modifiers</summary>
      public KeyModifiers Modifiers;

      /// <summary>
      /// Construct key mapping entry.
      /// </summary>
      /// <param name="in_host_key">Host key code</param>
      /// <param name="in_host_modifiers">Host modifier</param>
      /// <param name="in_row">TVC key row</param>
      /// <param name="in_column">TVC key column</param>
      /// <param name="in_modifiers">TVC modifiers</param>
      public KeyMappingEntry(HostKey in_host_key, HostKeyModifiers in_host_modifiers, int in_row, int in_column, KeyModifiers in_modifiers)
      {
        HostKey = in_host_key;
        HostModifiers = in_host_modifiers;

        Row = in_row;
        Column = in_column;
        Modifiers = in_modifiers;
      }

      /// <summary>
      /// Construct entry for storing host key information only (used for lookup)
      /// </summary>
      /// <param name="in_host_key">Host key code</param>
      /// <param name="in_host_modifiers">Host key modifier</param>
      public KeyMappingEntry(HostKey in_host_key, HostKeyModifiers in_host_modifiers)
      {
        HostKey = in_host_key;
        HostModifiers = in_host_modifiers;

        Row = 0;
        Column = 0;
        Modifiers = KeyModifiers.None;
      }

      /// <summary>
      /// gets has code for lookup
      /// </summary>
      /// <returns></returns>
      public override int GetHashCode()
      {
        return HashCodeHelper.Hash(HostKey.GetHashCode(), HostModifiers.GetHashCode());
      }

      /// <summary>
      /// Checks for equality of host keys.
      /// </summary>
      /// <param name="obj"></param>
      /// <returns></returns>
      public override bool Equals(object obj)
      {
        if (obj is KeyMappingEntry)
        {
          KeyMappingEntry entry = (KeyMappingEntry)obj;

          return (entry.HostKey == HostKey) && (entry.HostModifiers == HostModifiers);
        }
        else
        {
          return false;
        }
      }
    }

    /// <summary>
    /// Collection of key mappings (host->TVC)
    /// </summary>
    private class KeyMappingCollection : KeyedCollection<int, KeyMappingEntry>
    {
      /// <summary>
      /// Gets has code of the given key
      /// </summary>
      /// <param name="item"></param>
      /// <returns></returns>
      protected override int GetKeyForItem(KeyMappingEntry item)
      {
        return item.GetHashCode();
      }
    }

    #endregion

    #region · Data members ·

    // TVC hardware class
    private TVComputer m_tvc;

    // Current TVC matrix state
    private byte[] m_keyboard_matrix;

    // currently pressed host keys
    private HostKey[] m_pressed_keys;
    private HostKeyModifiers[] m_pressed_key_modifiers;

    // TVC hardware selected rows
    private int m_selected_row = 0;

    // Key mapping table (host->TVC)
    private KeyMappingCollection m_key_mapping;

    // Cached modifier keys from the key mapping table
    private KeyMappingEntry m_shift_key = null;
    private KeyMappingEntry m_ctrl_key = null;
    private KeyMappingEntry m_alt_key = null;

    // Keyboard string injection members
    private string m_keyboard_injection_string;
    private int m_keyboard_injection_pos;
    private ulong m_keyboard_injection_timestamp;
    private ulong m_keyboard_injection_rate;

    // Settings
    //private SetupInputSettings m_settings;

    // Joysticks
    public TVCJoystick JoyStick1 { get; private set; }
    public TVCJoystick JoyStick2 { get; private set; }

    public bool KeyboardDiagnosticsEnabled { get; set; }

    byte m_joystick1_state;
    byte m_joystick2_state;

    #endregion

    /// <summary>
    /// Creates TVC keyboard emulation 
    /// </summary>
    /// <param name="in_tvc">TVC hardware which owns this keyboard</param>
    public TVCKeyboard(TVComputer in_tvc)
    {
      m_tvc = in_tvc;

      // init matrix
      m_keyboard_matrix = new byte[KeyboardRowCount];
      for (int i = 0; i < m_keyboard_matrix.Length; i++)
      {
        m_keyboard_matrix[i] = 0xff;
      }
      m_joystick1_state = 0xff;
      m_joystick2_state = 0xff;

      // add port access handlers
      m_tvc.Ports.AddPortWriter(0x03, PortWrite03H);
      m_tvc.Ports.AddPortReader(0x58, PortRead58H);

      // setup injection service
      m_keyboard_injection_pos = -1;
      m_keyboard_injection_rate = m_tvc.MillisecToCPUTicks(KeyboardInjectionRate);

      // setup joystick
      JoyStick1 = new TVCJoystick();
      JoyStick2 = new TVCJoystick();

      // apply settings
      bool dummy = false;
      SettingsChanged(ref dummy);
    }

    /// <summary>
    /// TVC hardware keyboard data port reader function
    /// </summary>
    /// <param name="in_address">Address of the port</param>
    /// <param name="inout_data">Data from the port</param>
    private void PortRead58H(ushort in_address, ref byte inout_data)
    {
      // update injected keys (if injection is active)
      if (m_keyboard_injection_pos >= 0)
      {
        UpdateInjectedKeyboardMatrix();
      }

      // get matrix data
      switch (m_selected_row)
      {
        case 8:
          inout_data = (byte)(m_keyboard_matrix[m_selected_row] & m_joystick1_state);
          break;

        case 9:
          inout_data = (byte)(m_keyboard_matrix[m_selected_row] & m_joystick2_state);
          break;

        default:
          inout_data = m_keyboard_matrix[m_selected_row];
          break;
      }
    }

    /// <summary>
    /// TVC hardware keyboard row select register
    /// </summary>
    /// <param name="in_address">Address of the register</param>
    /// <param name="in_data">Row selection data</param>
    private void PortWrite03H(ushort in_address, byte in_data)
    {
      m_selected_row = in_data & 0x0f;
    }

    public void InjectKeys(string in_string_to_inject)
    {
      m_keyboard_injection_string = in_string_to_inject;
      m_keyboard_injection_pos = 0;
      m_keyboard_injection_timestamp = m_tvc.GetCPUTicks();

      // reset keyboard matrix
      for (int i = 0; i < m_keyboard_matrix.Length; i++)
      {
        m_keyboard_matrix[i] = 0xff;
      }
    }

    /// <summary>
    /// Updates keyboard/joystick state
    /// </summary>
    public void Update()
    {
      JoyStick1.Update();
      JoyStick2.Update();

      m_joystick1_state = JoyStick1.StateByte;
      m_joystick2_state = JoyStick2.StateByte;
    }

    /// <summary>
    /// Host key down event handler.
    /// </summary>
    /// <param name="in_key">Pressed key code</param>
    public void KeyDown(HostKey in_key, HostKeyModifiers in_modifiers)
    {
      // check if this key is already in the list
      bool found = false;
      for (int i = 0; i < PressedKeyCount; i++)
      {
        if (m_pressed_keys[i] == in_key)
        {
          found = true;
        }
      }

      // not found in the pressed list -> add to it
      if (!found)
      {
        int j = -1;

        // find empty slot in the pressed key array and store the pressed key
        for (int i = 0; i < PressedKeyCount; i++)
        {
          if (m_pressed_keys[i] == HostKey.None)
          {
            m_pressed_keys[i] = in_key;
            m_pressed_key_modifiers[i] = in_modifiers;
            j = i;
            break;
          }
        }

#if DEBUG_TVC_KEYBOARD
        Debug.Write("D: " + in_key.ToString() + " " + in_modifiers.ToString() + " [" + j.ToString() + "] M:");
#endif
        // update TVC keyboard
        UpdateKeyboardMatrix();
      }
    }

    /// <summary>
    /// Host key up event handler.
    /// </summary>
    /// <param name="in_key">Released Key Code</param>
    public void KeyUp(HostKey in_key, HostKeyModifiers in_modifiers)
    {
#if DEBUG_TVC_KEYBOARD
      Debug.Write("U: " + in_key.ToString() + " " + in_modifiers.ToString() + " M:");
#endif
      // delete this key from the store of the pressed key
      int i;
      for (i = 0; i < PressedKeyCount; i++)
      {
        if (m_pressed_keys[i] == in_key)
        {
          m_pressed_keys[i] = HostKey.None;
          m_pressed_key_modifiers[i] = HostKeyModifiers.None;
        }
      }

      // update TVC keyboard
      UpdateKeyboardMatrix();
    }

		/// <summary>
		/// Update TVC hardware keyboard matrix content
		/// </summary>
		private void UpdateKeyboardMatrix()
		{
			// do not update when injection is in progress
			if (m_keyboard_injection_pos >= 0)
			{
				return;
			}

			////////////////////////
			// init keyboard matrix
			byte[] keyboard_matrix = new byte[KeyboardRowCount];
			for (int i = 0; i < keyboard_matrix.Length; i++)
			{
				keyboard_matrix[i] = 0xff;
			}

			if (m_keyboard_injection_pos >= 0)
			{
				HostKey pressed_key;

				if (m_tvc.GetTicksSince(m_keyboard_injection_timestamp) > m_keyboard_injection_rate)
				{
					m_keyboard_injection_timestamp = m_tvc.GetCPUTicks();
					m_keyboard_injection_pos++;
					if (m_keyboard_injection_pos >= m_keyboard_injection_string.Length)
					{
						m_keyboard_injection_pos = -1;
					}
				}

				if (m_keyboard_injection_pos >= 0)
				{
					pressed_key = (HostKey)Enum.Parse(typeof(HostKey), m_keyboard_injection_string.Substring(m_keyboard_injection_pos, 1), true);

					KeyMappingEntry host_key_entry = new KeyMappingEntry(pressed_key, HostKeyModifiers.None, 0, 0, KeyModifiers.None);

					if (m_key_mapping.Contains(host_key_entry))
					{
						KeyMappingEntry entry = m_key_mapping[host_key_entry.GetHashCode()];

						keyboard_matrix[entry.Row] &= (byte)(~(1 << entry.Column));
					}
				}
			}
			else
			{

				/////////////////////////////////
				// Add pressed keys to the matrix
				KeyModifiers modifiers = KeyModifiers.None;

				for (int i = 0; i < PressedKeyCount; i++)
				{
					if (m_pressed_keys[i] != HostKey.None)
					{
						KeyMappingEntry host_key_entry = new KeyMappingEntry(m_pressed_keys[i], m_pressed_key_modifiers[i], 0, 0, KeyModifiers.None);

						if (m_key_mapping.Contains(host_key_entry))
						{
							KeyMappingEntry entry = m_key_mapping[host_key_entry.GetHashCode()];

							keyboard_matrix[entry.Row] &= (byte)(~(1 << entry.Column));
							modifiers |= entry.Modifiers;
              TraceKeyboardMapping("Mapped", m_pressed_keys[i], m_pressed_key_modifiers[i], entry);
						}
            else
            {
              TraceKeyboardMapping("Unmapped", m_pressed_keys[i], m_pressed_key_modifiers[i], null);
            }
					}
				}

				////////////////////
				// Handle modifiers

				// shift key
        ApplyModifierKey(keyboard_matrix, m_shift_key, modifiers, KeyModifiers.AddShift, KeyModifiers.RemoveShift);

				// Ctrl shift key
        ApplyModifierKey(keyboard_matrix, m_ctrl_key, modifiers, KeyModifiers.AddCtrl, KeyModifiers.RemoveCtrl);

				// Alt shift key
        ApplyModifierKey(keyboard_matrix, m_alt_key, modifiers, KeyModifiers.AddAlt, KeyModifiers.RemoveAlt);
			}

			////////////////////////
			// store keyboard matrix					 
			for (int i = 0; i < KeyboardRowCount; i++)
			{
				m_keyboard_matrix[i] = keyboard_matrix[i];
#if DEBUG_TVC_KEYBOARD
				Debug.Write(m_keyboard_matrix[i].ToString("x2")+" ");
#endif
			}
#if DEBUG_TVC_KEYBOARD
			Debug.WriteLine("");
#endif
		}

    private static void ApplyModifierKey(byte[] inout_keyboard_matrix, KeyMappingEntry in_modifier_key, KeyModifiers in_modifiers, KeyModifiers in_add_modifier, KeyModifiers in_remove_modifier)
    {
      if (in_modifier_key == null)
        return;

      if ((in_modifiers & in_remove_modifier) != 0)
        inout_keyboard_matrix[in_modifier_key.Row] |= (byte)(1 << in_modifier_key.Column);

      if ((in_modifiers & in_add_modifier) != 0)
        inout_keyboard_matrix[in_modifier_key.Row] &= (byte)(~(1 << in_modifier_key.Column));
    }

    private void TraceKeyboardMapping(string in_state, HostKey in_key, HostKeyModifiers in_modifiers, KeyMappingEntry in_entry)
    {
      if (!KeyboardDiagnosticsEnabled)
        return;

      if (in_entry == null)
      {
        Debug.WriteLine("TVC keyboard: " + in_state + " " + in_key + " " + in_modifiers);
      }
      else
      {
        Debug.WriteLine("TVC keyboard: " + in_state + " " + in_key + " " + in_modifiers + " -> row " + in_entry.Row + ", column " + in_entry.Column + ", modifiers " + in_entry.Modifiers);
      }
    }

		/// <summary>
		/// Updates injected key, advaces to the nxt character with the desired rate
		/// </summary>
		private void UpdateInjectedKeyboardMatrix()
		{
			// do nothing if injection is not active 
			if (m_keyboard_injection_pos < 0)
				return;

			// handle injection character rate
			if (m_tvc.GetTicksSince(m_keyboard_injection_timestamp) < m_keyboard_injection_rate)
				return;

			// update ticks
			m_keyboard_injection_timestamp = m_tvc.GetCPUTicks();

			// check for end of the string
			if (m_keyboard_injection_pos >= m_keyboard_injection_string.Length)
			{
				// reset keyboard matrix
				for (int i = 0; i < m_keyboard_matrix.Length; i++)
				{
					m_keyboard_matrix[i] = 0xff;
				}

				// exit injection mode
				m_keyboard_injection_pos = -1;
			}
			else
			{
				bool wait = false;

				while (m_keyboard_injection_pos >= 0 && m_keyboard_injection_pos < m_keyboard_injection_string.Length && !wait)
				{
					// get the next command and character to inject
					int char_pos = m_keyboard_injection_string.IndexOf(',', m_keyboard_injection_pos);

					char command;
					string key;

					if (char_pos >= 0)
					{
						command = m_keyboard_injection_string[m_keyboard_injection_pos];
						key = m_keyboard_injection_string.Substring(m_keyboard_injection_pos + 1, char_pos - m_keyboard_injection_pos - 1);
						m_keyboard_injection_pos = char_pos + 1;
					}
					else
					{
						command = m_keyboard_injection_string[m_keyboard_injection_pos];
						key = m_keyboard_injection_string.Substring(m_keyboard_injection_pos + 1);
						m_keyboard_injection_pos = m_keyboard_injection_string.Length;
					}

					// find keyboard entry for the command's key
					KeyMappingEntry key_map_entry = null;

					if (!string.IsNullOrEmpty(key))
					{
						HostKey key_code = (HostKey)Enum.Parse(typeof(HostKey), key, true);

						KeyMappingEntry host_key_entry = new KeyMappingEntry(key_code, HostKeyModifiers.None, 0, 0, KeyModifiers.None);

						if (m_key_mapping.Contains(host_key_entry))
						{
							key_map_entry = m_key_mapping[host_key_entry.GetHashCode()];
						}
					}

					// determine command
					switch (char.ToUpper(command))
					{
						// down
						case 'D':
							if (key_map_entry != null)
								m_keyboard_matrix[key_map_entry.Row] &= (byte)(~(1 << key_map_entry.Column));
							break;

						// up
						case 'U':
							if (key_map_entry != null)
								m_keyboard_matrix[key_map_entry.Row] |= (byte)(1 << key_map_entry.Column);
							break;

						// wait
						case 'W':
							wait = true;
							break;
					}
				}
			}
		}

		/// <summary>
		/// Loads key mapping from the resource text file
		/// </summary>
		/// <param name="in_resource_name">Name of the resource</param>
		public void LoadKeyMappingTableFromResource(string in_resource_name)
		{
			// load default key mapping
			var assembly = Assembly.GetExecutingAssembly();

			using (Stream stream = assembly.GetManifestResourceStream(in_resource_name))
			{
				LoadKeyMappingTable(stream);
			}
		}

		/// <summary>
		/// Loads key mappting table from text file from the specified stream
		/// </summary>
		/// <param name="in_stream">Stream conatining the key mapping text file</param>
		public void LoadKeyMappingTable(Stream in_stream)
		{
      if (in_stream == null)
        throw new InvalidDataException("Keyboard mapping resource stream is missing.");

			KeyMappingCollection key_mapping = new KeyMappingCollection();

			using (StreamReader reader = new StreamReader(in_stream))
			{
        int line_number = 0;

				while (!reader.EndOfStream)
				{
					int pos;
					string line = reader.ReadLine();
          line_number++;

					// remove spaces
					line = line.Replace(" ", "");
					line = line.Replace("\t", "");

					// remove comment
					pos = line.IndexOf(';');
					if (pos >= 0)
						line = line.Substring(0, pos);

          if (string.IsNullOrEmpty(line))
            continue;

					// create keyboard entry
					string[] fields = line.Split('|');

          if (fields.Length != 5)
            throw new InvalidDataException("Invalid keyboard mapping at line " + line_number + ": expected 5 fields.");

          HostKey host_key;
          if (!Enum.TryParse(fields[0], true, out host_key))
            throw new InvalidDataException("Invalid keyboard mapping at line " + line_number + ": unknown host key '" + fields[0] + "'.");

          HostKeyModifiers modifier_keys;
          if (!Enum.TryParse(fields[1], true, out modifier_keys))
            throw new InvalidDataException("Invalid keyboard mapping at line " + line_number + ": unknown host modifiers '" + fields[1] + "'.");

          int row;
          if (!int.TryParse(fields[2], out row) || row < 0 || row >= KeyboardRowCount)
            throw new InvalidDataException("Invalid keyboard mapping at line " + line_number + ": row must be between 0 and " + (KeyboardRowCount - 1) + ".");

          int col;
          if (!int.TryParse(fields[3], out col) || col < 0 || col > 7)
            throw new InvalidDataException("Invalid keyboard mapping at line " + line_number + ": column must be between 0 and 7.");

          KeyModifiers key_modifiers;
          if (!Enum.TryParse(fields[4], true, out key_modifiers))
            throw new InvalidDataException("Invalid keyboard mapping at line " + line_number + ": unknown TVC modifiers '" + fields[4] + "'.");

          AddKeyMappingEntry(key_mapping, host_key, modifier_keys, row, col, key_modifiers, line_number);

            // Add Shift + key
						if (key_modifiers.HasFlag(KeyModifiers.KeepShift))
						{
							AddKeyMappingEntry(key_mapping, host_key, modifier_keys | HostKeyModifiers.Shift, row, col, key_modifiers, line_number);
						}

            // Add Ctrl + key
            if (key_modifiers.HasFlag(KeyModifiers.KeepCtrl))
            {
              AddKeyMappingEntry(key_mapping, host_key, modifier_keys | HostKeyModifiers.Control, row, col, key_modifiers, line_number);
            }

            // Add Alt + key
            if (key_modifiers.HasFlag(KeyModifiers.KeepAlt))
            {
              AddKeyMappingEntry(key_mapping, host_key, modifier_keys | HostKeyModifiers.Alt, row, col, key_modifiers, line_number);
            }
        }
			}

			// cache control keys
			m_shift_key = null;
			m_ctrl_key = null;
			m_alt_key = null;

			KeyMappingEntry shift_key = new KeyMappingEntry(HostKey.LeftShift, HostKeyModifiers.Shift);
			if (key_mapping.Contains(shift_key))
				m_shift_key = key_mapping[shift_key.GetHashCode()];

			KeyMappingEntry ctrl_key = new KeyMappingEntry(HostKey.LeftCtrl, HostKeyModifiers.Control);
			if (key_mapping.Contains(ctrl_key))
				m_ctrl_key = key_mapping[ctrl_key.GetHashCode()];

			KeyMappingEntry alt_key = new KeyMappingEntry(HostKey.LeftAlt, HostKeyModifiers.Alt);
			if (key_mapping.Contains(alt_key))
				m_alt_key = key_mapping[alt_key.GetHashCode()];

			m_key_mapping = key_mapping;
		}

    private static void AddKeyMappingEntry(KeyMappingCollection in_key_mapping, HostKey in_host_key, HostKeyModifiers in_host_modifiers, int in_row, int in_col, KeyModifiers in_key_modifiers, int in_line_number)
    {
      KeyMappingEntry entry = new KeyMappingEntry(in_host_key, in_host_modifiers, in_row, in_col, in_key_modifiers);

      if (in_key_mapping.Contains(entry))
      {
        KeyMappingEntry existing_entry = in_key_mapping[entry.GetHashCode()];
        throw new InvalidDataException("Duplicate keyboard mapping at line " + in_line_number + ": " + in_host_key + " with " + in_host_modifiers + " is already mapped to row " + existing_entry.Row + ", column " + existing_entry.Column + ".");
      }

      in_key_mapping.Add(entry);
    }

    public void SettingsChanged(ref bool in_restart_tvc)
    {
      SetupInputSettings settings = SettingsFile.Default.GetSettings<SetupInputSettings>();

      // create key mapping table
      LoadKeyMappingTableFromResource("YATE.Resources.DefaultKeyMapping.txt");

      // Joystick1 init
      JoyStick1.SetSettings(settings.Joystick1);
      JoyStick2.SetSettings(settings.Joystick2);

      // clear pressed key table
      m_pressed_keys = new HostKey[PressedKeyCount];
      m_pressed_key_modifiers = new HostKeyModifiers[PressedKeyCount];
      for (int i = 0; i < PressedKeyCount; i++)
      {
        m_pressed_keys[i] = HostKey.None;
        m_pressed_key_modifiers[i] = HostKeyModifiers.None;
      }
    }
	}
}
