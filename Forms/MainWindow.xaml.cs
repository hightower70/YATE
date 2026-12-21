using CustomControls;
using System.Windows;
using YATE.Managers;
using YATE.Dialogs;
using YATE.Drivers;
using YATE.Emulator.Files;
using YATE.Emulator.TVCHardware;
using YATE.Settings;
using YATECommon.Expansions;
using YATECommon.Settings;
using YATECommon;
using System.Windows.Input;
using Forms;
using System.Globalization;
using System.Linq;
using System.Windows.Controls;
using System.Windows.Data;
using YATE.Platform;
using YATECommon.Platform;

namespace YATE.Forms
{
  /// <summary>
  /// Interaction logic for MainWindow.xaml
  /// </summary>
  public partial class MainWindow : Window
  {
    private IHostVideoSink m_video_sink;

    public ExecutionManager ExecutionControl { get { return (ExecutionManager)TVCManagers.Default.ExecutionManager; } }
    public BreakpointManager BreakpointControl { get { return (BreakpointManager)TVCManagers.Default.BreakpointManager; } }
    public TVCCartridgeManager CartridgeControl { get { return (TVCCartridgeManager)TVCManagers.Default.CartridgeManager; } }
    public PrinterManager PrinterControl { get { return (PrinterManager)TVCManagers.Default.PrinterManager; } }
    public TapeManager TapeControl { get { return (TapeManager)TVCManagers.Default.TapeManager; } }

    private KeyboardHook m_keyboard_hook;

    public IndexedWindowManager m_hex_edit_window_manager = new IndexedWindowManager();
    public IndexedWindowManager m_disassembly_list_view_window_manager = new IndexedWindowManager();

    public MainWindow()
    {
      CreateManagers();

      // create keyboard hook (for Ctrl-ESC)
      m_keyboard_hook = new KeyboardHook();
      m_keyboard_hook.OnKeyDown = HookKeyDown;
      m_keyboard_hook.OnKeyUp = HookKeyUp;

      // setup data context for data binding
      DataContext = this;

      InitializeComponent();

      m_video_sink = new WpfVideoSink(iDisplay);
      ExecutionControl.TVC.Video.FrameReady += FrameReady;
    }

    private void CreateManagers()
    {
      // load config file and get settings
      SettingsFile.Default.Load();

      TVCManagers.Default.SetMainWindow(this);

      // Debug manager
      TVCManagers.Default.SetDebugManager(new DebugManager());

      // Breakpoint manager
      TVCManagers.Default.SetBreakpointManager(new BreakpointManager());

      // Create Cartridge contol
      TVCManagers.Default.SetCartridgeManager(new TVCCartridgeManager());

      // setup execution manager
      ExecutionManager execution_manager = new ExecutionManager();
      TVCManagers.Default.SetExecutionManager(execution_manager);

      // Create Audio manager
      TVCManagers.Default.SetAudioManager(new AudioManager(execution_manager));

      // Intialize execution manager
      TVCManagers.Default.ExecutionManager.Initialize(TVCManagers.Default.AudioManager);

      // Printer Manager
      TVCManagers.Default.SetPrinterManager(new PrinterManager());

      // Tape manager
      TVCManagers.Default.SetTapeManager(new TapeManager());
    }


    private void Window_Loaded(object sender, RoutedEventArgs e)
    {
      SetupInputSettings input_settings = SettingsFile.Default.GetSettings<SetupInputSettings>();

      if (input_settings.CaptureCtrlESC)
      {
        m_keyboard_hook.EnableHook();
      }

      // setup cartridge control
      CartridgeControl.Initialize(this, ExecutionControl);

      // setup printer control
      PrinterControl.Initialize(this, ExecutionControl);

      // Setup tapt control
      TapeControl.Initialize(this, ExecutionControl);

      // load modules
      TVCManagers.Default.SetExpansionManager(new ExpansionManager(SettingsFile.Default));
      TVCManagers.Default.ExpansionManager.AddMainModule(typeof(MainModule));
      TVCManagers.Default.ExpansionManager.LoadExpansions();
      TVCManagers.Default.ExpansionManager.InstallExpansions(ExecutionControl.TVC);

      // init keyboard shortcut
      SetInputGestureTextsRecursive(mMain.Items, InputBindings);

      //  Start Audio control
      TVCManagers.Default.AudioManager.Start();

      // Start emulator
      ExecutionControl.Start();
    }

