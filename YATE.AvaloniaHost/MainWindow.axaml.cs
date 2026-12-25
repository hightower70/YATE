using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Dock.Avalonia.Controls;
using Dock.Model.Controls;
using Dock.Model.Core;
using YATE.AvaloniaHost.Commands;
using YATE.AvaloniaHost.Debugging;
using YATE.AvaloniaHost.Docking;
using Dock.Model.Mvvm;
using Dock.Model.Mvvm.Controls;
using YATE.AvaloniaHost.Configuration;
using YATE.AvaloniaHost.Dialogs;
using YATE.AvaloniaHost.Ide;
using YATE.AvaloniaHost.LanguageModel;
using YATE.AvaloniaHost.RemoteDebugging;
using YATE.AvaloniaHost.Platform;
using YATE.AvaloniaHost.Setup;
using YATE.AvaloniaHost.ViewModels;
using YATE.AvaloniaHost.Views;
using YATE.AvaloniaExpansion;
using YATE.Core.Emulation;
using YATE.Core.Emulation.Debugging;
using YATE.Core.Emulation.Expansions;
using YATE.Core.Emulation.Debug;
using YATE.Core.Emulation.Files;
using YATE.Core.Platform;

namespace YATE.AvaloniaHost;

public partial class MainWindow : Window
{
    private const int AudioBufferCount = 4;
    private const int AudioBufferSampleFrames = 512;
    private const double DiagnosticsAverageSeconds = 1.0;

    private readonly PortableTvcCore _tvcCore;
    private readonly EmulatorSession _session;
    private readonly object _coreLock;
    private readonly AudioSampleQueue _audioQueue;
    private readonly AvaloniaWindowPlacementSettings _windowPlacementSettings;
    private readonly IHostJoystickInput _joystickInput;
    private readonly AvaloniaExpansionHostServices _expansionHostServices;
    private readonly DisplayPaneViewModel _displayPane;
    private readonly TimingPaneViewModel _timingPane;
    private readonly RegisterPaneViewModel _registerPane;
    private readonly M6845PaneViewModel _m6845Pane;
    private readonly AudioPaneViewModel _audioPane;
    private readonly MemoryStatusPaneViewModel _memoryStatusPane;
    private readonly ExecutionHistoryPaneViewModel _executionHistoryPane;
    private readonly CpmDiskImageEditorViewModel _cpmDiskImageEditorPane;
    private readonly Fat12DiskImageEditorViewModel _fat12DiskImageEditorPane;
    private readonly BasicEditorPaneViewModel _basicEditorPane;
    private readonly IdeController _ideController = new();
    private readonly SafeFactory _dockFactory;
    private DockControl? _mainDockControl;
    private RootDock? _rootDock;
    private ProportionalDock? _mainDock;
    private DocumentDock? _documentDock;
    private Document? _displayDocument;
    private ToolDock? _toolDock;
    private ToolDock? _cpmDiskImageEditorDock;
    private ToolDock? _fat12DiskImageEditorDock;
    private Tool? _asmEditorTool;
    private Tool? _projectManagerTool;
    private Tool? _errorListTool;
    private Tool? _timingTool;
    private Tool? _registerTool;
    private Tool? _m6845Tool;
    private Tool? _audioTool;
    private Tool? _memoryStatusTool;
    private Tool? _executionHistoryTool;
    private Tool? _cpmDiskImageEditorTool;
    private Tool? _fat12DiskImageEditorTool;
    private Tool? _basicEditorTool;
    private readonly Dictionary<string, Tool> _expansionTools = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, MenuItem> _expansionToolMenuItems = new(StringComparer.OrdinalIgnoreCase);

    // Config-menu groups contributed by running expansions that implement
    // IPortableTvcConfigurableExpansion (e.g. the TVC256k++ USB Mouse/Drive toggle). Rebuilt on every
    // ApplyExpansionSettingsToCore because SetInstalledExpansions creates fresh runtime instances.
    private readonly Dictionary<string, MenuItem> _expansionConfigMenuGroups = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, EventHandler> _expansionConfigChangedHandlers = new(StringComparer.OrdinalIgnoreCase);
    private int _videoDispatchPending;
    private int _statusDispatchPending;
    private bool _isRunning;
    private readonly Stopwatch _diagnosticsStopwatch = Stopwatch.StartNew();
    private readonly Queue<DiagnosticsRateSample> _diagnosticsRateSamples = new();
    private long _queuedVideoFrames;
    private long _presentedVideoFrames;
    private long _droppedVideoFrames;
    private WindowPlacement _normalWindowPlacement = WindowPlacement.Default;
    private AvaloniaThemeMode _themeMode;
    private bool _hasCartridgeFile;
    private volatile StatusMessage? _statusMessage;

    public MainWindow()
    {
        _session = new EmulatorSession();
        _session.History.IsEnabled = true;
        _tvcCore = _session.Core;
        _coreLock = _session.SyncRoot;
        _audioQueue = _session.AudioQueue;
        _session.FrameReady += QueueVideoFrame;
        _session.Started += ShowChangedRunState;
        _session.StatusDue += () => QueueDiagnosticsUpdate(BuildDiagnosticsSnapshot(_statusMessage is { } message && Environment.TickCount64 < message.Until ? message.Text : "Running"));
        _session.DebugStopped += OnDebugStopped;
        _session.AudioFailed += ex => Dispatcher.UIThread.Post(() => UpdateDiagnosticsPanel($"Audio failed: {ex.Message}"));
        _windowPlacementSettings = new AvaloniaWindowPlacementSettings(AvaloniaSettingsPathProvider.GetConfigFileName());
        _joystickInput = new Sdl2JoystickInput();
        _expansionHostServices = new AvaloniaExpansionHostServices(_joystickInput);
        _session.SetAudioOutput(CreateAudioOutput(_windowPlacementSettings.LoadAudioSettings()));
        _themeMode = _windowPlacementSettings.LoadThemeMode();

        // Initialize joysticks
        ConfigureJoysticks();

        InitializeComponent();
        if (AvaloniaSettingsPathProvider.ChosenFile is { } settingsFile)
        {
            Title += " - " + Path.GetFileNameWithoutExtension(settingsFile); // to tell two windows apart
        }

        LoadWindowPlacement();
        _displayPane = new DisplayPaneViewModel();
        _displayPane.MouseInput += OnDisplayMouseInput;
        _timingPane = new TimingPaneViewModel();
        _registerPane = new RegisterPaneViewModel();
        _m6845Pane = new M6845PaneViewModel();
        _audioPane = new AudioPaneViewModel();
        _memoryStatusPane = new MemoryStatusPaneViewModel();
        _executionHistoryPane = new ExecutionHistoryPaneViewModel();
        _cpmDiskImageEditorPane = new CpmDiskImageEditorViewModel();
        CpmDiskImageEditorSettings cpmDiskImageEditorSettings = _windowPlacementSettings.LoadCpmDiskImageEditorSettings();
        _cpmDiskImageEditorPane.TryLoadImage(cpmDiskImageEditorSettings.ImageFileName, cpmDiskImageEditorSettings.Format);
        _fat12DiskImageEditorPane = new Fat12DiskImageEditorViewModel();
        _fat12DiskImageEditorPane.TryLoadImage(_windowPlacementSettings.LoadFat12DiskImageEditorImageFileName());
        _expansionHostServices.CpmDiskImageAccessor = () => _cpmDiskImageEditorPane.CurrentImage;
        _expansionHostServices.Fat12DiskImageAccessor = () => _fat12DiskImageEditorPane.CurrentImage;
        _basicEditorPane = new BasicEditorPaneViewModel();
        AvaloniaBasicEditorSettings basicEditorSettings = _windowPlacementSettings.LoadBasicEditorSettings();
        _basicEditorPane.IsAutoSyncEnabled = basicEditorSettings.AutoSync;
        _basicEditorPane.ReadFromTvcRequested += OnBasicEditorReadFromTvc;
        _basicEditorPane.SendToTvcRequested += OnBasicEditorSendToTvc;
        _basicEditorPane.CompileAndRunRequested += OnBasicEditorCompileAndRun;
        _basicEditorPane.AutoSyncReadRequested += OnBasicEditorAutoSyncRead;
        _basicEditorPane.AutoSyncSendRequested += OnBasicEditorAutoSyncSend;
        _ideController.TopLevelProvider = () => this;
        // Connect the active IDE plug-ins to the host (Error/Output sinks; emulator access added later).
        IdePlugins.Instance.Initialize(
            new YateIdeHostServices(_ideController.ErrorsViewModel, _ideController.ErrorsViewModel));
        _dockFactory = new SafeFactory();
        // Required for floating panes: without a host-window locator Dock cannot create the floating
        // window, so a pane switched to float mode is undocked but no window appears (it "disappears").
        _dockFactory.HostWindowLocator = new Dictionary<string, Func<IHostWindow?>>
        {
            [nameof(IDockWindow)] = () => new HostWindow()
        };
        _dockFactory.DefaultHostWindowLocator = () => new HostWindow();
        // Closing a tool (the chrome X) hides it instead of destroying it. This matches the app's model
        // (tools are toggled via the Windows menu) and, crucially, routes around Dock's RemoveDockable ->
        // collapse -> close-window teardown, which throws a NullReferenceException when a floated tool
        // window is closed with the X (Dock 12.0.0.2, FactoryBase.CloseDockable).
        _dockFactory.HideToolsOnClose = true;
        _debugger = new DebuggerController(_session, _ideController, this);
        _languageModel = new LanguageModelPaneViewModel(_debugger, this, _windowPlacementSettings);
        _remoteDebug = new RemoteDebugPaneViewModel(_debugger, new RemoteDebugHost(this), _windowPlacementSettings);
        InitializeDockLayout();
        AddHandler(KeyDownEvent, OnPreviewKeyDown, RoutingStrategies.Tunnel);
        AddHandler(KeyUpEvent, OnPreviewKeyUp, RoutingStrategies.Tunnel);
        KeyDownEvent.AddClassHandler<HostWindow>(HandleShortcut, RoutingStrategies.Tunnel);
        ApplyTvcConfigurationToCore(_windowPlacementSettings.LoadTvcConfiguration());
        ApplyExpansionSettingsToCore(_windowPlacementSettings.LoadExpansionSettings());
        _session.ColdReset();
        RestoreDebugPanes();
        RefreshDisplayMouseCaptureState();
        Activated += OnActivated;
        Deactivated += OnDeactivated;
        PositionChanged += OnWindowPositionChanged;
        SizeChanged += OnWindowSizeChanged;
        Closing += OnClosing;
        Closed += OnClosed;
        Focus();
        UpdateThemeMenuState();
        UpdateInterruptMarkerMenuState();
        RenderVideoFrame();
        UpdateDiagnosticsPanel("Portable core ready");
        ConnectLanguageModel();
        _remoteDebug.Restore();
        InitializeLoading();
        InitializeToolbars();
        InitializeEverydayControls();
        LoadKeyMap();
        LoadShortcuts();
        Opened += async (_, _) =>
        {
            if (AvaloniaSettingsPathProvider.ChosenFileError is { } error
                && !await new ConfirmationDialog("Settings file", error, "Use the usual settings", "Quit").ShowDialog<bool>(this))
            {
                Close();
                return;
            }

            if (!_isRunning)
            {
                OnRunClick(null, new RoutedEventArgs());
            }

            if (_windowPlacementSettings.LoadKeyboardWindowPlacement().Floating)
            {
                OpenKeyboardWindow();
            }
        };
    }

    private void OnActivated(object? sender, EventArgs e)
    {
        WindowFrame.BorderBrush = GetThemeBrush("YateWindowBorderActiveBrush", "#FF007ACC");
    }