    private void FrameReady(object sender, HostVideoFrame in_frame)
    {
      m_video_sink.PresentFrame(in_frame);
    }

    private void Window_Closing(object sender, System.ComponentModel.CancelEventArgs e)
    {
      TVCManagers.Default.AudioManager.Stop();
      ExecutionControl.Stop();
      m_keyboard_hook.ReleaseHook();

      MainGeneralSettings settings = SettingsFile.Default.GetSettings<MainGeneralSettings>();

      settings.MainWindowPos.SaveWindowPositionAndSize(this);

      SettingsFile.Default.SetSettings(settings);
      SettingsFile.Default.Save();
    }

    private void Window_KeyDown(object sender, KeyEventArgs e)
    {
      bool non_tvc_key = (e.Key == Key.System);
      if (!non_tvc_key)
      {
        non_tvc_key = (e.Key >= Key.F1 && e.Key <= Key.F12);
      }

      if (non_tvc_key)
        base.OnKeyDown(e);
      else
      {
        e.Handled = true;

        if (e.RoutedEvent == Keyboard.PreviewKeyDownEvent && !e.IsRepeat)
        {
          // determine key
          Key key = e.Key;
          if (key == Key.DeadCharProcessed)
            key = e.DeadCharProcessedKey;

          if (key == Key.System)
            key = e.SystemKey;

          HostKey host_key = WpfHostKeyMapper.MapKey(key);
          if (host_key != HostKey.None)
            ExecutionControl.TVC.Keyboard.KeyDown(host_key, WpfHostKeyMapper.MapModifiers(Keyboard.Modifiers));
        }
      }
    }

    private void HookKeyDown(object sender, Key key, ModifierKeys modifiers)
    {
      ExecutionControl.TVC.Keyboard.KeyDown(HostKey.LeftCtrl, HostKeyModifiers.Control);
      ExecutionControl.TVC.Keyboard.KeyDown(HostKey.Escape, HostKeyModifiers.Control);
    }

    private void HookKeyUp(object sender, Key key, ModifierKeys modifiers)
    {
      ExecutionControl.TVC.Keyboard.KeyUp(HostKey.Escape, HostKeyModifiers.Control);
      ExecutionControl.TVC.Keyboard.KeyUp(HostKey.LeftCtrl, HostKeyModifiers.None);
    }

    private void Window_KeyUp(object sender, KeyEventArgs e)
    {
      bool non_tvc_key = (e.Key == Key.System);
      if (!non_tvc_key)
      {
        non_tvc_key = (e.Key >= Key.F1 && e.Key <= Key.F12);
      }

      if (non_tvc_key)
        base.OnKeyUp(e);
      else
      {
        e.Handled = true;

        if (!e.IsDown)
        {
          // determine key
          Key key = e.Key;
          if (key == Key.DeadCharProcessed)
            key = e.DeadCharProcessedKey;

          if (key == Key.System)
            key = e.SystemKey;

          HostKey host_key = WpfHostKeyMapper.MapKey(key);
          if (host_key != HostKey.None)
            ExecutionControl.TVC.Keyboard.KeyUp(host_key, WpfHostKeyMapper.MapModifiers(Keyboard.Modifiers));
        }
      }
    }

    private void MiOpenCASFile_Click(object sender, RoutedEventArgs e)
    {
      // Configure open file dialog box
      Microsoft.Win32.OpenFileDialog dlg = new Microsoft.Win32.OpenFileDialog
      {
        DefaultExt = ".cas",
        Filter = "All supported files (*.cas; *.zip; *.dsk)|*.CAS;*.ZIP;*.DSK|All files (*.*)|*.*"
      };

      // Show open file dialog box
      bool? result = null;
      result = dlg.ShowDialog();

      // Process open file dialog box results
      if (result == true)
      {
        // Open document
        string filename = dlg.FileName;

        TVCFiles.LoadProgramFile(filename, ExecutionControl.TVC.Memory as TVCMemory);
      }
    }

    private void MiSaveAsCASFile_Click(object sender, RoutedEventArgs e)
    {
      // Configure open file dialog box
      Microsoft.Win32.SaveFileDialog dlg = new Microsoft.Win32.SaveFileDialog
      {
        DefaultExt = ".cas",
        Filter = "Program file (*.cas)|*.CAS|Basic text file [ANSI encoded] (*.bas)|*.bas|Basic text file [UTF-8 encoded] (*.bas)|*.bas|Basic text file [Unicode encoded] (*.bas)|*.bas"
      };

      // Show open file dialog box
      bool? result = null;
      result = dlg.ShowDialog();

      // Process open file dialog box results
      if (result == true)
      {
        // Open document
        string filename = dlg.FileName;

        switch (dlg.FilterIndex)
        {
          case 1:
            TVCFiles.SaveProgramFile(filename, ExecutionControl.TVC.Memory as TVCMemory);
            break;

          case 2:
            TVCFiles.SaveProgramFile(filename, ExecutionControl.TVC.Memory as TVCMemory, BASFile.EncodingType.Ansi);
            break;

          case 3:
            TVCFiles.SaveProgramFile(filename, ExecutionControl.TVC.Memory as TVCMemory, BASFile.EncodingType.Utf8);
            break;

          case 4:
            TVCFiles.SaveProgramFile(filename, ExecutionControl.TVC.Memory as TVCMemory , BASFile.EncodingType.Unicode);
            break;
        }
      }
    }

    private void MiCartridgeMemoryLoad_Click(object sender, RoutedEventArgs e)
    {
      CartridgeControl.OnCartridgeMemoryLoad();
    }

    private void MiCartridgeMemoryClear_Click(object sender, RoutedEventArgs e)
    {
      CartridgeControl.OnCartridgeMemoryClear();
    }

    private void MiTape1FileName_Click(object sender, RoutedEventArgs e)
    {
      TapeControl.OnTape1Assigned();
    }

    private void MiTape2FileName_Click(object sender, RoutedEventArgs e)
    {
      TapeControl.OnTape2Assigned();
    }


    private void MiTape1FileRemove_Click(object sender, RoutedEventArgs e)
    {
      TapeControl.OnTape1Close();
    }

    private void MiTape2FileRemove_Click(object sender, RoutedEventArgs e)
    {
      TapeControl.OnTape2Close();
    }

    private void MiTape1Rewind_Click(object sender, RoutedEventArgs e)
    {
      TapeControl.OnTape1Rewind();
    }

    private void MiTape2Rewind_Click(object sender, RoutedEventArgs e)
    {
      TapeControl.OnTape2Rewind();
    }

    private void MiLoadFromGameBase_Click(object sender, RoutedEventArgs e)
    {
      GameBaseBrowser dialog = new GameBaseBrowser();

      dialog.Owner = this;
      if (dialog.ShowDialog() == true)
      {
        string filename = dialog.SelectedFileName;

        // load program 
        TVCFiles.LoadProgramFile(filename, ExecutionControl.TVC.Memory as TVCMemory);

        // autostart program is enabled
        GamebaseSettings settings = SettingsFile.Default.GetSettings<GamebaseSettings>();
        if (settings.Autostart)
        {
          ExecutionControl.TVC.Keyboard.InjectKeys("DR,W,UR,DU,W,UU,DN,W,UN,DEnter,W,UEnter");
        }
      }
    }