    private void InitializeDockLayout()
    {
        AvaloniaDockLayoutSettings dockLayoutSettings = _windowPlacementSettings.LoadDockLayout();
        FloatingDockWindowPlacement cpmWindowPlacement = _windowPlacementSettings.LoadCpmDiskImageEditorWindowPlacement();
        FloatingDockWindowPlacement fat12WindowPlacement = _windowPlacementSettings.LoadFat12DiskImageEditorWindowPlacement();
        var displayDocument = new Document
        {
            Id = "Display",
            Title = "Display",
            Context = new DockPaneContent(_displayPane),
            CanClose = false,
            CanFloat = false,
            CanPin = false,
            CanDrag = true,
            CanDrop = true,
            DockCapabilityOverrides = CreateCapabilityOverrides(
                canClose: false,
                canPin: false,
                canFloat: false,
                canDrag: true,
                canDrop: true)
        };

        var timingTool = new Tool
        {
            Id = "Timing",
            Title = "Timing",
            Context = new DockPaneContent(_timingPane),
            CanClose = true,
            CanFloat = true,
            CanPin = true,
            CanDrag = true,
            CanDrop = true,
            DockCapabilityOverrides = CreateCapabilityOverrides(
                canClose: true,
                canPin: true,
                canFloat: true,
                canDrag: true,
                canDrop: true)
        };

        var basicEditorTool = new Tool
        {
            Id = "BasicEditor",
            Title = "BASIC Editor",
            Context = new DockPaneContent(_basicEditorPane),
            CanClose = true,
            CanFloat = true,
            CanPin = true,
            CanDrag = true,
            CanDrop = true,
            DockCapabilityOverrides = CreateCapabilityOverrides(
                canClose: true,
                canPin: true,
                canFloat: true,
                canDrag: true,
                canDrop: true)
        };

        var registerTool = new Tool
        {
            Id = "Registers",
            Title = "Registers",
            Context = new DockPaneContent(_registerPane),
            CanClose = true,
            CanFloat = true,
            CanPin = true,
            CanDrag = true,
            CanDrop = true,
            DockCapabilityOverrides = CreateCapabilityOverrides(
                canClose: true,
                canPin: true,
                canFloat: true,
                canDrag: true,
                canDrop: true)
        };

        var m6845Tool = new Tool
        {
            Id = "M6845",
            Title = "M6845",
            Context = new DockPaneContent(_m6845Pane),
            CanClose = true,
            CanFloat = true,
            CanPin = true,
            CanDrag = true,
            CanDrop = true,
            DockCapabilityOverrides = CreateCapabilityOverrides(
                canClose: true,
                canPin: true,
                canFloat: true,
                canDrag: true,
                canDrop: true)
        };

        var audioTool = new Tool
        {
            Id = "Audio",
            Title = "Audio",
            Context = new DockPaneContent(_audioPane),
            CanClose = true,
            CanFloat = true,
            CanPin = true,
            CanDrag = true,
            CanDrop = true,
            DockCapabilityOverrides = CreateCapabilityOverrides(
                canClose: true,
                canPin: true,
                canFloat: true,
                canDrag: true,
                canDrop: true)
        };

        var memoryStatusTool = new Tool
        {
            Id = "MemoryStatus",
            Title = "Memory Status",
            Context = new DockPaneContent(_memoryStatusPane),
            CanClose = true,
            CanFloat = true,
            CanPin = true,
            CanDrag = true,
            CanDrop = true,
            DockCapabilityOverrides = CreateCapabilityOverrides(
                canClose: true,
                canPin: true,
                canFloat: true,
                canDrag: true,
                canDrop: true)
        };

        var executionHistoryTool = new Tool
        {
            Id = "ExecutionHistory",
            Title = "Execution History",
            Context = new DockPaneContent(_executionHistoryPane),
            CanClose = true,
            CanFloat = true,
            CanPin = true,
            CanDrag = true,
            CanDrop = true,
            DockCapabilityOverrides = CreateCapabilityOverrides(
                canClose: true,
                canPin: true,
                canFloat: true,
                canDrag: true,
                canDrop: true)
        };

        var cpmDiskImageEditorTool = new Tool
        {
            Id = "CpmDiskImageEditor",
            Title = "CP/M Disk Image Editor",
            Context = new DockPaneContent(_cpmDiskImageEditorPane),
            CanClose = true,
            CanFloat = true,
            CanPin = true,
            CanDrag = true,
            CanDrop = true,
            DockCapabilityOverrides = CreateCapabilityOverrides(
                canClose: true,
                canPin: true,
                canFloat: true,
                canDrag: true,
                canDrop: true)
        };

        var fat12DiskImageEditorTool = new Tool
        {
            Id = "Fat12DiskImageEditor",
            Title = "FAT12 Disk Image Editor",
            Context = new DockPaneContent(_fat12DiskImageEditorPane),
            CanClose = true,
            CanFloat = true,
            CanPin = true,
            CanDrag = true,
            CanDrop = true,
            DockCapabilityOverrides = CreateCapabilityOverrides(
                canClose: true,
                canPin: true,
                canFloat: true,
                canDrag: true,
                canDrop: true)
        };

        // IDE panes, integrated into the main window: the editor sits in the document dock (same place as
        // the Display), while the project manager and error list are side tools. They are toggled from the
        // Windows ▸ Tools ▸ Assembly IDE menu and, like the BASIC editor, hidden until first shown.
        var asmEditorTool = new Tool
        {
            Id = "AsmEditor",
            Title = "Assembly Editor",
            Context = new DockPaneContent(_ideController.EditorViewModel),
            CanClose = true,
            CanFloat = true,
            CanPin = true,
            CanDrag = true,
            CanDrop = true,
            DockCapabilityOverrides = CreateCapabilityOverrides(true, true, true, true, true),
        };

        var projectManagerTool = new Tool
        {
            Id = "ProjectManager",
            Title = "Project Manager",
            Context = new DockPaneContent(_ideController.ProjectManagerViewModel),
            CanClose = true,
            CanFloat = true,
            CanPin = true,
            CanDrag = true,
            CanDrop = true,
            DockCapabilityOverrides = CreateCapabilityOverrides(true, true, true, true, true),
        };

        var errorListTool = new Tool
        {
            Id = "ErrorList",
            Title = "Error List",
            Context = new DockPaneContent(_ideController.ErrorsViewModel),
            CanClose = true,
            CanFloat = true,
            CanPin = true,
            CanDrag = true,
            CanDrop = true,
            DockCapabilityOverrides = CreateCapabilityOverrides(true, true, true, true, true),
        };

        IList<IDockable> documentDockables = _dockFactory.CreateList<IDockable>(displayDocument, asmEditorTool, basicEditorTool);
        if (dockLayoutSettings.CpmDiskImageEditorDockPlacement == CpmDiskImageEditorDockPlacement.Documents)
        {
            documentDockables.Add(cpmDiskImageEditorTool);
        }

        if (dockLayoutSettings.Fat12DiskImageEditorDockPlacement == CpmDiskImageEditorDockPlacement.Documents)
        {
            documentDockables.Add(fat12DiskImageEditorTool);
        }

        var documentDock = new DocumentDock
        {
            Id = "Documents",
            Title = "Documents",
            VisibleDockables = documentDockables,
            ActiveDockable = displayDocument,
            DefaultDockable = displayDocument,
            CanCreateDocument = false,
            CanDrag = true,
            CanDrop = true,
            DockCapabilityOverrides = CreateCapabilityOverrides(
                canClose: false,
                canPin: false,
                canFloat: false,
                canDrag: true,
                canDrop: true),
            DockCapabilityPolicy = CreateCapabilityPolicy(
                canClose: false,
                canPin: false,
                canFloat: false,
                canDrag: true,
                canDrop: true),
            Proportion = dockLayoutSettings.DisplayProportion
        };

        bool placeCpmWithCoreTools = dockLayoutSettings.CpmDiskImageEditorDockPlacement == CpmDiskImageEditorDockPlacement.CoreTools;
        bool placeFat12WithCoreTools = dockLayoutSettings.Fat12DiskImageEditorDockPlacement == CpmDiskImageEditorDockPlacement.CoreTools;
        IList<IDockable> coreToolDockables = _dockFactory.CreateList<IDockable>(projectManagerTool, timingTool, registerTool, m6845Tool, audioTool, memoryStatusTool, executionHistoryTool, errorListTool);
        if (placeCpmWithCoreTools)
        {
            coreToolDockables.Add(cpmDiskImageEditorTool);
        }

        if (placeFat12WithCoreTools)
        {
            coreToolDockables.Add(fat12DiskImageEditorTool);
        }

        var toolDock = new ToolDock
        {
            Id = "TimingTools",
            Title = "Tools",
            Alignment = ToDockAlignment(dockLayoutSettings.TimingDockSide),
            VisibleDockables = coreToolDockables,
            ActiveDockable = timingTool,
            DefaultDockable = timingTool,
            CanDrag = true,
            CanDrop = true,
            DockCapabilityOverrides = CreateCapabilityOverrides(
                canClose: true,
                canPin: true,
                canFloat: true,
                canDrag: true,
                canDrop: true),
            DockCapabilityPolicy = CreateCapabilityPolicy(
                canClose: true,
                canPin: true,
                canFloat: true,
                canDrag: true,
                canDrop: true),
            Proportion = dockLayoutSettings.TimingProportion
        };

        ToolDock? cpmDock = null;
        if (IsSideToolPlacement(dockLayoutSettings.CpmDiskImageEditorDockPlacement))
        {
            cpmDock = new ToolDock
            {
                Id = "CpmDiskImageEditorTools",
                Title = "Tools",
                Alignment = ToDockAlignment(ToDockSide(dockLayoutSettings.CpmDiskImageEditorDockPlacement)),
                VisibleDockables = _dockFactory.CreateList<IDockable>(cpmDiskImageEditorTool),
                ActiveDockable = cpmDiskImageEditorTool,
                DefaultDockable = cpmDiskImageEditorTool,
                CanDrag = true,
                CanDrop = true,
                DockCapabilityOverrides = CreateCapabilityOverrides(
                    canClose: true,
                    canPin: true,
                    canFloat: true,
                    canDrag: true,
                    canDrop: true),
                DockCapabilityPolicy = CreateCapabilityPolicy(
                    canClose: true,
                    canPin: true,
                    canFloat: true,
                    canDrag: true,
                    canDrop: true),
                Proportion = AvaloniaDockLayoutSettings.Default.TimingProportion
            };
        }

        ToolDock? fat12Dock = null;
        if (IsSideToolPlacement(dockLayoutSettings.Fat12DiskImageEditorDockPlacement))
        {
            AvaloniaDockSide fat12Side = ToDockSide(dockLayoutSettings.Fat12DiskImageEditorDockPlacement);
            if (cpmDock is not null && ToDockSide(cpmDock.Alignment) == fat12Side)
            {
                cpmDock.VisibleDockables ??= _dockFactory.CreateList<IDockable>();
                cpmDock.VisibleDockables.Add(fat12DiskImageEditorTool);
                fat12Dock = cpmDock;
            }
            else
            {
                fat12Dock = new ToolDock
                {
                    Id = "Fat12DiskImageEditorTools",
                    Title = "Tools",
                    Alignment = ToDockAlignment(fat12Side),
                    VisibleDockables = _dockFactory.CreateList<IDockable>(fat12DiskImageEditorTool),
                    ActiveDockable = fat12DiskImageEditorTool,
                    DefaultDockable = fat12DiskImageEditorTool,
                    CanDrag = true,
                    CanDrop = true,
                    DockCapabilityOverrides = CreateCapabilityOverrides(
                        canClose: true,
                        canPin: true,
                        canFloat: true,
                        canDrag: true,
                        canDrop: true),
                    DockCapabilityPolicy = CreateCapabilityPolicy(
                        canClose: true,
                        canPin: true,
                        canFloat: true,
                        canDrag: true,
                        canDrop: true),
                    Proportion = AvaloniaDockLayoutSettings.Default.TimingProportion
                };
            }
        }

        DebuggerSettings debuggerSettings = _windowPlacementSettings.LoadDebuggerSettings();
        CreateDebugDock(debuggerSettings);
        var mainDock = new ProportionalDock
        {
            Id = "MainDock",
            Title = "Main",
            Orientation = Orientation.Horizontal,
            CanDrag = true,
            CanDrop = true,
            DockCapabilityOverrides = CreateCapabilityOverrides(
                canClose: true,
                canPin: true,
                canFloat: true,
                canDrag: true,
                canDrop: true),
            DockCapabilityPolicy = CreateCapabilityPolicy(
                canClose: true,
                canPin: true,
                canFloat: true,
                canDrag: true,
                canDrop: true),
            VisibleDockables = CreateMainDockables(documentDock, toolDock, cpmDock, fat12Dock, dockLayoutSettings.TimingDockSide),
            ActiveDockable = documentDock
        };

        var rootDock = new RootDock
        {
            Id = "Root",
            Title = "Root",
            CanDrag = true,
            CanDrop = true,
            DockCapabilityOverrides = CreateCapabilityOverrides(
                canClose: true,
                canPin: true,
                canFloat: true,
                canDrag: true,
                canDrop: true),
            DockCapabilityPolicy = CreateCapabilityPolicy(
                canClose: true,
                canPin: true,
                canFloat: true,
                canDrag: true,
                canDrop: true),
            VisibleDockables = _dockFactory.CreateList<IDockable>(mainDock),
            ActiveDockable = mainDock,
            DefaultDockable = mainDock,
            RootDockCapabilityPolicy = CreateCapabilityPolicy(
                canClose: true,
                canPin: true,
                canFloat: true,
                canDrag: true,
                canDrop: true)
        };

        _dockFactory.InitLayout(rootDock);
        _rootDock = rootDock;
        _mainDock = mainDock;
        _documentDock = documentDock;
        _displayDocument = displayDocument;
        _toolDock = toolDock;
        _cpmDiskImageEditorDock = cpmDock;
        _fat12DiskImageEditorDock = fat12Dock;
        _timingTool = timingTool;
        _registerTool = registerTool;
        _m6845Tool = m6845Tool;
        _audioTool = audioTool;
        _memoryStatusTool = memoryStatusTool;
        _executionHistoryTool = executionHistoryTool;
        _cpmDiskImageEditorTool = cpmDiskImageEditorTool;
        _fat12DiskImageEditorTool = fat12DiskImageEditorTool;
        _basicEditorTool = basicEditorTool;
        _asmEditorTool = asmEditorTool;
        _projectManagerTool = projectManagerTool;
        _errorListTool = errorListTool;
        _ideController.EditorActivationRequested += () => ActivateDockable(_asmEditorTool);
        _ideController.ErrorListActivationRequested += () => ActivateDockable(_errorListTool);
        _dockFactory.FocusedDockableChanged += OnFocusedDockableChanged;
        _dockFactory.DockableHiddenOrClosed += OnDockableHiddenOrClosed;

        if (!dockLayoutSettings.BasicEditorVisible)
        {
            _dockFactory.HideDockable(basicEditorTool);
        }

        if (!dockLayoutSettings.TimingVisible)
        {
            _dockFactory.HideDockable(timingTool);
        }

        if (!dockLayoutSettings.RegistersVisible)
        {
            _dockFactory.HideDockable(registerTool);
        }

        if (!dockLayoutSettings.M6845Visible)
        {
            _dockFactory.HideDockable(m6845Tool);
        }

        if (!dockLayoutSettings.AudioVisible)
        {
            _dockFactory.HideDockable(audioTool);
        }

        if (!dockLayoutSettings.MemoryStatusVisible)
        {
            _dockFactory.HideDockable(memoryStatusTool);
        }

        if (!dockLayoutSettings.ExecutionHistoryVisible)
        {
            _dockFactory.HideDockable(executionHistoryTool);
        }

        if (!dockLayoutSettings.CpmDiskImageEditorVisible)
        {
            _dockFactory.HideDockable(cpmDiskImageEditorTool);
        }
        else if (cpmWindowPlacement.Floating)
        {
            FloatCpmDiskImageEditorPane(cpmWindowPlacement);
        }

        if (!dockLayoutSettings.Fat12DiskImageEditorVisible)
        {
            _dockFactory.HideDockable(fat12DiskImageEditorTool);
        }
        else if (fat12WindowPlacement.Floating)
        {
            FloatFat12DiskImageEditorPane(fat12WindowPlacement);
        }

        if (!dockLayoutSettings.AsmEditorVisible)
        {
            _dockFactory.HideDockable(asmEditorTool);
        }

        if (!dockLayoutSettings.ProjectManagerVisible)
        {
            _dockFactory.HideDockable(projectManagerTool);
        }

        if (!dockLayoutSettings.ErrorListVisible)
        {
            _dockFactory.HideDockable(errorListTool);
        }

        HideClosedDebugTools(debuggerSettings);
        _mainDockControl = new DockControl
        {
            AutoCreateDataTemplates = true,
            EnableManagedWindowLayer = true,
            Factory = _dockFactory,
            Layout = rootDock
        };
        MainDockHost.Content = _mainDockControl;
        UpdateDockMenuState();
        UpdateDebugSnapshotSubscriptions();
    }

    private IList<IDockable> CreateMainDockables(DocumentDock documentDock, ToolDock toolDock, ToolDock? cpmDock, ToolDock? fat12Dock, AvaloniaDockSide timingDockSide)
    {
        ToolDock? leftDock = GetDockForSide(AvaloniaDockSide.Left, toolDock, cpmDock, fat12Dock, timingDockSide);
        ToolDock? rightDock = GetDockForSide(AvaloniaDockSide.Right, toolDock, cpmDock, fat12Dock, timingDockSide);
        ToolDock? topDock = GetDockForSide(AvaloniaDockSide.Top, toolDock, cpmDock, fat12Dock, timingDockSide);
        ToolDock? bottomDock = GetDockForSide(AvaloniaDockSide.Bottom, toolDock, cpmDock, fat12Dock, timingDockSide);

        IDockable center = CreateVerticalDock(documentDock, topDock, bottomDock);
        return CreateHorizontalDockables(center, leftDock, rightDock);
    }