    private void miOptions_Click(object sender, RoutedEventArgs e)
    {
      Window setup = new SetupDialog();
      setup.Owner = this;
      if (setup.ShowDialog() ?? false)
      {
        using (new WaitCursor())
        {
          // stop simulation
          ExecutionControl.ChangeExecutionState(ExecutionManager.ExecutionStateRequests.Pause);

          // save previous settings
          SettingsFile.Previous.CopySettingsFrom(SettingsFile.Default);

          // save settings if dialog result was success
          SettingsFile.Default.CopySettingsFrom(SettingsFile.Editing);
          SettingsFile.Default.Save();

          bool restart_tvc = false;

          ExecutionControl.TVC.SettingsChanged(ref restart_tvc);

          TVCManagers.Default.ExpansionManager.SettingsChanged(ExecutionControl.TVC, ref restart_tvc);

          // reset computer if required
          if (restart_tvc)
            ExecutionControl.TVC.ColdReset();

          // restore execution state
          ExecutionControl.ChangeExecutionState(ExecutionManager.ExecutionStateRequests.Restore);
        }
      }
    }

    private void MiHexEditor_Click(object sender, RoutedEventArgs e)
    {
      HexEditForm form = new HexEditForm(m_hex_edit_window_manager);

      form.Owner = this;

      form.Show();
    }

    private void miAbout_Click(object sender, RoutedEventArgs e)
    {
      AboutDialog dialog = new AboutDialog();

      dialog.Owner = this;

      dialog.ShowDialog();
    }

    private void miDisassemblyView_Click(object sender, RoutedEventArgs e)
    {
      DisassemblyListView form = new DisassemblyListView(m_disassembly_list_view_window_manager);

      form.Show();
    }

    private void Window_Closed(object sender, System.EventArgs e)
    {
      // close all child window
      for (int intCounter = App.Current.Windows.Count - 1; intCounter >= 0; intCounter--)
      {
        App.Current.Windows[intCounter].Close();
      }
    }

    private void SetInputGestureTextsRecursive(ItemCollection items, InputBindingCollection inputBindings)
    {
      foreach (var item in items)
      {
        var menuItem = item as MenuItem;
        if (menuItem != null)
        {
          if (menuItem.Command != null)
          {
            // try to find an InputBinding with the same command and take the Gesture from there
            foreach (KeyBinding keyBinding in inputBindings.OfType<KeyBinding>())
            {
              // we cant just do keyBinding.Command == menuItem.Command here, because the Command Property getter creates a new RelayCommand every time
              // so we compare the bindings from XAML if they have the same target
              if (CheckCommandPropertyBindingEquality(keyBinding, menuItem))
              {
                // let a new Keygesture create the String
                menuItem.InputGestureText = new KeyGesture(keyBinding.Key, keyBinding.Modifiers).GetDisplayStringForCulture(CultureInfo.CurrentCulture);
              }
            }
          }

          // recurse into submenus
          if (menuItem.Items != null)
            SetInputGestureTextsRecursive(menuItem.Items, inputBindings);
        }
      }
    }

    private static bool CheckCommandPropertyBindingEquality(KeyBinding keyBinding, MenuItem menuItem)
    {
      // get the binding for 'Command' property
      var keyBindingCommandBinding = BindingOperations.GetBindingExpression(keyBinding, InputBinding.CommandProperty);
      var menuItemCommandBinding = BindingOperations.GetBindingExpression(menuItem, MenuItem.CommandProperty);

      if (keyBindingCommandBinding == null || menuItemCommandBinding == null)
        return false;

      // commands are the same if they're defined in the same class and have the same name
      return keyBindingCommandBinding.ResolvedSource == menuItemCommandBinding.ResolvedSource
          && keyBindingCommandBinding.ResolvedSourcePropertyName == menuItemCommandBinding.ResolvedSourcePropertyName;
    }

    private void MiPrinterFile_Click(object sender, RoutedEventArgs e)
    {
      PrinterControl.OnPrinterCaptureEnabled();
    }

    private void MiPrinterFileClose_Click(object sender, RoutedEventArgs e)
    {
      PrinterControl.OnPrinterCaptureDisabled();
    }
  }
}