    private ToolDock? GetDockForSide(AvaloniaDockSide side, ToolDock toolDock, ToolDock? cpmDock, ToolDock? fat12Dock, AvaloniaDockSide timingDockSide)
    {
        if (cpmDock is not null && ToDockSide(cpmDock.Alignment) == side)
        {
            return cpmDock;
        }

        if (fat12Dock is not null && !ReferenceEquals(fat12Dock, cpmDock) && ToDockSide(fat12Dock.Alignment) == side)
        {
            return fat12Dock;
        }

        return timingDockSide == side ? toolDock : null;
    }

    private IDockable CreateVerticalDock(DocumentDock documentDock, ToolDock? topDock, ToolDock? bottomDock)
    {
        if (topDock is null && bottomDock is null && _debugDock is null)
        {
            return documentDock;
        }

        var verticalDock = new ProportionalDock
        {
            Id = "VerticalMainDock",
            Title = "Main",
            Orientation = Orientation.Vertical,
            CanDrag = true,
            CanDrop = true,
            DockCapabilityOverrides = CreateCapabilityOverrides(
                canClose: true,
                canPin: true,
                canFloat: true,
                canDrag: true,
                canDrop: true),
            DockCapabilityPolicy = CreateCapabilityPolicy(
                canClose: true,
                canPin: true,
                canFloat: true,
                canDrag: true,
                canDrop: true),
            VisibleDockables = CreateVerticalDockables(documentDock, topDock, bottomDock),
            ActiveDockable = documentDock,
            Proportion = documentDock.Proportion // its width; the docks above and below share the height
        };
        documentDock.Proportion = _debugDock is { Proportion: < 1 } dock ? 1 - dock.Proportion : double.NaN;

        return verticalDock;
    }

    private IList<IDockable> CreateVerticalDockables(DocumentDock documentDock, ToolDock? topDock, ToolDock? bottomDock)
    {
        var dockables = _dockFactory.CreateList<IDockable>();
        if (topDock is not null)
        {
            dockables.Add(topDock);
            dockables.Add(_dockFactory.CreateProportionalDockSplitter());
        }

        dockables.Add(documentDock);

        if (bottomDock is not null)
        {
            dockables.Add(_dockFactory.CreateProportionalDockSplitter());
            dockables.Add(bottomDock);
        }

        if (_debugDock is not null)
        {
            dockables.Add(_dockFactory.CreateProportionalDockSplitter());
            dockables.Add(_debugDock);
        }

        return dockables;
    }

    private IList<IDockable> CreateHorizontalDockables(IDockable center, ToolDock? leftDock, ToolDock? rightDock)
    {
        var dockables = _dockFactory.CreateList<IDockable>();
        if (leftDock is not null)
        {
            dockables.Add(leftDock);
            dockables.Add(_dockFactory.CreateProportionalDockSplitter());
        }

        dockables.Add(center);

        if (rightDock is not null)
        {
            dockables.Add(_dockFactory.CreateProportionalDockSplitter());
            dockables.Add(rightDock);
        }

        return dockables;
    }

    private static bool IsHorizontalDockSide(AvaloniaDockSide dockSide)
    {
        return dockSide is AvaloniaDockSide.Left or AvaloniaDockSide.Right;
    }

    private static Alignment ToDockAlignment(AvaloniaDockSide dockSide)
    {
        return dockSide switch
        {
            AvaloniaDockSide.Left => Alignment.Left,
            AvaloniaDockSide.Top => Alignment.Top,
            AvaloniaDockSide.Bottom => Alignment.Bottom,
            _ => Alignment.Right
        };
    }

    private static AvaloniaDockSide ToDockSide(Alignment alignment)
    {
        return alignment switch
        {
            Alignment.Left => AvaloniaDockSide.Left,
            Alignment.Top => AvaloniaDockSide.Top,
            Alignment.Bottom => AvaloniaDockSide.Bottom,
            _ => AvaloniaDockSide.Right
        };
    }

    private static AvaloniaDockSide ToDockSide(CpmDiskImageEditorDockPlacement placement)
    {
        return placement switch
        {
            CpmDiskImageEditorDockPlacement.ToolLeft => AvaloniaDockSide.Left,
            CpmDiskImageEditorDockPlacement.ToolTop => AvaloniaDockSide.Top,
            CpmDiskImageEditorDockPlacement.ToolBottom => AvaloniaDockSide.Bottom,
            _ => AvaloniaDockSide.Right
        };
    }

    private static CpmDiskImageEditorDockPlacement ToCpmDiskImageEditorDockPlacement(AvaloniaDockSide dockSide)
    {
        return dockSide switch
        {
            AvaloniaDockSide.Left => CpmDiskImageEditorDockPlacement.ToolLeft,
            AvaloniaDockSide.Top => CpmDiskImageEditorDockPlacement.ToolTop,
            AvaloniaDockSide.Bottom => CpmDiskImageEditorDockPlacement.ToolBottom,
            _ => CpmDiskImageEditorDockPlacement.ToolRight
        };
    }

    private static bool IsSideToolPlacement(CpmDiskImageEditorDockPlacement placement)
    {
        return placement is CpmDiskImageEditorDockPlacement.ToolLeft
            or CpmDiskImageEditorDockPlacement.ToolRight
            or CpmDiskImageEditorDockPlacement.ToolTop
            or CpmDiskImageEditorDockPlacement.ToolBottom;
    }

    private static DockCapabilityPolicy CreateCapabilityPolicy(
        bool canClose,
        bool canPin,
        bool canFloat,
        bool canDrag,
        bool canDrop)
    {
        return new DockCapabilityPolicy
        {
            CanClose = canClose,
            CanPin = canPin,
            CanFloat = canFloat,
            CanDrag = canDrag,
            CanDrop = canDrop,
            CanDockAsDocument = true
        };
    }

    private static DockCapabilityOverrides CreateCapabilityOverrides(
        bool canClose,
        bool canPin,
        bool canFloat,
        bool canDrag,
        bool canDrop)
    {
        return new DockCapabilityOverrides
        {
            CanClose = canClose,
            CanPin = canPin,
            CanFloat = canFloat,
            CanDrag = canDrag,
            CanDrop = canDrop,
            CanDockAsDocument = true
        };
    }

    private void OnDeactivated(object? sender, EventArgs e)
    {
        WindowFrame.BorderBrush = GetThemeBrush("YateWindowBorderInactiveBrush", "#FF999999");
        ReleaseKeysInTvc();
    }

    private void LoadWindowPlacement()
    {
        WindowPlacement placement = _windowPlacementSettings.LoadMainWindowPlacement();
        _normalWindowPlacement = placement.State == WindowState.Normal
            ? placement
            : new WindowPlacement(WindowState.Normal, placement.Width, placement.Height, placement.X, placement.Y);

        Width = Math.Max(MinWidth, placement.Width);
        Height = Math.Max(MinHeight, placement.Height);
        Position = new PixelPoint(placement.X, placement.Y);

        if (placement.State != WindowState.Minimized)
        {
            WindowState = placement.State;
        }
    }

    private void SaveWindowPlacement()
    {
        WindowState state = _stateBeforeFullScreen ?? WindowState;
        state = state == WindowState.Minimized ? WindowState.Normal : state;
        WindowPlacement placement = new(
            state,
            _normalWindowPlacement.Width,
            _normalWindowPlacement.Height,
            _normalWindowPlacement.X,
            _normalWindowPlacement.Y);

        _windowPlacementSettings.SaveMainWindowPlacement(placement);
    }

    private void SaveDockLayout()
    {
        ToolDock? currentTimingDock = GetTimingToolDock();
        double displayProportion = NormalizeDockProportion(
            _documentDock?.Owner is ProportionalDock { Orientation: Orientation.Vertical } vertical ? vertical.Proportion : _documentDock?.Proportion,
            AvaloniaDockLayoutSettings.Default.DisplayProportion);
        double timingProportion = NormalizeDockProportion(
            currentTimingDock?.Proportion,
            AvaloniaDockLayoutSettings.Default.TimingProportion);
        AvaloniaDockSide timingDockSide = currentTimingDock is not null
            ? ToDockSide(currentTimingDock.Alignment)
            : AvaloniaDockLayoutSettings.Default.TimingDockSide;

        _windowPlacementSettings.SaveDockLayout(new AvaloniaDockLayoutSettings(
            IsTimingPaneVisible(),
            IsRegisterPaneVisible(),
            IsM6845PaneVisible(),
            IsAudioPaneVisible(),
            IsMemoryStatusPaneVisible(),
            IsExecutionHistoryPaneVisible(),
            IsBasicEditorPaneVisible(),
            IsCpmDiskImageEditorPaneVisible(),
            GetCpmDiskImageEditorDockPlacement(),
            IsFat12DiskImageEditorPaneVisible(),
            GetFat12DiskImageEditorDockPlacement(),
            displayProportion,
            timingProportion,
            timingDockSide,
            IsDockableVisible(_asmEditorTool),
            IsDockableVisible(_projectManagerTool),
            IsDockableVisible(_errorListTool)));
        SaveCpmDiskImageEditorWindowPlacement();
        SaveFat12DiskImageEditorWindowPlacement();
        SaveDebugPanes();
        _windowPlacementSettings.SaveBasicEditorSettings(new AvaloniaBasicEditorSettings(_basicEditorPane.IsAutoSyncEnabled));
    }

    private ToolDock? GetTimingToolDock()
    {
        return _timingTool?.Owner as ToolDock ?? _toolDock;
    }

    private bool IsTimingPaneVisible()
    {
        return IsDockableVisible(_timingTool);
    }

    private bool IsRegisterPaneVisible()
    {
        return IsDockableVisible(_registerTool);
    }

    private bool IsM6845PaneVisible()
    {
        return IsDockableVisible(_m6845Tool);
    }

    private bool IsAudioPaneVisible()
    {
        return IsDockableVisible(_audioTool);
    }

    private bool IsMemoryStatusPaneVisible()
    {
        return IsDockableVisible(_memoryStatusTool);
    }

    private bool IsExecutionHistoryPaneVisible()
    {
        return IsDockableVisible(_executionHistoryTool);
    }

    private bool IsBasicEditorPaneVisible()
    {
        return IsDockableVisible(_basicEditorTool);
    }

    private bool IsCpmDiskImageEditorPaneVisible()
    {
        return IsDockableVisible(_cpmDiskImageEditorTool);
    }

    private bool IsFat12DiskImageEditorPaneVisible()
    {
        return IsDockableVisible(_fat12DiskImageEditorTool);
    }

    private CpmDiskImageEditorDockPlacement GetCpmDiskImageEditorDockPlacement()
    {
        if (_cpmDiskImageEditorTool?.Owner is DocumentDock)
        {
            return CpmDiskImageEditorDockPlacement.Documents;
        }

        if (_cpmDiskImageEditorTool?.Owner is ToolDock toolDock)
        {
            if (ReferenceEquals(toolDock, _toolDock))
            {
                return CpmDiskImageEditorDockPlacement.CoreTools;
            }

            return ToCpmDiskImageEditorDockPlacement(ToDockSide(toolDock.Alignment));
        }

        return _windowPlacementSettings.LoadDockLayout().CpmDiskImageEditorDockPlacement;
    }

    private CpmDiskImageEditorDockPlacement GetFat12DiskImageEditorDockPlacement()
    {
        if (_fat12DiskImageEditorTool?.Owner is DocumentDock)
        {
            return CpmDiskImageEditorDockPlacement.Documents;
        }

        if (_fat12DiskImageEditorTool?.Owner is ToolDock toolDock)
        {
            if (ReferenceEquals(toolDock, _toolDock))
            {
                return CpmDiskImageEditorDockPlacement.CoreTools;
            }

            return ToCpmDiskImageEditorDockPlacement(ToDockSide(toolDock.Alignment));
        }

        return _windowPlacementSettings.LoadDockLayout().Fat12DiskImageEditorDockPlacement;
    }

    private bool IsDockableVisible(IDockable? dockable)
    {
        if (dockable is null)
        {
            return false;
        }

        if (_rootDock?.HiddenDockables?.Any(hiddenDockable => hiddenDockable.Id == dockable.Id) == true)
        {
            return false;
        }

        return IsDockableInVisibleTree(_rootDock, dockable.Id) ||
            _rootDock?.Windows?.Any(window => DockableTreeContains(window.Layout, dockable.Id)) == true;
    }

    private static bool IsDockableInVisibleTree(IDockable? current, string id)
    {
        if (current is null)
        {
            return false;
        }

        if (string.Equals(current.Id, id, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (current is IDock dock && dock.VisibleDockables is not null)
        {
            return dock.VisibleDockables.Any(child => IsDockableInVisibleTree(child, id));
        }

        return false;
    }

    private static double NormalizeDockProportion(double? value, double fallback)
    {
        if (value is null || double.IsNaN(value.Value) || double.IsInfinity(value.Value) || value.Value <= 0)
        {
            return fallback;
        }

        return value.Value;
    }

    private void CaptureNormalWindowPlacement()
    {
        if (WindowState != WindowState.Normal)
        {
            return;
        }

        _normalWindowPlacement = new WindowPlacement(WindowState.Normal, Width, Height, Position.X, Position.Y);
    }

    private void OnWindowPositionChanged(object? sender, PixelPointEventArgs e)
    {
        CaptureNormalWindowPlacement();
    }

    private void OnWindowSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        CaptureNormalWindowPlacement();
    }

    private void OnTitleBarPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            BeginMoveDrag(e);
        }
    }

    private void OnTitleBarDoubleTapped(object? sender, TappedEventArgs e)
    {
        ToggleMaximizeRestore();
    }

    private void OnWindowIconPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        PointerPointProperties properties = e.GetCurrentPoint(this).Properties;

        if (properties.IsLeftButtonPressed || properties.IsRightButtonPressed)
        {
            UpdateWindowMenuState();
            WindowMenu.Open(WindowIcon);
            e.Handled = true;
        }
    }

    private void OnMinimizeClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        WindowState = WindowState.Minimized;
    }

    private void OnMaximizeRestoreClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        ToggleMaximizeRestore();
    }

    private void OnCloseClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        Close();
    }

    private void OnResetClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        bool wasRunning = PauseForUser();
        _audioQueue.Clear();
        _session.Reset();

        ResumeForUser(wasRunning);
        RenderVideoFrame();
        UpdateDiagnosticsPanel("Core reset");
        if (!wasRunning)
        {
            _debugger.OnPaused();
        }
    }

    private async void OnCartridgeLoadMenuItemClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        TopLevel? topLevel = GetTopLevel(this);
        if (topLevel is null)
        {
            return;
        }

        var files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Load TVC Cartridge",
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("Cartridge files")
                {
                    Patterns = ["*.crt", "*.CRT", "*.bin", "*.BIN", "*.rom", "*.ROM"]
                },
                FilePickerFileTypes.All
            ]
        });

        IStorageFile? file = files.FirstOrDefault();
        if (file is null)
        {
            return;
        }

        bool wasRunning = PauseForUser();

        try
        {
            await using Stream stream = await file.OpenReadAsync();
            using MemoryStream memoryStream = new();
            await stream.CopyToAsync(memoryStream);

            InsertCartridge(memoryStream.ToArray());
            if (file.TryGetLocalPath() is { } fileName)
            {
                AddRecentFile(fileName);
            }

            UpdateDiagnosticsPanel($"Cartridge loaded: {file.Name}");
        }
        catch (Exception ex)
        {
            UpdateDiagnosticsPanel($"Cartridge load failed: {ex.Message}");
        }
        finally
        {
            ResumeForUser(wasRunning);
        }
    }

    private void OnCartridgeRemoveMenuItemClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        bool wasRunning = PauseForUser();

        lock (_coreLock)
        {
            _tvcCore.Memory.ClearCartridge();
            _hasCartridgeFile = false;
            _programName = NoProgramName;
            _session.ColdReset();
            _debugger.OnColdReset();
        }

        _audioQueue.Clear();
        RenderVideoFrame();
        UpdateDiagnosticsPanel("Cartridge removed");

        ResumeForUser(wasRunning);
    }

    private async void OnLoadFromGamebaseMenuItemClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        var dialog = new GamebaseBrowserDialog();
        bool? accepted = await dialog.ShowDialog<bool?>(this);
        if (accepted == true)
        {
            await LoadGamebaseProgram(dialog.SelectedFileName);
        }
    }

    private async void OnProgramLoadMenuItemClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        TopLevel? topLevel = GetTopLevel(this);
        if (topLevel is null)
        {
            return;
        }

        var files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Load TVC Program",
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("TVC program files")
                {
                    Patterns = ["*.cas", "*.CAS", "*.zip", "*.ZIP", "*.dsk", "*.DSK", "*.img", "*.IMG"]
                },
                FilePickerFileTypes.All
            ]
        });

        IStorageFile? file = files.FirstOrDefault();
        if (file is null)
        {
            return;
        }

        string? fileName = file.TryGetLocalPath();
        if (string.IsNullOrWhiteSpace(fileName))
        {
            UpdateDiagnosticsPanel("Program load failed: selected file is not a local file");
            return;
        }

        await LoadProgramFile(fileName, "Program", storage => storage.AutoStart);
    }

    private async void OnLoadBasicProgramMenuItemClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        TopLevel? topLevel = GetTopLevel(this);
        if (topLevel is null)
        {
            return;
        }

        var files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Load BASIC Program",
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("TVC BASIC text files")
                {
                    Patterns = ["*.bas", "*.BAS", "*.txt", "*.TXT"]
                },
                FilePickerFileTypes.All
            ]
        });

        IStorageFile? file = files.FirstOrDefault();
        if (file is null)
        {
            return;
        }

        string? fileName = file.TryGetLocalPath();
        if (string.IsNullOrWhiteSpace(fileName))
        {
            UpdateDiagnosticsPanel("BASIC load failed: selected file is not a local file");
            return;
        }

        bool wasRunning = PauseForUser();

        try
        {
            string sourceText = await File.ReadAllTextAsync(fileName, System.Text.Encoding.UTF8);
            PortableProgramStorage storage = PortableTvcBasicProgram.Tokenize(sourceText);

            ushort lomem = 0;
            ushort top = 0;
            lock (_coreLock)
            {
                var before = _tvcCore.Memory.GetBasicProgramPointers();
                if (before.Lomem < 0x100)
                {
                    UpdateDiagnosticsPanel("BASIC load failed: start the emulator and wait for the BASIC \"Ready.\" prompt before loading a program.");
                    return;
                }

                _tvcCore.Memory.LoadProgram(storage);
                _tvcCore.Cassette.ProgramFile = fileName;
                var after = _tvcCore.Memory.GetBasicProgramPointers();
                lomem = after.Lomem;
                top = after.Top;
            }

            AddRecentFile(fileName);
            UpdateDiagnosticsPanel($"BASIC program loaded: {Path.GetFileName(fileName)} ({storage.Length} bytes, LOMEM=0x{lomem:X4} TOP=0x{top:X4})");
        }
        catch (TvcBasicException ex)
        {
            UpdateDiagnosticsPanel($"BASIC load failed: {ex.Message}");
        }
        catch (Exception ex)
        {
            UpdateDiagnosticsPanel($"BASIC load failed: {ex.Message}");
        }
        finally
        {
            if (!_isRunning)
            {
                ResumeForUser(wasRunning);
            }
        }
    }

    private async void OnSaveBasicProgramMenuItemClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        TopLevel? topLevel = GetTopLevel(this);
        if (topLevel is null)
        {
            return;
        }

        IStorageFile? file = await topLevel.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Save BASIC Program",
            DefaultExtension = "bas",
            SuggestedFileName = "program.bas",
            FileTypeChoices =
            [
                new FilePickerFileType("TVC BASIC text files")
                {
                    Patterns = ["*.bas"]
                },
                FilePickerFileTypes.All
            ]
        });

        if (file is null)
        {
            return;
        }

        string? fileName = file.TryGetLocalPath();
        if (string.IsNullOrWhiteSpace(fileName))
        {
            UpdateDiagnosticsPanel("BASIC save failed: selected path is not a local file");
            return;
        }

        try
        {
            PortableProgramStorage storage;
            lock (_coreLock)
            {
                storage = _tvcCore.Memory.ExtractBasicProgram();
            }

            string sourceText = PortableTvcBasicProgram.Detokenize(storage.Data.AsSpan(0, storage.Length));

            var encoding = new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
            await File.WriteAllTextAsync(fileName, sourceText, encoding);

            UpdateDiagnosticsPanel($"BASIC program saved: {Path.GetFileName(fileName)}");
        }
        catch (Exception ex)
        {
            UpdateDiagnosticsPanel($"BASIC save failed: {ex.Message}");
        }
    }

    private async void OnLogPrinterMenuItemClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        TopLevel? topLevel = GetTopLevel(this);
        if (topLevel is null)
        {
            return;
        }

        IStorageFile? file = await topLevel.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Printer Log File",
            DefaultExtension = "txt",
            SuggestedFileName = "printer.txt",
            FileTypeChoices =
            [
                new FilePickerFileType("Text files")
                {
                    Patterns = ["*.txt"]
                },
                FilePickerFileTypes.All
            ]
        });

        if (file is null)
        {
            return;
        }

        string? fileName = file.TryGetLocalPath();
        if (string.IsNullOrWhiteSpace(fileName))
        {
            UpdateDiagnosticsPanel("Printer log start failed: selected path is not a local file");
            return;
        }

        try
        {
            lock (_coreLock)
            {
                _tvcCore.Printer.StartLogging(fileName);
            }

            UpdateDiagnosticsPanel($"Printer logging started: {Path.GetFileName(fileName)}");
        }
        catch (Exception ex)
        {
            UpdateDiagnosticsPanel($"Printer log start failed: {ex.Message}");
        }
    }

    private void OnStopPrinterLogMenuItemClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        lock (_coreLock)
        {
            _tvcCore.Printer.StopLogging();
        }

        UpdateDiagnosticsPanel("Printer logging stopped");
    }

    private async Task LoadGamebaseProgram(string fileName)
    {
        bool autostart = _windowPlacementSettings.LoadGamebaseSettings().Autostart;
        await LoadProgramFile(fileName, "GameBase", _ => autostart);
    }

    private async Task LoadProgramFile(string fileName, string sourceName, Func<PortableProgramStorage, bool> shouldAutostart)
    {
        if (string.IsNullOrWhiteSpace(fileName) || !File.Exists(fileName))
        {
            UpdateDiagnosticsPanel($"{sourceName} load failed: selected file is missing");
            return;
        }

        bool wasRunning = PauseForUser();
        bool autostart = false;

        try
        {
            PortableProgramStorage storage = await Task.Run(() => PortableTvcProgramFileLoader.Load(fileName));
            autostart = shouldAutostart(storage);

            // Booting clears the memory, so a machine that is still to boot must do it before the load.
            await Task.Run(() => _session.CompleteFastBoot());

            lock (_coreLock)
            {
                _tvcCore.Memory.LoadProgram(storage);
                _tvcCore.Cassette.ProgramFile = fileName;
            }

            AddRecentFile(fileName);
            UpdateDiagnosticsPanel($"{sourceName} loaded: {Path.GetFileName(fileName)}");

            if (autostart)
            {
                EnsureEmulationRunning();
                _session.TypeKeys(HostKey.R, HostKey.U, HostKey.N, HostKey.Return);
            }
        }
        catch (Exception ex)
        {
            UpdateDiagnosticsPanel($"{sourceName} load failed: {ex.Message}");
        }
        finally
        {
            if (!_isRunning)
            {
                ResumeForUser(wasRunning);
            }
        }
    }

    private void EnsureEmulationRunning()
    {
        if (_isRunning)
        {
            return;
        }

        ShowRunState(isRunning: true);
        StartEmulation();
    }

    /// <summary>Stops the machine for a command of the user.</summary>
    /// <returns>It has to go on afterwards.</returns>
    private bool PauseForUser()
    {
        bool wasRunning = IsRunningForUser;

        StopEmulation();
        ShowRunState(isRunning: false);

        return wasRunning;
    }

    private void ResumeForUser(bool wasRunning)
    {
        if (!wasRunning)
        {
            return;
        }

        ShowRunState(isRunning: true);
        StartEmulation();
    }

    private void OnClosing(object? sender, WindowClosingEventArgs e)
    {
        SaveWindowPlacement();
        SaveDockLayout();
        SaveToolbars();
        _windowPlacementSettings.SaveVolume(VolumeSlider.Value);
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        _displayPane.MouseInput -= OnDisplayMouseInput;
        _languageModel.Shutdown();
        _remoteDebug.Shutdown();
        _video?.Dispose(); // writes the file
        _session.Dispose();
        _tvcCore.Printer.StopLogging();
        lock (_coreLock)
        {
            _tvcCore.Expansions.SetInstalledExpansions([]); // the cards write their unsaved disks and flash memories
        }
    }

    private void OnRestoreMenuItemClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        WindowState = WindowState.Normal;
        UpdateMaximizeIcon();
    }

    private void OnMoveMenuItemClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        WindowMenu.Close();
        Focus();
    }

    private void OnSizeMenuItemClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        WindowMenu.Close();
        Focus();
    }

    private void OnMinimizeMenuItemClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        WindowState = WindowState.Minimized;
    }

    private void OnMaximizeMenuItemClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        WindowState = WindowState.Maximized;
        UpdateMaximizeIcon();
    }

    private void OnCloseMenuItemClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        Close();
    }

    private async void OnAboutMenuItemClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        var dialog = new AboutDialog();
        await dialog.ShowDialog(this);
    }

    private void OnCpmDiskImageEditorMenuItemClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        ToggleCpmDiskImageEditorPane();
    }

    private void OnFat12DiskImageEditorMenuItemClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        ToggleFat12DiskImageEditorPane();
    }

    private async void OnSetupMenuItemClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        AvaloniaAudioSettings originalAudioSettings = _windowPlacementSettings.LoadAudioSettings();
        AvaloniaInputConfigurationSettings originalInputSettings = _windowPlacementSettings.LoadInputConfiguration();
        bool wasRunning = PauseForUser();
        _isSetupOpen = true;

        try
        {
            var dialog = new SetupDialog(AvaloniaSetupCatalogFactory.CreateDefault(), _expansionHostServices);
            bool? accepted = await dialog.ShowDialog<bool?>(this);
            if (accepted == true)
            {
                AvaloniaTvcConfigurationSettings newTvcSettings = _windowPlacementSettings.LoadTvcConfiguration();
                AvaloniaExpansionSettings newExpansionSettings = _windowPlacementSettings.LoadExpansionSettings();
                AvaloniaAudioSettings newAudioSettings = _windowPlacementSettings.LoadAudioSettings();
                bool requiresColdRestart = dialog.RestartRequired;
                _session.FastBootEnabled = newTvcSettings.FastBoot;
                _tvcCore.ClockStretchingEnabled = newTvcSettings.ClockStretching;
                SetColourSwitch(newTvcSettings.ColourSwitch);
                LoadKeyMap();
                if (_windowPlacementSettings.LoadInputConfiguration() != originalInputSettings)
                {
                    lock (_coreLock)
                    {
                        ConfigureJoysticks();
                    }
                }

                if (requiresColdRestart)
                {
                    ApplyTvcConfigurationToCore(newTvcSettings);
                    ApplyExpansionSettingsToCore(newExpansionSettings);
                    _session.ColdReset();
                    _programName = NoProgramName;
                    _debugger.OnColdReset();
                    RefreshDisplayMouseCaptureState();
                    _audioQueue.Clear();
                    RenderVideoFrame();
                    UpdateDiagnosticsPanel("Setup applied; cold restart completed");
                }
                else
                {
                    UpdateDiagnosticsPanel("Setup applied");
                }

                if (!originalAudioSettings.Equals(newAudioSettings))
                {
                    _session.SetAudioOutput(CreateAudioOutput(newAudioSettings));
                }
            }
        }
        finally
        {
            _isSetupOpen = false;
            ResumeForUser(wasRunning);
        }
    }

    private void OnInterruptMarkerOffMenuItemClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        SetInterruptMarkerMode(TvcInterruptMarkerMode.Off);
    }

    private void OnInterruptMarkerLeftArrowMenuItemClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        SetInterruptMarkerMode(TvcInterruptMarkerMode.LeftArrow);
    }

    private void OnInterruptMarkerRightArrowMenuItemClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        SetInterruptMarkerMode(TvcInterruptMarkerMode.RightArrow);
    }

    private void OnInterruptMarkerHorizontalLineMenuItemClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        SetInterruptMarkerMode(TvcInterruptMarkerMode.HorizontalLine);
    }

    private void OnDarkThemeMenuItemClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        SetThemeMode(AvaloniaThemeMode.Dark);
    }

    private void OnLightThemeMenuItemClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        SetThemeMode(AvaloniaThemeMode.Light);
    }

    private void OnTimingPaneMenuItemClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        ToggleToolPane(_timingTool);
    }

    private void OnRegisterPaneMenuItemClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        ToggleToolPane(_registerTool);
    }

    private void OnM6845PaneMenuItemClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        ToggleToolPane(_m6845Tool);
    }

    private void OnAudioPaneMenuItemClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        ToggleToolPane(_audioTool);
    }

    private void OnMemoryStatusPaneMenuItemClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        ToggleToolPane(_memoryStatusTool);
    }

    private void OnExecutionHistoryPaneMenuItemClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        ToggleToolPane(_executionHistoryTool);
    }

    private async void OnPluginConfigMenuItemClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        var dialog = new Dialogs.PluginConfigDialog();
        await dialog.ShowDialog(this);
    }

    private void OnAsmEditorMenuItemClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e) =>
        ToggleDockable(_asmEditorTool);

    private void OnProjectManagerMenuItemClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e) =>
        ToggleDockable(_projectManagerTool);

    private void OnErrorListMenuItemClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e) =>
        ToggleDockable(_errorListTool);

    private void OnIdeNewProjectClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        ActivateDockable(_projectManagerTool);
        _ideController.NewProjectCommand.Execute(null);
    }

    private void OnIdeNewBasicProjectClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        ActivateDockable(_projectManagerTool);
        _ideController.NewBasicProjectCommand.Execute(null);
    }

    private void OnIdeOpenProjectClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        ActivateDockable(_projectManagerTool);
        _ideController.OpenProjectCommand.Execute(null);
    }

    private void OnIdeSaveProjectClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e) =>
        _ideController.SaveProjectCommand.Execute(null);

    private void OnIdeBuildClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e) =>
        _ideController.BuildCommand.Execute(null);

    /// <summary>Shows a hidden IDE/tool dockable and focuses it, or hides it if already visible.</summary>
    private void ToggleDockable(IDockable? dockable)
    {
        if (dockable is null)
        {
            return;
        }

        if (IsDockableVisible(dockable))
        {
            _dockFactory.HideDockable(dockable);
        }
        else
        {
            _dockFactory.RestoreDockable(dockable);
            _dockFactory.SetActiveDockable(dockable);
        }

        UpdateDockMenuState();
    }

    /// <summary>Ensures a dockable is visible and focused (used when a command needs its pane in front).</summary>
    private void ActivateDockable(IDockable? dockable)
    {
        if (dockable is null)
        {
            return;
        }

        _dockFactory.RestoreDockable(dockable);
        _dockFactory.SetActiveDockable(dockable);
        UpdateDockMenuState();
    }

    private void OnBasicEditorMenuItemClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (_basicEditorTool is null)
        {
            return;
        }

        if (IsDockableVisible(_basicEditorTool))
        {
            _dockFactory.HideDockable(_basicEditorTool);
        }
        else
        {
            _dockFactory.RestoreDockable(_basicEditorTool);
            _dockFactory.SetActiveDockable(_basicEditorTool);
        }

        UpdateDockMenuState();
    }

    private void OnBasicEditorReadFromTvc(object? sender, EventArgs e)
    {
        try
        {
            PortableProgramStorage storage;
            lock (_coreLock)
            {
                storage = _tvcCore.Memory.ExtractBasicProgram();
            }

            string text = PortableTvcBasicProgram.Detokenize(storage.Data.AsSpan(0, storage.Length));
            _basicEditorPane.SetText(text);
            _basicEditorPane.StatusText = $"Read {storage.Length} bytes from TVC memory";
        }
        catch (Exception ex)
        {
            _basicEditorPane.StatusText = $"Read from TVC failed: {ex.Message}";
        }
    }

    /// <summary>Compiles the BASIC editor's text without a project, loads the code and starts it.</summary>
    private void OnBasicEditorCompileAndRun(object? sender, string text)
    {
        YATE.Basic.BasicCompilation compilation = YATE.Basic.BasicCompiler.Compile(text);
        _ideController.ErrorsViewModel.Clear();
        foreach (YATE.Ide.Contracts.Diagnostic diagnostic in compilation.Diagnostics)
        {
            _ideController.ErrorsViewModel.Add(diagnostic);
        }

        if (!compilation.Success)
        {
            _basicEditorPane.StatusText = "Not compiled: see the Error List.";
            ActivateDockable(_errorListTool);
            return;
        }

        _basicEditorPane.StatusText = $"Compiled: {compilation.Code.Length} bytes at {compilation.EntryAddress:X4}h.";
        _debugger.RunProgram(compilation.Segments, compilation.DebugInfo);
    }

    private void OnBasicEditorSendToTvc(object? sender, string text)
    {
        bool wasRunning = PauseForUser();

        try
        {
            PortableProgramStorage storage = PortableTvcBasicProgram.Tokenize(text);

            ushort lomem = 0;
            ushort top = 0;
            lock (_coreLock)
            {
                var before = _tvcCore.Memory.GetBasicProgramPointers();
                if (before.Lomem < 0x100)
                {
                    _basicEditorPane.StatusText = "Send failed: start the emulator and wait for the BASIC \"Ready.\" prompt first.";
                    return;
                }

                _tvcCore.Memory.LoadProgram(storage);
                var after = _tvcCore.Memory.GetBasicProgramPointers();
                lomem = after.Lomem;
                top = after.Top;
            }

            _basicEditorPane.StatusText = $"Sent {storage.Length} bytes to TVC memory (LOMEM=0x{lomem:X4} TOP=0x{top:X4})";
        }
        catch (TvcBasicException ex)
        {
            _basicEditorPane.StatusText = $"Send to TVC failed: {ex.Message}";
        }
        catch (Exception ex)
        {
            _basicEditorPane.StatusText = $"Send to TVC failed: {ex.Message}";
        }
        finally
        {
            if (!_isRunning)
            {
                ResumeForUser(wasRunning);
            }
        }
    }

    private IDockable? _lastFocusedDockable;

    // Drives autosync from the docking system's focus, because the emulator captures keyboard input at
    // the window level (so plain control focus never leaves the editor when switching to the emulator).
    private void OnFocusedDockableChanged(object? sender, Dock.Model.Core.Events.FocusedDockableChangedEventArgs e)
    {
        if (_basicEditorTool is null)
        {
            return;
        }

        bool wasEditor = ReferenceEquals(_lastFocusedDockable, _basicEditorTool);
        bool isEditor = ReferenceEquals(e.Dockable, _basicEditorTool);
        _lastFocusedDockable = e.Dockable;

        if (!_basicEditorPane.IsAutoSyncEnabled || _basicEditorPane.SuppressAutoSync)
        {
            return;
        }

        // While floated, autosync is driven by the floating window's activation, not by docking focus.
        if (_basicEditorPane.IsFloating)
        {
            return;
        }

        if (wasEditor && !isEditor)
        {
            OnBasicEditorAutoSyncSend(this, _basicEditorPane.GetText());
        }
        else if (!wasEditor && isEditor)
        {
            OnBasicEditorAutoSyncRead(this, EventArgs.Empty);
        }
    }

    private void OnDockableHiddenOrClosed(object? sender, IDockable e)
    {
        Dispatcher.UIThread.Post(() =>
        {
            UpdateDockMenuState();
            UpdateDebugSnapshotSubscriptions();
        });
    }

    // Autosync: best-effort commit of the editor to TVC memory when the editor loses focus.
    // Silent on failure (invalid BASIC being edited, or machine not at the BASIC prompt), and does not
    // pause the emulator (the write happens under the core lock, between frames).
    private void OnBasicEditorAutoSyncSend(object? sender, string text)
    {
        PortableProgramStorage storage;
        try
        {
            storage = PortableTvcBasicProgram.Tokenize(text);
        }
        catch (TvcBasicException)
        {
            return; // the editor currently holds invalid BASIC; leave memory untouched
        }

        lock (_coreLock)
        {
            if (_tvcCore.Memory.GetBasicProgramPointers().Lomem < 0x100)
            {
                return; // machine not ready
            }

            _tvcCore.Memory.LoadProgram(storage);
        }

        _basicEditorPane.StatusText = "Auto-sync: sent to TVC memory";
    }

    // Autosync: best-effort refresh of the editor from TVC memory when the editor regains focus.
    // Skips (does not clobber the editor) when the machine is not ready or memory holds no program.
    private void OnBasicEditorAutoSyncRead(object? sender, EventArgs e)
    {
        PortableProgramStorage storage;
        lock (_coreLock)
        {
            if (_tvcCore.Memory.GetBasicProgramPointers().Lomem < 0x100)
            {
                return;
            }

            storage = _tvcCore.Memory.ExtractBasicProgram();
        }

        if (storage.Length <= 1)
        {
            return; // empty program (just the terminator) — don't wipe the editor
        }

        string text = PortableTvcBasicProgram.Detokenize(storage.Data.AsSpan(0, storage.Length));
        _basicEditorPane.SetText(text);
        _basicEditorPane.StatusText = "Auto-sync: refreshed from TVC memory";
    }

    private void ToggleCpmDiskImageEditorPane()
    {
        if (_cpmDiskImageEditorTool is null)
        {
            return;
        }

        if (IsDockableVisible(_cpmDiskImageEditorTool))
        {
            SaveCpmDiskImageEditorWindowPlacement();
            _dockFactory.HideDockable(_cpmDiskImageEditorTool);
            UpdateDockMenuState();
            return;
        }

        FloatingDockWindowPlacement placement = _windowPlacementSettings.LoadCpmDiskImageEditorWindowPlacement();
        _dockFactory.RestoreDockable(_cpmDiskImageEditorTool);
        EnsureCpmDiskImageEditorDockableVisible();

        if (placement.Floating)
        {
            FloatCpmDiskImageEditorPane(placement);
        }
        else
        {
            _dockFactory.SetActiveDockable(_cpmDiskImageEditorTool);
        }

        UpdateDockMenuState();
    }

    private void ToggleFat12DiskImageEditorPane()
    {
        if (_fat12DiskImageEditorTool is null)
        {
            return;
        }

        if (IsDockableVisible(_fat12DiskImageEditorTool))
        {
            SaveFat12DiskImageEditorWindowPlacement();
            _dockFactory.HideDockable(_fat12DiskImageEditorTool);
            UpdateDockMenuState();
            return;
        }

        FloatingDockWindowPlacement placement = _windowPlacementSettings.LoadFat12DiskImageEditorWindowPlacement();
        _dockFactory.RestoreDockable(_fat12DiskImageEditorTool);
        EnsureFat12DiskImageEditorDockableVisible();

        if (placement.Floating)
        {
            FloatFat12DiskImageEditorPane(placement);
        }
        else
        {
            _dockFactory.SetActiveDockable(_fat12DiskImageEditorTool);
        }

        UpdateDockMenuState();
    }

    private void EnsureCpmDiskImageEditorDockableVisible()
    {
        if (_cpmDiskImageEditorTool is null)
        {
            return;
        }

        CpmDiskImageEditorDockPlacement placement = _windowPlacementSettings.LoadDockLayout().CpmDiskImageEditorDockPlacement;

        if (placement == CpmDiskImageEditorDockPlacement.Documents && _documentDock is not null)
        {
            EnsureDockableInDock(_documentDock, _cpmDiskImageEditorTool);
            return;
        }

        if (IsSideToolPlacement(placement))
        {
            EnsureCpmDiskImageEditorSideDock(ToDockSide(placement));
            if (_cpmDiskImageEditorDock is not null)
            {
                EnsureDockableInDock(_cpmDiskImageEditorDock, _cpmDiskImageEditorTool);
                return;
            }
        }

        EnsureToolDockableVisible(_cpmDiskImageEditorTool);
    }

    private void EnsureFat12DiskImageEditorDockableVisible()
    {
        if (_fat12DiskImageEditorTool is null)
        {
            return;
        }

        CpmDiskImageEditorDockPlacement placement = _windowPlacementSettings.LoadDockLayout().Fat12DiskImageEditorDockPlacement;

        if (placement == CpmDiskImageEditorDockPlacement.Documents && _documentDock is not null)
        {
            EnsureDockableInDock(_documentDock, _fat12DiskImageEditorTool);
            return;
        }

        if (IsSideToolPlacement(placement))
        {
            EnsureFat12DiskImageEditorSideDock(ToDockSide(placement));
            if (_fat12DiskImageEditorDock is not null)
            {
                EnsureDockableInDock(_fat12DiskImageEditorDock, _fat12DiskImageEditorTool);
                return;
            }
        }

        EnsureToolDockableVisible(_fat12DiskImageEditorTool);
    }

    private void EnsureCpmDiskImageEditorSideDock(AvaloniaDockSide side)
    {
        if (_mainDock is null || _cpmDiskImageEditorDock is not null)
        {
            return;
        }

        _cpmDiskImageEditorDock = new ToolDock
        {
            Id = "CpmDiskImageEditorTools",
            Title = "Tools",
            Alignment = ToDockAlignment(side),
            VisibleDockables = _dockFactory.CreateList<IDockable>(),
            CanDrag = true,
            CanDrop = true,
            DockCapabilityOverrides = CreateCapabilityOverrides(
                canClose: true,
                canPin: true,
                canFloat: true,
                canDrag: true,
                canDrop: true),
            DockCapabilityPolicy = CreateCapabilityPolicy(
                canClose: true,
                canPin: true,
                canFloat: true,
                canDrag: true,
                canDrop: true),
            Proportion = AvaloniaDockLayoutSettings.Default.TimingProportion
        };

        RebuildMainDockablesWithToolSideDocks();
    }

    private void EnsureFat12DiskImageEditorSideDock(AvaloniaDockSide side)
    {
        if (_mainDock is null || _fat12DiskImageEditorDock is not null)
        {
            return;
        }

        if (_cpmDiskImageEditorDock is not null && ToDockSide(_cpmDiskImageEditorDock.Alignment) == side)
        {
            _fat12DiskImageEditorDock = _cpmDiskImageEditorDock;
            return;
        }

        _fat12DiskImageEditorDock = new ToolDock
        {
            Id = "Fat12DiskImageEditorTools",
            Title = "Tools",
            Alignment = ToDockAlignment(side),
            VisibleDockables = _dockFactory.CreateList<IDockable>(),
            CanDrag = true,
            CanDrop = true,
            DockCapabilityOverrides = CreateCapabilityOverrides(
                canClose: true,
                canPin: true,
                canFloat: true,
                canDrag: true,
                canDrop: true),
            DockCapabilityPolicy = CreateCapabilityPolicy(
                canClose: true,
                canPin: true,
                canFloat: true,
                canDrag: true,
                canDrop: true),
            Proportion = AvaloniaDockLayoutSettings.Default.TimingProportion
        };

        RebuildMainDockablesWithToolSideDocks();
    }

    private void RebuildMainDockablesWithToolSideDocks()
    {
        if (_mainDock is null || _documentDock is null || _toolDock is null)
        {
            return;
        }

        AvaloniaDockSide timingDockSide = ToDockSide(_toolDock.Alignment);
        _mainDock.VisibleDockables = CreateMainDockables(_documentDock, _toolDock, _cpmDiskImageEditorDock, _fat12DiskImageEditorDock, timingDockSide);
    }

    private void EnsureDockableInDock(IDock dock, IDockable dockable)
    {
        if (dock.VisibleDockables is null)
        {
            dock.VisibleDockables = _dockFactory.CreateList<IDockable>();
        }

        if (!dock.VisibleDockables.Any(item => item.Id == dockable.Id))
        {
            dock.VisibleDockables.Add(dockable);
        }

        _rootDock?.HiddenDockables?.Remove(dockable);
        dockable.Owner = dock;
        dock.ActiveDockable = dockable;
    }

    private void FloatCpmDiskImageEditorPane(FloatingDockWindowPlacement placement)
    {
        if (_cpmDiskImageEditorTool is null)
        {
            return;
        }

        IDock? sourceDock = _cpmDiskImageEditorTool.Owner as IDock ?? _toolDock;
        if (sourceDock is null)
        {
            return;
        }

        _dockFactory.SplitToWindow(
            sourceDock,
            _cpmDiskImageEditorTool,
            placement.X,
            placement.Y,
            Math.Max(320, placement.Width),
            Math.Max(240, placement.Height));

        IDockWindow? window = FindCpmDiskImageEditorWindow();
        if (window is not null)
        {
            window.WindowState = placement.State == DockWindowState.Minimized
                ? DockWindowState.Normal
                : placement.State;
        }
    }

    private void SaveCpmDiskImageEditorWindowPlacement()
    {
        FloatingDockWindowPlacement previous = _windowPlacementSettings.LoadCpmDiskImageEditorWindowPlacement();
        IDockWindow? window = FindCpmDiskImageEditorWindow();

        if (window is null)
        {
            _windowPlacementSettings.SaveCpmDiskImageEditorWindowPlacement(previous with { Floating = false });
            return;
        }

        DockWindowState state = window.WindowState == DockWindowState.Minimized
            ? DockWindowState.Normal
            : window.WindowState;

        _windowPlacementSettings.SaveCpmDiskImageEditorWindowPlacement(new FloatingDockWindowPlacement(
            true,
            state,
            NormalizeDockDimension(window.Width, previous.Width),
            NormalizeDockDimension(window.Height, previous.Height),
            NormalizeDockCoordinate(window.X, previous.X),
            NormalizeDockCoordinate(window.Y, previous.Y)));
    }

    private IDockWindow? FindCpmDiskImageEditorWindow()
    {
        if (_rootDock?.Windows is null || _cpmDiskImageEditorTool is null)
        {
            return null;
        }

        return _rootDock.Windows.FirstOrDefault(window =>
            string.Equals(window.Owner?.Id, _cpmDiskImageEditorTool.Id, StringComparison.OrdinalIgnoreCase) ||
            DockableTreeContains(window.Layout, _cpmDiskImageEditorTool.Id));
    }

    private void FloatFat12DiskImageEditorPane(FloatingDockWindowPlacement placement)
    {
        if (_fat12DiskImageEditorTool is null)
        {
            return;
        }

        IDock? sourceDock = _fat12DiskImageEditorTool.Owner as IDock ?? _toolDock;
        if (sourceDock is null)
        {
            return;
        }

        _dockFactory.SplitToWindow(
            sourceDock,
            _fat12DiskImageEditorTool,
            placement.X,
            placement.Y,
            Math.Max(320, placement.Width),
            Math.Max(240, placement.Height));

        IDockWindow? window = FindFat12DiskImageEditorWindow();
        if (window is not null)
        {
            window.WindowState = placement.State == DockWindowState.Minimized
                ? DockWindowState.Normal
                : placement.State;
        }
    }

    private void SaveFat12DiskImageEditorWindowPlacement()
    {
        FloatingDockWindowPlacement previous = _windowPlacementSettings.LoadFat12DiskImageEditorWindowPlacement();
        IDockWindow? window = FindFat12DiskImageEditorWindow();

        if (window is null)
        {
            _windowPlacementSettings.SaveFat12DiskImageEditorWindowPlacement(previous with { Floating = false });
            return;
        }

        DockWindowState state = window.WindowState == DockWindowState.Minimized
            ? DockWindowState.Normal
            : window.WindowState;

        _windowPlacementSettings.SaveFat12DiskImageEditorWindowPlacement(new FloatingDockWindowPlacement(
            true,
            state,
            NormalizeDockDimension(window.Width, previous.Width),
            NormalizeDockDimension(window.Height, previous.Height),
            NormalizeDockCoordinate(window.X, previous.X),
            NormalizeDockCoordinate(window.Y, previous.Y)));
    }

    private IDockWindow? FindFat12DiskImageEditorWindow()
    {
        if (_rootDock?.Windows is null || _fat12DiskImageEditorTool is null)
        {
            return null;
        }

        return _rootDock.Windows.FirstOrDefault(window =>
            string.Equals(window.Owner?.Id, _fat12DiskImageEditorTool.Id, StringComparison.OrdinalIgnoreCase) ||
            DockableTreeContains(window.Layout, _fat12DiskImageEditorTool.Id));
    }

    private static bool DockableTreeContains(IDockable? dockable, string id)
    {
        if (dockable is null)
        {
            return false;
        }

        if (string.Equals(dockable.Id, id, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (dockable is IDock dock)
        {
            if (dock.VisibleDockables?.Any(child => DockableTreeContains(child, id)) == true)
            {
                return true;
            }
        }

        return false;
    }

    private static double NormalizeDockDimension(double value, double fallback)
    {
        return double.IsNaN(value) || double.IsInfinity(value) || value <= 0
            ? fallback
            : value;
    }

    private static double NormalizeDockCoordinate(double value, double fallback)
    {
        return double.IsNaN(value) || double.IsInfinity(value)
            ? fallback
            : value;
    }

    private void ToggleToolPane(Tool? tool)
    {
        if (tool is null)
        {
            return;
        }

        if (IsDockableVisible(tool))
        {
            _dockFactory.HideDockable(tool);
            UpdateDockMenuState();
            UpdateDebugSnapshotSubscriptions();
        }
        else
        {
            _dockFactory.RestoreDockable(tool);
            EnsureToolDockableVisible(tool);
            _dockFactory.SetActiveDockable(tool);
            UpdateDockMenuState();
            UpdateDebugSnapshotSubscriptions();

            if (tool == _registerTool)
            {
                UpdateRegisterPaneFromLatestSnapshot();
            }

            if (tool == _m6845Tool)
            {
                UpdateM6845PaneFromLatestSnapshot();
            }

            if (tool == _audioTool)
            {
                UpdateAudioPaneFromLatestSnapshot();
            }

            if (tool == _memoryStatusTool)
            {
                UpdateMemoryStatusPaneFromLatestSnapshot();
            }

            if (tool == _executionHistoryTool)
            {
                UpdateExecutionHistoryPaneFromLatestSnapshot();
            }
        }
    }

    private void EnsureToolDockableVisible(Tool tool)
    {
        if (_toolDock is null)
        {
            return;
        }

        if (_toolDock.VisibleDockables is null)
        {
            _toolDock.VisibleDockables = _dockFactory.CreateList<IDockable>();
        }

        if (!_toolDock.VisibleDockables.Any(dockable => dockable.Id == tool.Id))
        {
            _toolDock.VisibleDockables.Add(tool);
        }

        _rootDock?.HiddenDockables?.Remove(tool);
        tool.Owner = _toolDock;
        _toolDock.ActiveDockable = tool;
    }

    private void SetThemeMode(AvaloniaThemeMode mode)
    {
        if (_themeMode == mode)
        {
            return;
        }

        _themeMode = mode;
        if (Application.Current is not null)
        {
            AvaloniaThemeManager.Apply(Application.Current, mode);
        }

        _windowPlacementSettings.SaveThemeMode(mode);
        UpdateThemeMenuState();
    }

    private void UpdateThemeMenuState()
    {
        DarkThemeMenuItem.Icon = _themeMode == AvaloniaThemeMode.Dark ? "●" : null;
        LightThemeMenuItem.Icon = _themeMode == AvaloniaThemeMode.Light ? "●" : null;
    }

    private void UpdateDockMenuState()
    {
        TimingPaneMenuItem.Icon = IsTimingPaneVisible() ? "●" : null;
        RegisterPaneMenuItem.Icon = IsRegisterPaneVisible() ? "●" : null;
        M6845PaneMenuItem.Icon = IsM6845PaneVisible() ? "●" : null;
        AudioPaneMenuItem.Icon = IsAudioPaneVisible() ? "●" : null;
        MemoryStatusPaneMenuItem.Icon = IsMemoryStatusPaneVisible() ? "●" : null;
        ExecutionHistoryPaneMenuItem.Icon = IsExecutionHistoryPaneVisible() ? "●" : null;
        BasicEditorPaneMenuItem.Icon = IsBasicEditorPaneVisible() ? "●" : null;
        CpmDiskImageEditorPaneMenuItem.Icon = IsCpmDiskImageEditorPaneVisible() ? "●" : null;
        Fat12DiskImageEditorPaneMenuItem.Icon = IsDockableVisible(_fat12DiskImageEditorTool) ? "●" : null;
        AsmEditorPaneMenuItem.Icon = IsDockableVisible(_asmEditorTool) ? "●" : null;
        ProjectManagerPaneMenuItem.Icon = IsDockableVisible(_projectManagerTool) ? "●" : null;
        ErrorListPaneMenuItem.Icon = IsDockableVisible(_errorListTool) ? "●" : null;

        UpdateDebugMenuState();
        bool hasExpansionWindows = _expansionToolMenuItems.Count > 0;
        ExpansionWindowsMenuItem.IsVisible = true;
        ExpansionWindowsMenuItem.IsEnabled = hasExpansionWindows;
        foreach ((string toolId, MenuItem menuItem) in _expansionToolMenuItems)
        {
            menuItem.Icon = _expansionTools.TryGetValue(toolId, out Tool? tool) && IsDockableVisible(tool)
                ? "●"
                : null;
        }
    }

    private void UpdateDebugSnapshotSubscriptions()
    {
        lock (_coreLock)
        {
            _tvcCore.RegisterSnapshotsEnabled = IsRegisterPaneVisible();
            _tvcCore.M6845SnapshotsEnabled = IsM6845PaneVisible();
            _tvcCore.AudioSnapshotsEnabled = IsAudioPaneVisible();
            _tvcCore.MemoryStatusSnapshotsEnabled = IsMemoryStatusPaneVisible();
            _tvcCore.ExecutionHistorySnapshotsEnabled = IsExecutionHistoryPaneVisible();
            _tvcCore.PublishDebugSnapshotsNow();
        }
    }

    private void SetInterruptMarkerMode(TvcInterruptMarkerMode mode)
    {
        lock (_coreLock)
        {
            _tvcCore.Video.InterruptMarkerMode = mode;
        }

        UpdateInterruptMarkerMenuState();
        if (!_isRunning)
        {
            RenderVideoFrame();
        }
    }

    private void UpdateInterruptMarkerMenuState()
    {
        TvcInterruptMarkerMode mode;
        lock (_coreLock)
        {
            mode = _tvcCore.Video.InterruptMarkerMode;
        }

        InterruptMarkerOffMenuItem.Icon = mode == TvcInterruptMarkerMode.Off ? "●" : null;
        InterruptMarkerLeftArrowMenuItem.Icon = mode == TvcInterruptMarkerMode.LeftArrow ? "●" : null;
        InterruptMarkerRightArrowMenuItem.Icon = mode == TvcInterruptMarkerMode.RightArrow ? "●" : null;
        InterruptMarkerHorizontalLineMenuItem.Icon = mode == TvcInterruptMarkerMode.HorizontalLine ? "●" : null;
    }

    /// <summary>The switch at the back: programs read it, and the TV pictures lose their colour.</summary>
    private void SetColourSwitch(bool colour)
    {
        lock (_coreLock)
        {
            _tvcCore.ColourSwitch = colour;
        }

        TvcScreen.HasColourSignal = colour;
        foreach (TvcScreen screen in this.GetVisualDescendants().OfType<TvcScreen>())
        {
            screen.InvalidateVisual();
        }
    }

    private void ApplyTvcConfigurationToCore(AvaloniaTvcConfigurationSettings settings)
    {
        PortableRomSet romSet = LoadConfiguredRomSet(settings);
        lock (_coreLock)
        {
            _session.FastBootEnabled = settings.FastBoot;
            _tvcCore.ClockStretchingEnabled = settings.ClockStretching;
            SetColourSwitch(settings.ColourSwitch);
            _tvcCore.Memory.HardwareVersion = ToPortableHardwareVersion(settings.HardwareVersion);
            _tvcCore.Memory.LoadRom(romSet);
        }
    }

    private void ApplyExpansionSettingsToCore(AvaloniaExpansionSettings settings)
    {
        var pluginCatalog = new AvaloniaExpansionPluginCatalog(AvaloniaExpansionPluginCatalog.DefaultExpansionDirectory);
        List<ResolvedExpansionToolWindow> toolWindows = new();
        List<ResolvedExpansionConfig> configMenus = new();
        var runtimeExpansions = pluginCatalog
            .Discover()
            .Where(plugin => settings.IsActive(plugin.Id))
            .Select(plugin =>
            {
                AvaloniaActiveExpansionSettings? activeExpansion = settings.GetActiveExpansion(plugin.Id);
                Dictionary<string, string> pluginSettings = activeExpansion?.Properties is null
                    ? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                    : activeExpansion.Value.Properties.ToDictionary(
                        property => property.Key,
                        property => property.Value,
                        StringComparer.OrdinalIgnoreCase);
                if (activeExpansion is not null)
                {
                    pluginSettings["SlotIndex"] = activeExpansion.Value.SlotIndex.ToString(System.Globalization.CultureInfo.InvariantCulture);
                }

                foreach (AvaloniaExpansionToolWindowInfo toolWindow in plugin.Plugin.GetToolWindows(pluginSettings, _expansionHostServices))
                {
                    if (string.IsNullOrWhiteSpace(toolWindow.Id))
                    {
                        continue;
                    }

                    string uniqueId = $"{plugin.Id}:{toolWindow.Id}";
                    string menuText = string.IsNullOrWhiteSpace(toolWindow.MenuText)
                        ? toolWindow.Title
                        : toolWindow.MenuText;
                    toolWindows.Add(new ResolvedExpansionToolWindow(
                        uniqueId,
                        toolWindow.Title,
                        menuText,
                        toolWindow.IsVisibleByDefault,
                        toolWindow.CreateContent));
                }

                IPortableTvcExpansion runtimeExpansion = plugin.Plugin.CreateRuntimeExpansion(
                    pluginSettings,
                    _expansionHostServices);

                if (runtimeExpansion is IPortableTvcConfigurableExpansion configurable)
                {
                    configMenus.Add(new ResolvedExpansionConfig(plugin.Id, plugin.DisplayName, configurable));
                }

                return runtimeExpansion;
            })
            .ToArray();

        lock (_coreLock)
        {
            _tvcCore.Expansions.SetInstalledExpansions(runtimeExpansions);
        }

        RefreshDisplayMouseCaptureState();

        SyncExpansionToolWindows(toolWindows);
        SyncExpansionConfigMenus(configMenus);
    }

    /// <summary>
    /// Rebuilds the per-card groups under the Config menu for the currently installed expansions that
    /// expose live runtime configuration. Called after every SetInstalledExpansions, which creates
    /// fresh runtime instances, so the previous groups and their event subscriptions are torn down
    /// first.
    /// </summary>
    private void SyncExpansionConfigMenus(IReadOnlyList<ResolvedExpansionConfig> configMenus)
    {
        ItemCollection configItems = ConfigMenuItem.Items;

        foreach (KeyValuePair<string, MenuItem> group in _expansionConfigMenuGroups)
        {
            configItems.Remove(group.Value);
        }

        _expansionConfigMenuGroups.Clear();
        _expansionConfigChangedHandlers.Clear();

        foreach (ResolvedExpansionConfig configMenu in configMenus)
        {
            var group = new MenuItem { Header = configMenu.DisplayName };
            RebuildExpansionConfigGroup(group, configMenu.Configurable);

            void OnConfigurationChanged(object? sender, EventArgs e)
            {
                Dispatcher.UIThread.Post(() =>
                {
                    RebuildExpansionConfigGroup(group, configMenu.Configurable);
                    PersistExpansionRuntimeSettings(configMenu.ExpansionId, configMenu.Configurable);
                    RefreshDisplayMouseCaptureState();
                });
            }

            configMenu.Configurable.ConfigurationChanged += OnConfigurationChanged;
            _expansionConfigChangedHandlers[configMenu.ExpansionId] = OnConfigurationChanged;
            _expansionConfigMenuGroups[configMenu.ExpansionId] = group;
            configItems.Add(group);
        }

        ConfigExpansionSeparator.IsVisible = _expansionConfigMenuGroups.Count > 0;
    }

    private void RebuildExpansionConfigGroup(MenuItem group, IPortableTvcConfigurableExpansion configurable)
    {
        group.Items.Clear();
        foreach (PortableTvcExpansionMenuItem item in configurable.GetMenuItems())
        {
            group.Items.Add(CreateExpansionConfigMenuItem(item));
        }
    }

    private MenuItem CreateExpansionConfigMenuItem(PortableTvcExpansionMenuItem descriptor)
    {
        var menuItem = new MenuItem
        {
            Header = new TextBlock { Text = descriptor.Text }, // a text of its own keeps underscores
            IsEnabled = descriptor.IsEnabled,
            Icon = descriptor.IsChecked ? "●" : null
        };

        if (descriptor.Items is { Count: > 0 })
        {
            foreach (PortableTvcExpansionMenuItem child in descriptor.Items)
            {
                menuItem.Items.Add(CreateExpansionConfigMenuItem(child));
            }
        }
        else if (descriptor.Invoke is { } invoke)
        {
            menuItem.Click += (_, _) =>
            {
                lock (_coreLock)
                {
                    invoke();
                }
            };
        }

        else if (descriptor.InvokeWithPath is { } invokeWithPath)
        {
            menuItem.Click += async (_, _) =>
            {
                if (await PickPathAsync(descriptor.Text.TrimEnd('.'), descriptor.FilePatterns, descriptor.SavesFile) is not { } path)
                {
                    return;
                }

                lock (_coreLock)
                {
                    invokeWithPath(path);
                }
            };
        }

        return menuItem;
    }

    /// <param name="filePatterns">Null for a folder.</param>
    private async Task<string?> PickPathAsync(string title, IReadOnlyList<string>? filePatterns, bool savesFile = false)
    {
        if (savesFile && filePatterns is { Count: > 0 })
        {
            string extension = Path.GetExtension(filePatterns[0]).TrimStart('.');
            IStorageFile? file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = title,
                DefaultExtension = extension,
                SuggestedFileName = "card." + extension,
                FileTypeChoices = [new FilePickerFileType("Supported files") { Patterns = filePatterns }]
            });

            return file?.TryGetLocalPath();
        }

        if (filePatterns is null)
        {
            var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = title });

            return folders.FirstOrDefault()?.TryGetLocalPath();
        }

        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title,
            FileTypeFilter = [new FilePickerFileType("Supported files") { Patterns = filePatterns }, FilePickerFileTypes.All]
        });

        return files.FirstOrDefault()?.TryGetLocalPath();
    }

    /// <summary>
    /// Persists a running card's live configuration (e.g. its USB mode) into the expansion's stored
    /// Properties in the config file, so it is remembered across restarts without being shown on the
    /// Setup screen.
    /// </summary>
    private void PersistExpansionRuntimeSettings(string expansionId, IPortableTvcConfigurableExpansion configurable)
    {
        IReadOnlyDictionary<string, string> persistentSettings = configurable.GetPersistentSettings();
        if (persistentSettings.Count == 0)
        {
            return;
        }

        AvaloniaExpansionSettings current = _windowPlacementSettings.LoadExpansionSettings();
        AvaloniaExpansionSettings updated = current.WithMergedActiveProperties(expansionId, persistentSettings);
        if (!updated.ContentEquals(current))
        {
            _windowPlacementSettings.SaveExpansionSettings(updated);
        }
    }

    private void SyncExpansionToolWindows(IReadOnlyList<ResolvedExpansionToolWindow> toolWindows)
    {
        HashSet<string> requiredIds = toolWindows
            .Select(toolWindow => toolWindow.UniqueId)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (string existingId in _expansionTools.Keys.Where(id => !requiredIds.Contains(id)).ToArray())
        {
            Tool tool = _expansionTools[existingId];
            if (IsDockableVisible(tool))
            {
                _dockFactory.HideDockable(tool);
            }

            ItemCollection menuItems = EnsureExpansionMenuItemsCollection();
            if (_expansionToolMenuItems.TryGetValue(existingId, out MenuItem? menuItem))
            {
                menuItems.Remove(menuItem);
            }

            _expansionToolMenuItems.Remove(existingId);
            _expansionTools.Remove(existingId);
        }

        foreach (ResolvedExpansionToolWindow toolWindow in toolWindows)
        {
            Tool tool;
            if (_expansionTools.TryGetValue(toolWindow.UniqueId, out Tool? existingTool))
            {
                tool = existingTool;
                tool.Title = toolWindow.Title;
            }
            else
            {
                tool = new Tool
                {
                    Id = $"ExpansionTool.{SanitizeDockableId(toolWindow.UniqueId)}",
                    Title = toolWindow.Title,
                    Context = new DockPaneContent(toolWindow.CreateContent()),
                    CanClose = true,
                    CanFloat = true,
                    CanPin = true,
                    CanDrag = true,
                    CanDrop = true,
                    DockCapabilityOverrides = CreateCapabilityOverrides(
                        canClose: true,
                        canPin: true,
                        canFloat: true,
                        canDrag: true,
                        canDrop: true)
                };

                _expansionTools[toolWindow.UniqueId] = tool;
                EnsureToolDockableVisible(tool);
                if (!toolWindow.IsVisibleByDefault)
                {
                    _dockFactory.HideDockable(tool);
                }
            }

            if (!_expansionToolMenuItems.TryGetValue(toolWindow.UniqueId, out MenuItem? menuItem))
            {
                menuItem = new MenuItem();
                menuItem.Click += (_, _) => ToggleToolPane(tool);
                Shortcuts.SetCommand(menuItem, "Card." + toolWindow.UniqueId);
                EnsureExpansionMenuItemsCollection().Add(menuItem);
                _expansionToolMenuItems[toolWindow.UniqueId] = menuItem;
            }

            menuItem.Header = toolWindow.MenuText;
        }

        UpdateDockMenuState();
        UpdateDebugSnapshotSubscriptions();
    }

    private ItemCollection EnsureExpansionMenuItemsCollection()
    {
        return ExpansionWindowsMenuItem.Items;
    }

    private static string SanitizeDockableId(string value)
    {
        char[] chars = value.ToCharArray();
        for (int i = 0; i < chars.Length; i++)
        {
            if (!char.IsLetterOrDigit(chars[i]))
            {
                chars[i] = '_';
            }
        }

        return new string(chars);
    }

    private static PortableRomSet LoadConfiguredRomSet(AvaloniaTvcConfigurationSettings settings)
    {
        if (settings.RomVersion == TvcConfigurationSetupViewModel.RomCustom &&
            !string.IsNullOrWhiteSpace(settings.RomPath) &&
            !string.IsNullOrWhiteSpace(settings.ExtRomPath))
        {
            try
            {
                return new PortableRomSet(
                    File.ReadAllBytes(settings.RomPath),
                    File.ReadAllBytes(settings.ExtRomPath));
            }
            catch
            {
                return PortableRomSet.Load(PortableTvcRomVersion.Basic12);
            }
        }

        return PortableRomSet.Load(settings.RomVersion switch
        {
            TvcConfigurationSetupViewModel.RomBasic12Ru => PortableTvcRomVersion.Basic12Ru,
            TvcConfigurationSetupViewModel.RomBasic21 => PortableTvcRomVersion.Basic21,
            TvcConfigurationSetupViewModel.RomBasic22 => PortableTvcRomVersion.Basic22,
            _ => PortableTvcRomVersion.Basic12
        });
    }

    private static PortableTvcHardwareVersion ToPortableHardwareVersion(int hardwareVersion)
    {
        return hardwareVersion switch
        {
            TvcConfigurationSetupViewModel.HardwareVersion32k => PortableTvcHardwareVersion.Tvc32k,
            TvcConfigurationSetupViewModel.HardwareVersion64kPaging => PortableTvcHardwareVersion.Tvc64kPaging,
            TvcConfigurationSetupViewModel.HardwareVersion64kPlus => PortableTvcHardwareVersion.Tvc64kPlus,
            _ => PortableTvcHardwareVersion.Tvc64k
        };
    }

    private void ToggleMaximizeRestore()
    {
        WindowState = WindowState == WindowState.Maximized
            ? WindowState.Normal
            : WindowState.Maximized;

        UpdateMaximizeIcon();
    }

    private void UpdateMaximizeIcon()
    {
        MaximizeIcon.Data = Geometry.Parse(WindowState == WindowState.Maximized
            ? "M0.5,3.5 H6.5 V9.5 H0.5 Z M0.5,5.5 H6.5 M3.5,3.5 V0.5 H9.5 V6.5 H7.5 M3.5,2.5 H9.5"
            : "M0.5,0.5 H8.5 V8.5 H0.5 Z M0.5,2.5 H8.5");
    }

    /// <summary>
    /// A maximized window has nothing above it, so the icon does not stand out of it, and no edges to size it by, which
    /// would cover the buttons in the corner of the screen.
    /// </summary>
    private void UpdateWindowFrame()
    {
        bool isMaximized = WindowState == WindowState.Maximized;
        WindowArea.Margin = new Thickness(0, isMaximized ? 0 : 7, 0, 0);
        WindowFrame.BorderThickness = new Thickness(isMaximized ? 0 : 1);
        WindowIcon.Margin = isMaximized ? new Thickness(4, 0) : new Thickness(4, -7, 4, 7);
        ResizeEdges.IsVisible = !isMaximized;
        if (isMaximized)
        {
            CloseButton.CornerRadius = default; // the corner of the screen closes too
        }
        else
        {
            CloseButton.ClearValue(CornerRadiusProperty);
        }

        UpdateMaximizeIcon();
    }

    private void UpdateWindowMenuState()
    {
        bool isMaximized = WindowState == WindowState.Maximized;
        bool canResize = CanResize;

        RestoreMenuItem.IsEnabled = isMaximized;
        MoveMenuItem.IsEnabled = !isMaximized;
        SizeMenuItem.IsEnabled = !isMaximized && canResize;
        MinimizeMenuItem.IsEnabled = WindowState != WindowState.Minimized;
        MaximizeMenuItem.IsEnabled = !isMaximized && canResize;
    }

    private IBrush GetThemeBrush(string resourceKey, string fallbackColor)
    {
        return Application.Current?.TryFindResource(resourceKey, out object? resource) == true && resource is IBrush brush
            ? brush
            : Brush.Parse(fallbackColor);
    }

    private void UpdateDiagnosticsPanel(string status)
    {
        const int visibleMilliseconds = 4000; // while the machine runs
        _statusMessage = new StatusMessage(status, Environment.TickCount64 + visibleMilliseconds);
        DiagnosticsSnapshot snapshot;
        lock (_coreLock)
        {
            snapshot = BuildDiagnosticsSnapshot(status);
        }

        ApplyDiagnosticsSnapshot(snapshot);
    }

    private void RenderVideoFrame()
    {
        YATE.Core.Platform.HostVideoFrame frame;
        lock (_coreLock)
        {
            frame = _tvcCore.RenderFrame();
        }

        _displayPane.ShowFrame(frame);
    }

    private void StartEmulation()
    {
        StopEmulation();
        _videoDispatchPending = 0;
        _statusDispatchPending = 0;
        _session.Start();
    }

    private void StopEmulation() => _session.Stop();

    private void QueueVideoFrame(YATE.Core.Platform.HostVideoFrame frame)
    {
        if (Interlocked.Exchange(ref _videoDispatchPending, 1) != 0)
        {
            Interlocked.Increment(ref _droppedVideoFrames);
            return;
        }

        Interlocked.Increment(ref _queuedVideoFrames);
        // On the emulator's thread, at the frame's end.
        var time = new FrameTime(_tvcCore.TotalTStates / (double)PortableTvcCore.CpuClock, Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency);
        Dispatcher.UIThread.Post(() =>
        {
            try
            {
                _displayPane.ShowFrame(frame, time);
                Interlocked.Increment(ref _presentedVideoFrames);
            }
            finally
            {
                Interlocked.Exchange(ref _videoDispatchPending, 0);
            }
        });
    }

    private void QueueDiagnosticsUpdate(DiagnosticsSnapshot snapshot)
    {
        if (Interlocked.Exchange(ref _statusDispatchPending, 1) != 0)
        {
            return;
        }

        Dispatcher.UIThread.Post(() =>
        {
            try
            {
                ApplyDiagnosticsSnapshot(snapshot);
            }
            finally
            {
                Interlocked.Exchange(ref _statusDispatchPending, 0);
            }
        });
    }

    private DiagnosticsSnapshot BuildDiagnosticsSnapshot(string status)
    {
        PortableTvcDiagnostics diagnostics = _tvcCore.Diagnostics;
        long presentedFrames = Interlocked.Read(ref _presentedVideoFrames);
        long queuedFrames = Interlocked.Read(ref _queuedVideoFrames);
        long droppedFrames = Interlocked.Read(ref _droppedVideoFrames);

        DiagnosticsRateSample rateSample = AddDiagnosticsRateSample(
            _tvcCore.TotalTStates,
            diagnostics.TotalFrames,
            presentedFrames);

        return new DiagnosticsSnapshot(
            status,
            _tvcCore.TotalTStates,
            rateSample.CpuMhz,
            rateSample.EmulatedFps,
            rateSample.PresentedFps,
            diagnostics.TotalFrames,
            diagnostics.RenderedFrameCount,
            queuedFrames,
            droppedFrames,
            diagnostics.LastFrameTStates,
            diagnostics.LastFrameAudioSampleFrames,
            _audioQueue.BufferedSampleFrames,
            _audioQueue.UnderrunCount,
            _audioQueue.DroppedSampleFrames,
            diagnostics.TotalAcceptedInterrupts,
            diagnostics.TotalInterruptRequests,
            IsRegisterPaneVisible() ? _tvcCore.DebugSnapshots.Registers : null,
            IsM6845PaneVisible() ? _tvcCore.DebugSnapshots.M6845Registers : null,
            IsAudioPaneVisible() ? _tvcCore.DebugSnapshots.Audio : null,
            IsMemoryStatusPaneVisible() ? _tvcCore.DebugSnapshots.Memory : null,
            IsExecutionHistoryPaneVisible() ? _tvcCore.DebugSnapshots.ExecutionHistory : null);
    }

    private DiagnosticsRateSample AddDiagnosticsRateSample(ulong totalTStates, ulong totalFrames, long presentedFrames)
    {
        double nowSeconds = _diagnosticsStopwatch.Elapsed.TotalSeconds;
        if (_diagnosticsRateSamples.TryPeek(out DiagnosticsRateSample first) && first.TotalTStates > totalTStates)
        {
            _diagnosticsRateSamples.Clear(); // the machine was reset
        }

        _diagnosticsRateSamples.Enqueue(new DiagnosticsRateSample(nowSeconds, totalTStates, totalFrames, presentedFrames));

        while (_diagnosticsRateSamples.Count > 2 &&
               nowSeconds - _diagnosticsRateSamples.ElementAt(1).TimestampSeconds >= DiagnosticsAverageSeconds)
        {
            _diagnosticsRateSamples.Dequeue();
        }

        DiagnosticsRateSample oldest = _diagnosticsRateSamples.Peek();
        double elapsedSeconds = nowSeconds - oldest.TimestampSeconds;
        if (elapsedSeconds <= 0.001)
        {
            return new DiagnosticsRateSample(nowSeconds, totalTStates, totalFrames, presentedFrames);
        }

        return new DiagnosticsRateSample(
            nowSeconds,
            totalTStates,
            totalFrames,
            presentedFrames,
            (totalTStates - oldest.TotalTStates) / elapsedSeconds / 1_000_000.0,
            (totalFrames - oldest.TotalFrames) / elapsedSeconds,
            (presentedFrames - oldest.PresentedFrames) / elapsedSeconds);
    }

    private void ApplyDiagnosticsSnapshot(DiagnosticsSnapshot snapshot)
    {
        _timingPane.Status = snapshot.Status;
        _timingPane.CpuClock = $"{snapshot.CpuMhz:0.000} MHz";
        _timingPane.EmulatedFps = $"{snapshot.EmulatedFps:0.0} Hz";
        _timingPane.PresentedFps = $"{snapshot.PresentedFps:0.0} Hz";
        _timingPane.FrameCount = $"{snapshot.TotalFrames} / {snapshot.RenderedFrames}";
        _timingPane.VideoQueue = $"{snapshot.QueuedVideoFrames} / {snapshot.DroppedVideoFrames}";
        _timingPane.CpuCycles = snapshot.TotalTStates.ToString();
        _timingPane.FrameTStates = snapshot.LastFrameTStates.ToString();
        _timingPane.AudioBuffer = $"{snapshot.LastFrameAudioSamples} / {snapshot.BufferedAudioSamples}";
        _timingPane.AudioUnderrun = $"{snapshot.AudioUnderruns} / {snapshot.DroppedAudioSamples}";
        _timingPane.Interrupts = $"{snapshot.AcceptedInterrupts} / {snapshot.TotalInterrupts}";
        if (snapshot.Registers is not null)
        {
            _registerPane.Update(snapshot.Registers, _isRunning);
        }

        if (snapshot.M6845Registers is not null)
        {
            _m6845Pane.Update(snapshot.M6845Registers);
        }

        if (snapshot.Audio is not null)
        {
            _audioPane.Update(snapshot.Audio);
        }

        if (snapshot.Memory is not null)
        {
            _memoryStatusPane.Update(snapshot.Memory);
        }

        if (snapshot.ExecutionHistory is not null)
        {
            _executionHistoryPane.Update(snapshot.ExecutionHistory);
        }
    }

    private void UpdateRegisterPaneFromLatestSnapshot()
    {
        Z80RegisterSnapshot? registers = _tvcCore.DebugSnapshots.Registers;
        if (registers is not null)
        {
            _registerPane.Update(registers, _isRunning);
        }
    }

    private void UpdateM6845PaneFromLatestSnapshot()
    {
        M6845RegisterSnapshot? registers = _tvcCore.DebugSnapshots.M6845Registers;
        if (registers is not null)
        {
            _m6845Pane.Update(registers);
        }
    }

    private void UpdateAudioPaneFromLatestSnapshot()
    {
        AudioDebugSnapshot? audio = _tvcCore.DebugSnapshots.Audio;
        if (audio is not null)
        {
            _audioPane.Update(audio);
        }
    }

    private void UpdateMemoryStatusPaneFromLatestSnapshot()
    {
        MemoryStatusSnapshot? memory = _tvcCore.DebugSnapshots.Memory;
        if (memory is not null)
        {
            _memoryStatusPane.Update(memory);
        }
    }

    private void UpdateExecutionHistoryPaneFromLatestSnapshot()
    {
        ExecutionHistorySnapshot? executionHistory = _tvcCore.DebugSnapshots.ExecutionHistory;
        if (executionHistory is not null)
        {
            _executionHistoryPane.Update(executionHistory);
        }
    }

    private sealed class DiagnosticsSnapshot
    {
        public DiagnosticsSnapshot(
            string status,
            ulong totalTStates,
            double cpuMhz,
            double emulatedFps,
            double presentedFps,
            ulong totalFrames,
            uint renderedFrames,
            long queuedVideoFrames,
            long droppedVideoFrames,
            ulong lastFrameTStates,
            int lastFrameAudioSamples,
            int bufferedAudioSamples,
            ulong audioUnderruns,
            ulong droppedAudioSamples,
            ulong acceptedInterrupts,
            ulong totalInterrupts,
            Z80RegisterSnapshot? registers,
            M6845RegisterSnapshot? m6845Registers,
            AudioDebugSnapshot? audio,
            MemoryStatusSnapshot? memory,
            ExecutionHistorySnapshot? executionHistory)
        {
            Status = status;
            TotalTStates = totalTStates;
            CpuMhz = cpuMhz;
            EmulatedFps = emulatedFps;
            PresentedFps = presentedFps;
            TotalFrames = totalFrames;
            RenderedFrames = renderedFrames;
            QueuedVideoFrames = queuedVideoFrames;
            DroppedVideoFrames = droppedVideoFrames;
            LastFrameTStates = lastFrameTStates;
            LastFrameAudioSamples = lastFrameAudioSamples;
            BufferedAudioSamples = bufferedAudioSamples;
            AudioUnderruns = audioUnderruns;
            DroppedAudioSamples = droppedAudioSamples;
            AcceptedInterrupts = acceptedInterrupts;
            TotalInterrupts = totalInterrupts;
            Registers = registers;
            M6845Registers = m6845Registers;
            Audio = audio;
            Memory = memory;
            ExecutionHistory = executionHistory;
        }

        public string Status { get; }
        public ulong TotalTStates { get; }
        public double CpuMhz { get; }
        public double EmulatedFps { get; }
        public double PresentedFps { get; }
        public ulong TotalFrames { get; }
        public uint RenderedFrames { get; }
        public long QueuedVideoFrames { get; }
        public long DroppedVideoFrames { get; }
        public ulong LastFrameTStates { get; }
        public int LastFrameAudioSamples { get; }
        public int BufferedAudioSamples { get; }
        public ulong AudioUnderruns { get; }
        public ulong DroppedAudioSamples { get; }
        public ulong AcceptedInterrupts { get; }
        public ulong TotalInterrupts { get; }
        public Z80RegisterSnapshot? Registers { get; }
        public M6845RegisterSnapshot? M6845Registers { get; }
        public AudioDebugSnapshot? Audio { get; }
        public MemoryStatusSnapshot? Memory { get; }
        public ExecutionHistorySnapshot? ExecutionHistory { get; }
    }

    private readonly struct DiagnosticsRateSample
    {
        public DiagnosticsRateSample(double timestampSeconds, ulong totalTStates, ulong totalFrames, long presentedFrames)
            : this(timestampSeconds, totalTStates, totalFrames, presentedFrames, 0, 0, 0)
        {
        }

        public DiagnosticsRateSample(
            double timestampSeconds,
            ulong totalTStates,
            ulong totalFrames,
            long presentedFrames,
            double cpuMhz,
            double emulatedFps,
            double presentedFps)
        {
            TimestampSeconds = timestampSeconds;
            TotalTStates = totalTStates;
            TotalFrames = totalFrames;
            PresentedFrames = presentedFrames;
            CpuMhz = cpuMhz;
            EmulatedFps = emulatedFps;
            PresentedFps = presentedFps;
        }

        public double TimestampSeconds { get; }
        public ulong TotalTStates { get; }
        public ulong TotalFrames { get; }
        public long PresentedFrames { get; }
        public double CpuMhz { get; }
        public double EmulatedFps { get; }
        public double PresentedFps { get; }
    }

    private sealed record ResolvedExpansionToolWindow(
        string UniqueId,
        string Title,
        string MenuText,
        bool IsVisibleByDefault,
        Func<Control> CreateContent);

    private sealed record StatusMessage(string Text, long Until);

    private sealed record ResolvedExpansionConfig(
        string ExpansionId,
        string DisplayName,
        IPortableTvcConfigurableExpansion Configurable);

    private static IHostAudioOutput? CreateAudioOutput(AvaloniaAudioSettings settings)
    {
        if (settings.Backend == AvaloniaAudioBackend.Disabled)
        {
            return null;
        }

        return new Sdl2AudioOutput(
            settings.DeviceName,
            PortableTvcSound.DefaultSampleRate,
            EmulatorSession.AudioChannelCount,
            AudioBufferSampleFrames);
    }

    private void OnResizeNorth(object? sender, PointerPressedEventArgs e) => BeginResizeDrag(WindowEdge.North, e);
    private void OnResizeSouth(object? sender, PointerPressedEventArgs e) => BeginResizeDrag(WindowEdge.South, e);
    private void OnResizeWest(object? sender, PointerPressedEventArgs e) => BeginResizeDrag(WindowEdge.West, e);
    private void OnResizeEast(object? sender, PointerPressedEventArgs e) => BeginResizeDrag(WindowEdge.East, e);
    private void OnResizeNorthWest(object? sender, PointerPressedEventArgs e) => BeginResizeDrag(WindowEdge.NorthWest, e);
    private void OnResizeNorthEast(object? sender, PointerPressedEventArgs e) => BeginResizeDrag(WindowEdge.NorthEast, e);
    private void OnResizeSouthWest(object? sender, PointerPressedEventArgs e) => BeginResizeDrag(WindowEdge.SouthWest, e);
    private void OnResizeSouthEast(object? sender, PointerPressedEventArgs e) => BeginResizeDrag(WindowEdge.SouthEast, e);

    private void OnDisplayMouseInput(object? sender, DisplayMouseInputEventArgs e)
    {
        bool captureEnabled;
        lock (_coreLock)
        {
            _tvcCore.Expansions.OnDisplayMouseInput(e.Input);
            captureEnabled = _tvcCore.Expansions.HasDisplayMouseInputSubscribers();
        }

        _displayPane.IsMouseCaptureEnabled = captureEnabled;

        e.Handled = true;
    }

    private void RefreshDisplayMouseCaptureState()
    {
        bool captureEnabled;
        lock (_coreLock)
        {
            captureEnabled = _tvcCore.Expansions.HasDisplayMouseInputSubscribers();
        }

        _displayPane.IsMouseCaptureEnabled = captureEnabled;
    }

    private bool IsDisplayDocumentActive()
    {
        return _stateBeforeFullScreen is not null ||
               (_displayDocument is not null &&
                string.Equals(_documentDock?.ActiveDockable?.Id, _displayDocument.Id, StringComparison.OrdinalIgnoreCase));
    }

    private bool IsKeyboardFocusInEditableControl()
    {
        IInputElement? focusedElement = FocusManager?.GetFocusedElement();
        return focusedElement is TextBox or ComboBox ||
            (focusedElement as Visual)?.FindAncestorOfType<DebugPaneView>(includeSelf: true) is not null;
    }

    private void ConfigureJoysticks()
    {
        var inputConfig = _windowPlacementSettings.LoadInputConfiguration();

        // Configure Joystick 1
        if (inputConfig.Joystick1.HasValue)
        {
            var settings1 = ConvertToPortableSettings(inputConfig.Joystick1.Value);
            _tvcCore.Joystick1.Configure(settings1, _joystickInput);
        }

        // Configure Joystick 2
        if (inputConfig.Joystick2.HasValue)
        {
            var settings2 = ConvertToPortableSettings(inputConfig.Joystick2.Value);
            _tvcCore.Joystick2.Configure(settings2, _joystickInput);
        }
    }

    private static PortableTvcJoystickSettings ConvertToPortableSettings(AvaloniaJoystickSettings avaloniaSettings)
    {
        return new PortableTvcJoystickSettings
        {
            DeviceId = avaloniaSettings.DeviceId,
            DeviceIndex = avaloniaSettings.DeviceIndex,
            LeftChannel = (HostJoystickChannel)avaloniaSettings.LeftChannel,
            LeftThreshold = avaloniaSettings.LeftThreshold,
            RightChannel = (HostJoystickChannel)avaloniaSettings.RightChannel,
            RightThreshold = avaloniaSettings.RightThreshold,
            UpChannel = (HostJoystickChannel)avaloniaSettings.UpChannel,
            UpThreshold = avaloniaSettings.UpThreshold,
            DownChannel = (HostJoystickChannel)avaloniaSettings.DownChannel,
            DownThreshold = avaloniaSettings.DownThreshold,
            FireChannel = (HostJoystickChannel)avaloniaSettings.FireChannel,
            FireThreshold = avaloniaSettings.FireThreshold,
            AccelerationChannel = (HostJoystickChannel)avaloniaSettings.AccelerationChannel,
            AccelerationThreshold = avaloniaSettings.AccelerationThreshold
        };
    }
}
