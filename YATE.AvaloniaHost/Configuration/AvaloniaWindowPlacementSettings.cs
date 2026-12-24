using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using YATE.AvaloniaHost.Platform;
using Avalonia;
using Avalonia.Controls;
using Dock.Model.Core;
using YATE.AvaloniaHost.LanguageModel;
using YATE.AvaloniaHost.RemoteDebugging;
using YATE.Automation.Remote;
using YATE.Core.Emulation.Files;

namespace YATE.AvaloniaHost.Configuration;

internal sealed class AvaloniaWindowPlacementSettings
{
    private const string RootElementName = "Settings";
    private const string EmulatorElementName = "Emulator";
    private const string GeneralElementName = "General";
    private const string MainWindowPosElementName = "MainWindowPos";
    private const string SetupDialogPosElementName = "SetupDialogPos";
    private const string SetupDialogLayoutElementName = "SetupDialogLayout";
    private const string ThemeElementName = "AvaloniaTheme";
    private const string DockLayoutElementName = "AvaloniaDockLayout";
    private const string CpmDiskImageEditorWindowElementName = "CpmDiskImageEditorWindow";
    private const string CpmDiskImageEditorElementName = "CpmDiskImageEditor";
    private const string Fat12DiskImageEditorWindowElementName = "Fat12DiskImageEditorWindow";
    private const string KeyboardWindowElementName = "KeyboardWindow";
    private const string Fat12DiskImageEditorElementName = "Fat12DiskImageEditor";
    private const string BasicEditorElementName = "BasicEditor";
    private const string DebuggerElementName = "Debugger";
    private const string LanguageModelElementName = "LanguageModel";
    private const string RemoteDebuggingElementName = "RemoteDebugging";
    private const string LoadingElementName = "Loading";
    private const string ToolbarsElementName = "Toolbars";
    private const string VolumeElementName = "Volume";
    private const string PictureElementName = "Picture";
    private const string LegacyUpmDiskImageEditorWindowElementName = "UpmDiskImageEditorWindow";
    private const string LegacyUpmDiskImageEditorElementName = "UpmDiskImageEditor";
    private const string AudioElementName = "Audio";
    private const string GamebaseElementName = "Gamebase";
    private const string TVCElementName = "TVC";
    private const string TVCConfigurationElementName = "TVCConfiguration";
    private const string ExpansionsElementName = "AvaloniaExpansions";

    private readonly string _configFileName;

    public AvaloniaWindowPlacementSettings(string configFileName)
    {
        _configFileName = configFileName;
    }

    public WindowPlacement LoadMainWindowPlacement()
    {
        try
        {
            XDocument document = LoadOrCreateDocument();
            XElement? placementElement = document
                .Element(RootElementName)?
                .Element(EmulatorElementName)?
                .Element(GeneralElementName)?
                .Element(MainWindowPosElementName);

            if (placementElement is null)
            {
                return WindowPlacement.Default;
            }

            return new WindowPlacement(
                ReadWindowState(placementElement.Element("State")?.Value),
                ReadDouble(placementElement.Element("Width")?.Value, WindowPlacement.Default.Width),
                ReadDouble(placementElement.Element("Height")?.Value, WindowPlacement.Default.Height),
                ReadCoordinate(placementElement.Element("Left")?.Value, WindowPlacement.Default.X),
                ReadCoordinate(placementElement.Element("Top")?.Value, WindowPlacement.Default.Y));
        }
        catch
        {
            return WindowPlacement.Default;
        }
    }

    public void SaveMainWindowPlacement(WindowPlacement placement)
    {
        SaveWindowPlacement(MainWindowPosElementName, placement);
    }

    public WindowPlacement LoadSetupDialogPlacement()
    {
        return LoadWindowPlacement(SetupDialogPosElementName, WindowPlacement.SetupDialogDefault);
    }

    public void SaveSetupDialogPlacement(WindowPlacement placement)
    {
        SaveWindowPlacement(SetupDialogPosElementName, placement);
    }

    public FloatingDockWindowPlacement LoadCpmDiskImageEditorWindowPlacement()
    {
        try
        {
            XDocument document = LoadOrCreateDocument();
            XElement? generalElement = document
                .Element(RootElementName)?
                .Element(EmulatorElementName)?
                .Element(GeneralElementName);
            XElement? placementElement = GetFirstElement(generalElement, CpmDiskImageEditorWindowElementName, LegacyUpmDiskImageEditorWindowElementName);
            if (placementElement is null)
            {
                return FloatingDockWindowPlacement.CpmDiskImageEditorDefault;
            }

            return new FloatingDockWindowPlacement(
                ReadBool(placementElement.Element("Floating")?.Value, FloatingDockWindowPlacement.CpmDiskImageEditorDefault.Floating),
                ReadDockWindowState(placementElement.Element("State")?.Value, FloatingDockWindowPlacement.CpmDiskImageEditorDefault.State),
                ReadDouble(placementElement.Element("Width")?.Value, FloatingDockWindowPlacement.CpmDiskImageEditorDefault.Width),
                ReadDouble(placementElement.Element("Height")?.Value, FloatingDockWindowPlacement.CpmDiskImageEditorDefault.Height),
                ReadDouble(placementElement.Element("Left")?.Value, FloatingDockWindowPlacement.CpmDiskImageEditorDefault.X),
                ReadDouble(placementElement.Element("Top")?.Value, FloatingDockWindowPlacement.CpmDiskImageEditorDefault.Y));
        }
        catch
        {
            return FloatingDockWindowPlacement.CpmDiskImageEditorDefault;
        }
    }

    private FloatingDockWindowPlacement LoadFloatingDockWindowPlacement(string elementName, FloatingDockWindowPlacement fallback)
    {
        try
        {
            XDocument document = LoadOrCreateDocument();
            XElement? placementElement = document
                .Element(RootElementName)?
                .Element(EmulatorElementName)?
                .Element(GeneralElementName)?
                .Element(elementName);
            if (placementElement is null)
            {
                return fallback;
            }

            return new FloatingDockWindowPlacement(
                ReadBool(placementElement.Element("Floating")?.Value, fallback.Floating),
                ReadDockWindowState(placementElement.Element("State")?.Value, fallback.State),
                ReadDouble(placementElement.Element("Width")?.Value, fallback.Width),
                ReadDouble(placementElement.Element("Height")?.Value, fallback.Height),
                ReadDouble(placementElement.Element("Left")?.Value, fallback.X),
                ReadDouble(placementElement.Element("Top")?.Value, fallback.Y));
        }
        catch
        {
            return fallback;
        }
    }

    private void SaveFloatingDockWindowPlacement(string elementName, FloatingDockWindowPlacement placement)
    {
        XDocument document = LoadOrCreateDocument();
        XElement root = GetOrCreateElement(document, RootElementName);
        XElement emulator = GetOrCreateElement(root, EmulatorElementName);
        XElement general = GetOrCreateElement(emulator, GeneralElementName);
        XElement placementElement = GetOrCreateElement(general, elementName);

        SetElementValue(placementElement, "Floating", placement.Floating.ToString(CultureInfo.InvariantCulture));
        SetElementValue(placementElement, "State", placement.State.ToString());
        SetElementValue(placementElement, "Width", placement.Width.ToString(CultureInfo.InvariantCulture));
        SetElementValue(placementElement, "Height", placement.Height.ToString(CultureInfo.InvariantCulture));
        SetElementValue(placementElement, "Left", placement.X.ToString(CultureInfo.InvariantCulture));
        SetElementValue(placementElement, "Top", placement.Y.ToString(CultureInfo.InvariantCulture));

        GetOrCreateTvcElement(root);
        Directory.CreateDirectory(Path.GetDirectoryName(_configFileName)!);
        document.Save(_configFileName);
    }

    public void SaveCpmDiskImageEditorWindowPlacement(FloatingDockWindowPlacement placement)
    {
        SaveFloatingDockWindowPlacement(CpmDiskImageEditorWindowElementName, placement);
    }

    public FloatingDockWindowPlacement LoadFat12DiskImageEditorWindowPlacement()
    {
        return LoadFloatingDockWindowPlacement(
            Fat12DiskImageEditorWindowElementName,
            FloatingDockWindowPlacement.Fat12DiskImageEditorDefault);
    }

    public void SaveFat12DiskImageEditorWindowPlacement(FloatingDockWindowPlacement placement)
    {
        SaveFloatingDockWindowPlacement(Fat12DiskImageEditorWindowElementName, placement);
    }

    public FloatingDockWindowPlacement LoadKeyboardWindowPlacement() =>
        LoadFloatingDockWindowPlacement(KeyboardWindowElementName, FloatingDockWindowPlacement.KeyboardDefault);

    public void SaveKeyboardWindowPlacement(FloatingDockWindowPlacement placement) =>
        SaveFloatingDockWindowPlacement(KeyboardWindowElementName, placement);

    public string LoadCpmDiskImageEditorImageFileName()
    {
        return LoadCpmDiskImageEditorSettings().ImageFileName;
    }

    public CpmDiskImageEditorSettings LoadCpmDiskImageEditorSettings()
    {
        try
        {
            XDocument document = LoadOrCreateDocument();
            XElement? generalElement = document
                .Element(RootElementName)?
                .Element(EmulatorElementName)?
                .Element(GeneralElementName);
            XElement? editorElement = GetFirstElement(generalElement, CpmDiskImageEditorElementName, LegacyUpmDiskImageEditorElementName);
            return new CpmDiskImageEditorSettings(
                editorElement?.Element("ImageFileName")?.Value ?? string.Empty,
                ReadCpmDiskFormat(editorElement));
        }
        catch
        {
            return CpmDiskImageEditorSettings.Default;
        }
    }

    public void SaveCpmDiskImageEditorImageFileName(string fileName)
    {
        XDocument document = LoadOrCreateDocument();
        XElement root = GetOrCreateElement(document, RootElementName);
        XElement emulator = GetOrCreateElement(root, EmulatorElementName);
        XElement general = GetOrCreateElement(emulator, GeneralElementName);
        XElement editor = GetOrCreateElement(general, CpmDiskImageEditorElementName);

        SetElementValue(editor, "ImageFileName", fileName);

        GetOrCreateTvcElement(root);
        Directory.CreateDirectory(Path.GetDirectoryName(_configFileName)!);
        document.Save(_configFileName);
    }

    public void SaveCpmDiskImageEditorSettings(CpmDiskImageEditorSettings settings)
    {
        XDocument document = LoadOrCreateDocument();
        XElement root = GetOrCreateElement(document, RootElementName);
        XElement emulator = GetOrCreateElement(root, EmulatorElementName);
        XElement general = GetOrCreateElement(emulator, GeneralElementName);
        XElement editor = GetOrCreateElement(general, CpmDiskImageEditorElementName);

        SetElementValue(editor, "ImageFileName", settings.ImageFileName);
        if (settings.Format is not null)
        {
            WriteCpmDiskFormat(editor, settings.Format);
        }

        GetOrCreateTvcElement(root);
        Directory.CreateDirectory(Path.GetDirectoryName(_configFileName)!);
        document.Save(_configFileName);
    }

    public string LoadFat12DiskImageEditorImageFileName()
    {
        try
        {
            XDocument document = LoadOrCreateDocument();
            XElement? editorElement = document
                .Element(RootElementName)?
                .Element(EmulatorElementName)?
                .Element(GeneralElementName)?
                .Element(Fat12DiskImageEditorElementName);

            return editorElement?.Element("ImageFileName")?.Value ?? string.Empty;
        }
        catch
        {
            return string.Empty;
        }
    }

    public void SaveFat12DiskImageEditorImageFileName(string fileName)
    {
        XDocument document = LoadOrCreateDocument();
        XElement root = GetOrCreateElement(document, RootElementName);
        XElement emulator = GetOrCreateElement(root, EmulatorElementName);
        XElement general = GetOrCreateElement(emulator, GeneralElementName);
        XElement editor = GetOrCreateElement(general, Fat12DiskImageEditorElementName);

        SetElementValue(editor, "ImageFileName", fileName);

        GetOrCreateTvcElement(root);
        Directory.CreateDirectory(Path.GetDirectoryName(_configFileName)!);
        document.Save(_configFileName);
    }

    public AvaloniaBasicEditorSettings LoadBasicEditorSettings()
    {
        try
        {
            XDocument document = LoadOrCreateDocument();
            XElement? editorElement = document
                .Element(RootElementName)?
                .Element(EmulatorElementName)?
                .Element(GeneralElementName)?
                .Element(BasicEditorElementName);

            return new AvaloniaBasicEditorSettings(
                ReadBool(editorElement?.Element("AutoSync")?.Value, AvaloniaBasicEditorSettings.Default.AutoSync));
        }
        catch
        {
            return AvaloniaBasicEditorSettings.Default;
        }
    }

    internal DebuggerSettings LoadDebuggerSettings()
    {
        try
        {
            XElement? debugger = LoadOrCreateDocument()
                .Element(RootElementName)?
                .Element(EmulatorElementName)?
                .Element(GeneralElementName)?
                .Element(DebuggerElementName);
            var panes = new Dictionary<string, DebugPaneSettings>();
            foreach (XElement pane in debugger?.Elements("Pane") ?? [])
            {
                if (pane.Attribute("Id")?.Value is { } id)
                {
                    panes[id] = new DebugPaneSettings(ReadBool(pane.Attribute("Visible")?.Value, false), pane.Element("State")?.Value);
                }
            }

            return new DebuggerSettings(ReadDouble(debugger?.Element("Proportion")?.Value, DebuggerSettings.DefaultProportion), panes);
        }
        catch
        {
            return new DebuggerSettings(DebuggerSettings.DefaultProportion, new Dictionary<string, DebugPaneSettings>());
        }
    }

    internal void SaveDebuggerSettings(DebuggerSettings settings)
    {
        XDocument document = LoadOrCreateDocument();
        XElement root = GetOrCreateElement(document, RootElementName);
        XElement general = GetOrCreateElement(GetOrCreateElement(root, EmulatorElementName), GeneralElementName);
        XElement debugger = GetOrCreateElement(general, DebuggerElementName);

        debugger.RemoveNodes();
        debugger.Add(new XElement("Proportion", settings.Proportion.ToString(CultureInfo.InvariantCulture)));
        foreach ((string id, DebugPaneSettings pane) in settings.Panes)
        {
            debugger.Add(new XElement(
                "Pane",
                new XAttribute("Id", id),
                new XAttribute("Visible", pane.IsVisible.ToString(CultureInfo.InvariantCulture)),
                pane.State is null ? null : new XElement("State", pane.State)));
        }

        Directory.CreateDirectory(Path.GetDirectoryName(_configFileName)!);
        document.Save(_configFileName);
    }

    internal LanguageModelSettings LoadLanguageModelSettings()
    {
        LanguageModelSettings defaults = LanguageModelSettings.Default;
        try
        {
            XElement? model = LoadOrCreateDocument()
                .Element(RootElementName)?
                .Element(EmulatorElementName)?
                .Element(GeneralElementName)?
                .Element(LanguageModelElementName);

            return new LanguageModelSettings(
                ReadBool(model?.Element("Enabled")?.Value, defaults.IsEnabled),
                int.TryParse(model?.Element("Port")?.Value, CultureInfo.InvariantCulture, out int port) ? port : defaults.Port,
                model?.Element("Token")?.Value ?? defaults.Token,
                model?.Element("Folder")?.Value is { Length: > 0 } folder ? folder : defaults.Folder,
                ReadBool(model?.Element("AllowCommands")?.Value, defaults.AllowCommands));
        }
        catch
        {
            return defaults;
        }
    }

    internal void SaveLanguageModelSettings(LanguageModelSettings settings)
    {
        XDocument document = LoadOrCreateDocument();
        XElement root = GetOrCreateElement(document, RootElementName);
        XElement general = GetOrCreateElement(GetOrCreateElement(root, EmulatorElementName), GeneralElementName);
        XElement model = GetOrCreateElement(general, LanguageModelElementName);

        SetElementValue(model, "Enabled", settings.IsEnabled.ToString(CultureInfo.InvariantCulture));
        SetElementValue(model, "Port", settings.Port.ToString(CultureInfo.InvariantCulture));
        SetElementValue(model, "Token", settings.Token);
        SetElementValue(model, "Folder", settings.Folder);
        SetElementValue(model, "AllowCommands", settings.AllowCommands.ToString(CultureInfo.InvariantCulture));

        Directory.CreateDirectory(Path.GetDirectoryName(_configFileName)!);
        document.Save(_configFileName);
    }

    internal IReadOnlyList<RemoteServerSettings> LoadRemoteDebugSettings()
    {
        RemoteProtocol[] protocols = Enum.GetValues<RemoteProtocol>();
        try
        {
            XElement? servers = LoadOrCreateDocument()
                .Element(RootElementName)?
                .Element(EmulatorElementName)?
                .Element(GeneralElementName)?
                .Element(RemoteDebuggingElementName);

            return [.. protocols.Select(protocol =>
            {
                RemoteServerSettings defaults = RemoteServerSettings.Default(protocol);
                XElement? server = servers?.Element(protocol.ToString());

                return new RemoteServerSettings(
                    protocol,
                    ReadBool(server?.Element("Enabled")?.Value, defaults.IsEnabled),
                    int.TryParse(server?.Element("Port")?.Value, CultureInfo.InvariantCulture, out int port) ? port : defaults.Port);
            })];
        }
        catch
        {
            return [.. protocols.Select(RemoteServerSettings.Default)];
        }
    }

    internal void SaveRemoteDebugSettings(IReadOnlyList<RemoteServerSettings> settings)
    {
        XDocument document = LoadOrCreateDocument();
        XElement root = GetOrCreateElement(document, RootElementName);
        XElement general = GetOrCreateElement(GetOrCreateElement(root, EmulatorElementName), GeneralElementName);
        XElement servers = GetOrCreateElement(general, RemoteDebuggingElementName);
        foreach (RemoteServerSettings server in settings)
        {
            XElement element = GetOrCreateElement(servers, server.Protocol.ToString());
            SetElementValue(element, "Enabled", server.IsEnabled.ToString(CultureInfo.InvariantCulture));
            SetElementValue(element, "Port", server.Port.ToString(CultureInfo.InvariantCulture));
        }

        Directory.CreateDirectory(Path.GetDirectoryName(_configFileName)!);
        document.Save(_configFileName);
    }

    internal ToolbarPlacement LoadToolbarPlacement(string name)
    {
        try
        {
            XElement? toolbar = LoadOrCreateDocument()
                .Element(RootElementName)?
                .Element(EmulatorElementName)?
                .Element(GeneralElementName)?
                .Element(ToolbarsElementName)?
                .Element(name);

            return new ToolbarPlacement(
                ReadBool(toolbar?.Element("Visible")?.Value, false),
                Enum.TryParse(toolbar?.Element("Side")?.Value, out ToolbarSide side) && Enum.IsDefined(side) ? side : ToolbarSide.Top,
                ReadDouble(toolbar?.Element("Left")?.Value, 0),
                ReadDouble(toolbar?.Element("Top")?.Value, 0));
        }
        catch
        {
            return default;
        }
    }

    internal void SaveToolbarPlacement(string name, ToolbarPlacement placement)
    {
        XDocument document = LoadOrCreateDocument();
        XElement root = GetOrCreateElement(document, RootElementName);
        XElement general = GetOrCreateElement(GetOrCreateElement(root, EmulatorElementName), GeneralElementName);
        GetOrCreateElement(GetOrCreateElement(general, ToolbarsElementName), name).ReplaceNodes(
            new XElement("Visible", placement.IsVisible.ToString(CultureInfo.InvariantCulture)),
            new XElement("Side", placement.Side),
            new XElement("Left", placement.X.ToString(CultureInfo.InvariantCulture)),
            new XElement("Top", placement.Y.ToString(CultureInfo.InvariantCulture)));

        Directory.CreateDirectory(Path.GetDirectoryName(_configFileName)!);
        document.Save(_configFileName);
    }

    internal void SaveKeyboardMapping(string keyboardMapping)
    {
        XDocument document = LoadOrCreateDocument();
        XElement emulator = GetOrCreateElement(GetOrCreateElement(document, RootElementName), EmulatorElementName);
        SetElementValue(GetOrCreateElement(emulator, "Input"), "KeyboardMapping", keyboardMapping);

        Directory.CreateDirectory(Path.GetDirectoryName(_configFileName)!);
        document.Save(_configFileName);
    }

    /// <returns>The keys of each command that the user has changed.</returns>
    internal IReadOnlyDictionary<string, string> LoadShortcuts()
    {
        var shortcuts = new Dictionary<string, string>();
        try
        {
            IEnumerable<XElement> elements = LoadOrCreateDocument()
                .Element(RootElementName)?
                .Element(EmulatorElementName)?
                .Element("Shortcuts")?
                .Elements("Shortcut") ?? [];
            foreach (XElement element in elements)
            {
                if (element.Attribute("Command")?.Value is { Length: > 0 } command)
                {
                    shortcuts[command] = element.Attribute("Keys")?.Value ?? string.Empty;
                }
            }
        }
        catch
        {
            // Then the default ones are used.
        }

        return shortcuts;
    }

    internal void SaveShortcuts(IReadOnlyDictionary<string, string> shortcuts)
    {
        XDocument document = LoadOrCreateDocument();
        XElement emulator = GetOrCreateElement(GetOrCreateElement(document, RootElementName), EmulatorElementName);
        GetOrCreateElement(emulator, "Shortcuts").ReplaceNodes(shortcuts
            .OrderBy(entry => entry.Key, StringComparer.Ordinal)
            .Select(entry => new XElement("Shortcut", new XAttribute("Command", entry.Key), new XAttribute("Keys", entry.Value))));

        Directory.CreateDirectory(Path.GetDirectoryName(_configFileName)!);
        document.Save(_configFileName);
    }

    /// <returns>0 to 100.</returns>
    internal double LoadVolume()
    {
        const double full = 100;
        try
        {
            string? volume = LoadOrCreateDocument()
                .Element(RootElementName)?
                .Element(EmulatorElementName)?
                .Element(GeneralElementName)?
                .Element(VolumeElementName)?.Value;

            return Math.Clamp(ReadDouble(volume, full), 0, full);
        }
        catch
        {
            return full;
        }
    }

    internal void SaveVolume(double volume)
    {
        XDocument document = LoadOrCreateDocument();
        XElement root = GetOrCreateElement(document, RootElementName);
        XElement general = GetOrCreateElement(GetOrCreateElement(root, EmulatorElementName), GeneralElementName);
        GetOrCreateElement(general, VolumeElementName).Value = volume.ToString(CultureInfo.InvariantCulture);

        Directory.CreateDirectory(Path.GetDirectoryName(_configFileName)!);
        document.Save(_configFileName);
    }

    internal PictureSettings LoadPictureSettings()
    {
        PictureSettings standard = PictureSettings.Default;
        try
        {
            XElement? picture = LoadOrCreateDocument()
                .Element(RootElementName)?
                .Element(EmulatorElementName)?
                .Element(GeneralElementName)?
                .Element(PictureElementName);

            return new PictureSettings(
                Enum.TryParse(picture?.Element("Style")?.Value, out PictureStyle style) && Enum.IsDefined(style) ? style : standard.Style,
                Read("ScanLines", standard.ScanLines), Read("CrtScanLines", standard.CrtScanLines),
                Read("Glow", standard.Glow), Read("Stripes", standard.Stripes), Read("Curve", standard.Curve),
                Enum.TryParse(picture?.Element("Blending")?.Value, out FrameBlending blending) && Enum.IsDefined(blending) ? blending : standard.Blending,
                Math.Min(90, Read("BlendSharpness", standard.BlendSharpness)),
                Read("LumaBandwidth", standard.LumaBandwidth, 20, 60), Read("ChromaBandwidth", standard.ChromaBandwidth, 6, 25),
                Read("Saturation", standard.Saturation, 0, 200), ReadBool(picture?.Element("DelayLine")?.Value, standard.DelayLine),
                Read("PhaseError", standard.PhaseError, -45, 45));

            int Read(string name, int value, int min = 0, int max = 100) => (int)Math.Clamp(ReadDouble(picture?.Element(name)?.Value, value), min, max);
        }
        catch
        {
            return standard;
        }
    }

    internal void SavePictureSettings(PictureSettings settings)
    {
        XDocument document = LoadOrCreateDocument();
        XElement root = GetOrCreateElement(document, RootElementName);
        XElement general = GetOrCreateElement(GetOrCreateElement(root, EmulatorElementName), GeneralElementName);
        GetOrCreateElement(general, PictureElementName).ReplaceNodes(
            new XElement("Style", settings.Style),
            new XElement("ScanLines", settings.ScanLines),
            new XElement("CrtScanLines", settings.CrtScanLines),
            new XElement("Glow", settings.Glow),
            new XElement("Stripes", settings.Stripes),
            new XElement("Curve", settings.Curve),
            new XElement("Blending", settings.Blending),
            new XElement("BlendSharpness", settings.BlendSharpness),
            new XElement("LumaBandwidth", settings.LumaBandwidth),
            new XElement("ChromaBandwidth", settings.ChromaBandwidth),
            new XElement("Saturation", settings.Saturation),
            new XElement("DelayLine", settings.DelayLine),
            new XElement("PhaseError", settings.PhaseError));

        Directory.CreateDirectory(Path.GetDirectoryName(_configFileName)!);
        document.Save(_configFileName);
    }

    internal LoadingSettings LoadLoadingSettings()
    {
        try
        {
            XElement? loading = LoadOrCreateDocument()
                .Element(RootElementName)?
                .Element(EmulatorElementName)?
                .Element(GeneralElementName)?
                .Element(LoadingElementName);

            return new LoadingSettings(
                loading?.Element("CassetteFolder")?.Value ?? string.Empty,
                ReadBool(loading?.Element("FullSpeed")?.Value, LoadingSettings.Default.FullSpeed),
                loading?.Elements("RecentFile").Select(file => file.Value).ToArray() ?? []);
        }
        catch
        {
            return LoadingSettings.Default;
        }
    }

    internal void SaveLoadingSettings(LoadingSettings settings)
    {
        XDocument document = LoadOrCreateDocument();
        XElement root = GetOrCreateElement(document, RootElementName);
        XElement general = GetOrCreateElement(GetOrCreateElement(root, EmulatorElementName), GeneralElementName);
        GetOrCreateElement(general, LoadingElementName).ReplaceNodes(
            new XElement("CassetteFolder", settings.CassetteFolder),
            new XElement("FullSpeed", settings.FullSpeed.ToString(CultureInfo.InvariantCulture)),
            settings.RecentFiles.Select(file => new XElement("RecentFile", file)));

        Directory.CreateDirectory(Path.GetDirectoryName(_configFileName)!);
        document.Save(_configFileName);
    }

    public void SaveBasicEditorSettings(AvaloniaBasicEditorSettings settings)
    {
        XDocument document = LoadOrCreateDocument();
        XElement root = GetOrCreateElement(document, RootElementName);
        XElement emulator = GetOrCreateElement(root, EmulatorElementName);
        XElement general = GetOrCreateElement(emulator, GeneralElementName);
        XElement editor = GetOrCreateElement(general, BasicEditorElementName);

        SetElementValue(editor, "AutoSync", settings.AutoSync.ToString(CultureInfo.InvariantCulture));

        GetOrCreateTvcElement(root);
        Directory.CreateDirectory(Path.GetDirectoryName(_configFileName)!);
        document.Save(_configFileName);
    }

    public double LoadSetupDialogTreeWidth()
    {
        try
        {
            XDocument document = LoadOrCreateDocument();
            XElement? layoutElement = document
                .Element(RootElementName)?
                .Element(EmulatorElementName)?
                .Element(GeneralElementName)?
                .Element(SetupDialogLayoutElementName);

            return ReadDouble(layoutElement?.Element("TreeWidth")?.Value, SetupDialogLayoutSettings.Default.TreeWidth);
        }
        catch
        {
            return SetupDialogLayoutSettings.Default.TreeWidth;
        }
    }

    public void SaveSetupDialogTreeWidth(double treeWidth)
    {
        XDocument document = LoadOrCreateDocument();
        XElement root = GetOrCreateElement(document, RootElementName);
        XElement emulator = GetOrCreateElement(root, EmulatorElementName);
        XElement general = GetOrCreateElement(emulator, GeneralElementName);
        XElement layout = GetOrCreateElement(general, SetupDialogLayoutElementName);

        SetElementValue(layout, "TreeWidth", treeWidth.ToString(CultureInfo.InvariantCulture));

        GetOrCreateTvcElement(root);
        Directory.CreateDirectory(Path.GetDirectoryName(_configFileName)!);
        document.Save(_configFileName);
    }

    private WindowPlacement LoadWindowPlacement(string elementName, WindowPlacement fallback)
    {
        try
        {
            XDocument document = LoadOrCreateDocument();
            XElement? placementElement = document
                .Element(RootElementName)?
                .Element(EmulatorElementName)?
                .Element(GeneralElementName)?
                .Element(elementName);

            if (placementElement is null)
            {
                return fallback;
            }

            return new WindowPlacement(
                ReadWindowState(placementElement.Element("State")?.Value),
                ReadDouble(placementElement.Element("Width")?.Value, fallback.Width),
                ReadDouble(placementElement.Element("Height")?.Value, fallback.Height),
                ReadCoordinate(placementElement.Element("Left")?.Value, fallback.X),
                ReadCoordinate(placementElement.Element("Top")?.Value, fallback.Y));
        }
        catch
        {
            return fallback;
        }
    }

    private void SaveWindowPlacement(string elementName, WindowPlacement placement)
    {
        XDocument document = LoadOrCreateDocument();
        XElement root = GetOrCreateElement(document, RootElementName);
        XElement emulator = GetOrCreateElement(root, EmulatorElementName);
        XElement general = GetOrCreateElement(emulator, GeneralElementName);
        XElement mainWindowPos = GetOrCreateElement(general, elementName);

        SetElementValue(mainWindowPos, "State", placement.State.ToString());
        SetElementValue(mainWindowPos, "Width", placement.Width.ToString(CultureInfo.InvariantCulture));
        SetElementValue(mainWindowPos, "Height", placement.Height.ToString(CultureInfo.InvariantCulture));
        SetElementValue(mainWindowPos, "Left", placement.X.ToString(CultureInfo.InvariantCulture));
        SetElementValue(mainWindowPos, "Top", placement.Y.ToString(CultureInfo.InvariantCulture));

        GetOrCreateTvcElement(root);
        Directory.CreateDirectory(Path.GetDirectoryName(_configFileName)!);
        document.Save(_configFileName);
    }

    public AvaloniaThemeMode LoadThemeMode()
    {
        try
        {
            XDocument document = LoadOrCreateDocument();
            string? value = document
                .Element(RootElementName)?
                .Element(EmulatorElementName)?
                .Element(GeneralElementName)?
                .Element(ThemeElementName)?
                .Value;

            return Enum.TryParse(value, ignoreCase: true, out AvaloniaThemeMode mode)
                ? mode
                : AvaloniaThemeMode.Dark;
        }
        catch
        {
            return AvaloniaThemeMode.Dark;
        }
    }

    public void SaveThemeMode(AvaloniaThemeMode mode)
    {
        XDocument document = LoadOrCreateDocument();
        XElement root = GetOrCreateElement(document, RootElementName);
        XElement emulator = GetOrCreateElement(root, EmulatorElementName);
        XElement general = GetOrCreateElement(emulator, GeneralElementName);

        SetElementValue(general, ThemeElementName, mode.ToString());

        GetOrCreateTvcElement(root);
        Directory.CreateDirectory(Path.GetDirectoryName(_configFileName)!);
        document.Save(_configFileName);
    }

    public AvaloniaDockLayoutSettings LoadDockLayout()
    {
        try
        {
            XDocument document = LoadOrCreateDocument();
            XElement? layoutElement = document
                .Element(RootElementName)?
                .Element(EmulatorElementName)?
                .Element(GeneralElementName)?
                .Element(DockLayoutElementName);

            if (layoutElement is null)
            {
                return AvaloniaDockLayoutSettings.Default;
            }

            return new AvaloniaDockLayoutSettings(
                ReadBool(layoutElement.Element("TimingVisible")?.Value, AvaloniaDockLayoutSettings.Default.TimingVisible),
                ReadBool(layoutElement.Element("RegistersVisible")?.Value, AvaloniaDockLayoutSettings.Default.RegistersVisible),
                ReadBool(layoutElement.Element("M6845Visible")?.Value, AvaloniaDockLayoutSettings.Default.M6845Visible),
                ReadBool(layoutElement.Element("AudioVisible")?.Value, AvaloniaDockLayoutSettings.Default.AudioVisible),
                ReadBool(layoutElement.Element("MemoryStatusVisible")?.Value, AvaloniaDockLayoutSettings.Default.MemoryStatusVisible),
                ReadBool(layoutElement.Element("ExecutionHistoryVisible")?.Value, AvaloniaDockLayoutSettings.Default.ExecutionHistoryVisible),
                ReadBool(layoutElement.Element("BasicEditorVisible")?.Value, AvaloniaDockLayoutSettings.Default.BasicEditorVisible),
                ReadBool(ReadElementValue(layoutElement, "CpmDiskImageEditorVisible", "UpmDiskImageEditorVisible"), AvaloniaDockLayoutSettings.Default.CpmDiskImageEditorVisible),
                ReadCpmDiskImageEditorDockPlacement(ReadElementValue(layoutElement, "CpmDiskImageEditorDockPlacement", "UpmDiskImageEditorDockPlacement"), AvaloniaDockLayoutSettings.Default.CpmDiskImageEditorDockPlacement),
                ReadBool(layoutElement.Element("Fat12DiskImageEditorVisible")?.Value, AvaloniaDockLayoutSettings.Default.Fat12DiskImageEditorVisible),
                ReadCpmDiskImageEditorDockPlacement(layoutElement.Element("Fat12DiskImageEditorDockPlacement")?.Value, AvaloniaDockLayoutSettings.Default.Fat12DiskImageEditorDockPlacement),
                ReadDouble(layoutElement.Element("DisplayProportion")?.Value, AvaloniaDockLayoutSettings.Default.DisplayProportion),
                ReadDouble(layoutElement.Element("TimingProportion")?.Value, AvaloniaDockLayoutSettings.Default.TimingProportion),
                ReadDockSide(layoutElement.Element("TimingDockSide")?.Value, AvaloniaDockLayoutSettings.Default.TimingDockSide),
                ReadBool(layoutElement.Element("AsmEditorVisible")?.Value, AvaloniaDockLayoutSettings.Default.AsmEditorVisible),
                ReadBool(layoutElement.Element("ProjectManagerVisible")?.Value, AvaloniaDockLayoutSettings.Default.ProjectManagerVisible),
                ReadBool(layoutElement.Element("ErrorListVisible")?.Value, AvaloniaDockLayoutSettings.Default.ErrorListVisible));
        }
        catch
        {
            return AvaloniaDockLayoutSettings.Default;
        }
    }

    public void SaveDockLayout(AvaloniaDockLayoutSettings layout)
    {
        XDocument document = LoadOrCreateDocument();
        XElement root = GetOrCreateElement(document, RootElementName);
        XElement emulator = GetOrCreateElement(root, EmulatorElementName);
        XElement general = GetOrCreateElement(emulator, GeneralElementName);
        XElement dockLayout = GetOrCreateElement(general, DockLayoutElementName);

        SetElementValue(dockLayout, "TimingVisible", layout.TimingVisible.ToString(CultureInfo.InvariantCulture));
        SetElementValue(dockLayout, "RegistersVisible", layout.RegistersVisible.ToString(CultureInfo.InvariantCulture));
        SetElementValue(dockLayout, "M6845Visible", layout.M6845Visible.ToString(CultureInfo.InvariantCulture));
        SetElementValue(dockLayout, "AudioVisible", layout.AudioVisible.ToString(CultureInfo.InvariantCulture));
        SetElementValue(dockLayout, "MemoryStatusVisible", layout.MemoryStatusVisible.ToString(CultureInfo.InvariantCulture));
        SetElementValue(dockLayout, "ExecutionHistoryVisible", layout.ExecutionHistoryVisible.ToString(CultureInfo.InvariantCulture));
        SetElementValue(dockLayout, "BasicEditorVisible", layout.BasicEditorVisible.ToString(CultureInfo.InvariantCulture));
        SetElementValue(dockLayout, "CpmDiskImageEditorVisible", layout.CpmDiskImageEditorVisible.ToString(CultureInfo.InvariantCulture));
        SetElementValue(dockLayout, "CpmDiskImageEditorDockPlacement", layout.CpmDiskImageEditorDockPlacement.ToString());
        SetElementValue(dockLayout, "Fat12DiskImageEditorVisible", layout.Fat12DiskImageEditorVisible.ToString(CultureInfo.InvariantCulture));
        SetElementValue(dockLayout, "Fat12DiskImageEditorDockPlacement", layout.Fat12DiskImageEditorDockPlacement.ToString());
        SetElementValue(dockLayout, "DisplayProportion", layout.DisplayProportion.ToString(CultureInfo.InvariantCulture));
        SetElementValue(dockLayout, "TimingProportion", layout.TimingProportion.ToString(CultureInfo.InvariantCulture));
        SetElementValue(dockLayout, "TimingDockSide", layout.TimingDockSide.ToString());
        SetElementValue(dockLayout, "AsmEditorVisible", layout.AsmEditorVisible.ToString(CultureInfo.InvariantCulture));
        SetElementValue(dockLayout, "ProjectManagerVisible", layout.ProjectManagerVisible.ToString(CultureInfo.InvariantCulture));
        SetElementValue(dockLayout, "ErrorListVisible", layout.ErrorListVisible.ToString(CultureInfo.InvariantCulture));

        GetOrCreateTvcElement(root);
        Directory.CreateDirectory(Path.GetDirectoryName(_configFileName)!);
        document.Save(_configFileName);
    }

    public AvaloniaAudioSettings LoadAudioSettings()
    {
        try
        {
            XDocument document = LoadOrCreateDocument();
            XElement? audioElement = document
                .Element(RootElementName)?
                .Element(EmulatorElementName)?
                .Element(AudioElementName);

            if (audioElement is null)
            {
                return AvaloniaAudioSettings.Default;
            }

            return new AvaloniaAudioSettings(
                ReadAudioBackend(audioElement.Element("Backend")?.Value, AvaloniaAudioSettings.Default.Backend),
                audioElement.Element("DeviceName")?.Value ?? AvaloniaAudioSettings.Default.DeviceName);
        }
        catch
        {
            return AvaloniaAudioSettings.Default;
        }
    }

    public void SaveAudioSettings(AvaloniaAudioSettings settings)
    {
        XDocument document = LoadOrCreateDocument();
        XElement root = GetOrCreateElement(document, RootElementName);
        XElement emulator = GetOrCreateElement(root, EmulatorElementName);
        XElement audio = GetOrCreateElement(emulator, AudioElementName);

        SetElementValue(audio, "Backend", settings.Backend.ToString());
        SetElementValue(audio, "DeviceName", settings.DeviceName);

        GetOrCreateTvcElement(root);
        Directory.CreateDirectory(Path.GetDirectoryName(_configFileName)!);
        document.Save(_configFileName);
    }

    public AvaloniaGamebaseSettings LoadGamebaseSettings()
    {
        try
        {
            XDocument document = LoadOrCreateDocument();
            XElement? gamebaseElement = document
                .Element(RootElementName)?
                .Element(EmulatorElementName)?
                .Element(GamebaseElementName);

            if (gamebaseElement is null)
            {
                return AvaloniaGamebaseSettings.Default;
            }

            return new AvaloniaGamebaseSettings(
                gamebaseElement.Element("RootFolder")?.Value ?? string.Empty,
                gamebaseElement.Element("DatabaseFile")?.Value ?? string.Empty,
                ReadBool(gamebaseElement.Element("Autostart")?.Value, AvaloniaGamebaseSettings.Default.Autostart));
        }
        catch
        {
            return AvaloniaGamebaseSettings.Default;
        }
    }

    public void SaveGamebaseSettings(AvaloniaGamebaseSettings settings)
    {
        XDocument document = LoadOrCreateDocument();
        XElement root = GetOrCreateElement(document, RootElementName);
        XElement emulator = GetOrCreateElement(root, EmulatorElementName);
        XElement gamebase = GetOrCreateElement(emulator, GamebaseElementName);

        SetElementValue(gamebase, "RootFolder", settings.RootFolder);
        SetElementValue(gamebase, "DatabaseFile", settings.DatabaseFile);
        SetElementValue(gamebase, "Autostart", settings.Autostart.ToString(CultureInfo.InvariantCulture));

        GetOrCreateTvcElement(root);
        Directory.CreateDirectory(Path.GetDirectoryName(_configFileName)!);
        document.Save(_configFileName);
    }

    public AvaloniaTvcConfigurationSettings LoadTvcConfiguration()
    {
        try
        {
            XDocument document = LoadOrCreateDocument();
            XElement? configurationElement = document
                .Element(RootElementName)?
                .Element(TVCElementName)?
                .Element(TVCConfigurationElementName);

            if (configurationElement is null)
            {
                return AvaloniaTvcConfigurationSettings.Default;
            }

            return new AvaloniaTvcConfigurationSettings(
                ReadInt(configurationElement.Element("ComputerVersion")?.Value, AvaloniaTvcConfigurationSettings.Default.ComputerVersion),
                ReadInt(configurationElement.Element("HardwareVersion")?.Value, AvaloniaTvcConfigurationSettings.Default.HardwareVersion),
                ReadInt(configurationElement.Element("ROMVersion")?.Value, AvaloniaTvcConfigurationSettings.Default.RomVersion),
                configurationElement.Element("ROMPath")?.Value ?? string.Empty,
                configurationElement.Element("ExtROMPath")?.Value ?? string.Empty,
                ReadBool(configurationElement.Element("FastBoot")?.Value, AvaloniaTvcConfigurationSettings.Default.FastBoot),
                ReadBool(configurationElement.Element("ClockStretching")?.Value, AvaloniaTvcConfigurationSettings.Default.ClockStretching),
                ReadBool(configurationElement.Element("ColourSwitch")?.Value, AvaloniaTvcConfigurationSettings.Default.ColourSwitch));
        }
        catch
        {
            return AvaloniaTvcConfigurationSettings.Default;
        }
    }

    public void SaveTvcConfiguration(AvaloniaTvcConfigurationSettings settings)
    {
        XDocument document = LoadOrCreateDocument();
        XElement root = GetOrCreateElement(document, RootElementName);
        XElement tvc = GetOrCreateTvcElement(root);
        XElement configuration = GetOrCreateElement(tvc, TVCConfigurationElementName);

        SetElementValue(configuration, "ComputerVersion", settings.ComputerVersion.ToString(CultureInfo.InvariantCulture));
        SetElementValue(configuration, "HardwareVersion", settings.HardwareVersion.ToString(CultureInfo.InvariantCulture));
        SetElementValue(configuration, "ROMVersion", settings.RomVersion.ToString(CultureInfo.InvariantCulture));
        SetElementValue(configuration, "ROMPath", settings.RomPath);
        SetElementValue(configuration, "ExtROMPath", settings.ExtRomPath);
        SetElementValue(configuration, "FastBoot", settings.FastBoot.ToString(CultureInfo.InvariantCulture));
        SetElementValue(configuration, "ClockStretching", settings.ClockStretching.ToString(CultureInfo.InvariantCulture));
        SetElementValue(configuration, "ColourSwitch", settings.ColourSwitch.ToString(CultureInfo.InvariantCulture));

        Directory.CreateDirectory(Path.GetDirectoryName(_configFileName)!);
        document.Save(_configFileName);
    }

    public AvaloniaInputConfigurationSettings LoadInputConfiguration()
    {
        try
        {
            XDocument document = LoadOrCreateDocument();
            XElement? inputElement = document
                .Element(RootElementName)?
                .Element(EmulatorElementName)?
                .Element("Input");

            if (inputElement is null)
            {
                return AvaloniaInputConfigurationSettings.Default;
            }

            string keyboardMapping = inputElement.Element("KeyboardMapping")?.Value ?? "default";

            AvaloniaJoystickSettings? joystick1 = LoadJoystickSettings(inputElement.Element("Joystick1"));
            AvaloniaJoystickSettings? joystick2 = LoadJoystickSettings(inputElement.Element("Joystick2"));

            return new AvaloniaInputConfigurationSettings(keyboardMapping, joystick1, joystick2);
        }
        catch
        {
            return AvaloniaInputConfigurationSettings.Default;
        }
    }

    private AvaloniaJoystickSettings? LoadJoystickSettings(XElement? joystickElement)
    {
        if (joystickElement is null)
            return AvaloniaJoystickSettings.Default;

        return new AvaloniaJoystickSettings(
            joystickElement.Element("DeviceId")?.Value ?? "none",
            ReadInt(joystickElement.Element("DeviceIndex")?.Value, -1),
            ReadInt(joystickElement.Element("LeftChannel")?.Value, 0),
            ReadInt(joystickElement.Element("LeftThreshold")?.Value, 50),
            ReadInt(joystickElement.Element("RightChannel")?.Value, 0),
            ReadInt(joystickElement.Element("RightThreshold")?.Value, 50),
            ReadInt(joystickElement.Element("UpChannel")?.Value, 0),
            ReadInt(joystickElement.Element("UpThreshold")?.Value, 50),
            ReadInt(joystickElement.Element("DownChannel")?.Value, 0),
            ReadInt(joystickElement.Element("DownThreshold")?.Value, 50),
            ReadInt(joystickElement.Element("FireChannel")?.Value, 0),
            ReadInt(joystickElement.Element("FireThreshold")?.Value, 50),
            ReadInt(joystickElement.Element("AccelerationChannel")?.Value, 0),
            ReadInt(joystickElement.Element("AccelerationThreshold")?.Value, 50));
    }

    public void SaveInputConfiguration(string keyboardMapping, AvaloniaJoystickSettings? joystick1 = null, AvaloniaJoystickSettings? joystick2 = null)
    {
        XDocument document = LoadOrCreateDocument();
        XElement root = GetOrCreateElement(document, RootElementName);
        XElement emulator = GetOrCreateElement(root, EmulatorElementName);
        XElement input = GetOrCreateElement(emulator, "Input");

        SetElementValue(input, "KeyboardMapping", keyboardMapping);

        if (joystick1.HasValue)
            SaveJoystickSettings(input, "Joystick1", joystick1.Value);

        if (joystick2.HasValue)
            SaveJoystickSettings(input, "Joystick2", joystick2.Value);

        Directory.CreateDirectory(Path.GetDirectoryName(_configFileName)!);
        document.Save(_configFileName);
    }

    private void SaveJoystickSettings(XElement parent, string elementName, AvaloniaJoystickSettings settings)
    {
        XElement joystick = GetOrCreateElement(parent, elementName);
        SetElementValue(joystick, "DeviceId", settings.DeviceId);
        SetElementValue(joystick, "DeviceIndex", settings.DeviceIndex.ToString());
        SetElementValue(joystick, "LeftChannel", settings.LeftChannel.ToString());
        SetElementValue(joystick, "LeftThreshold", settings.LeftThreshold.ToString());
        SetElementValue(joystick, "RightChannel", settings.RightChannel.ToString());
        SetElementValue(joystick, "RightThreshold", settings.RightThreshold.ToString());
        SetElementValue(joystick, "UpChannel", settings.UpChannel.ToString());
        SetElementValue(joystick, "UpThreshold", settings.UpThreshold.ToString());
        SetElementValue(joystick, "DownChannel", settings.DownChannel.ToString());
        SetElementValue(joystick, "DownThreshold", settings.DownThreshold.ToString());
        SetElementValue(joystick, "FireChannel", settings.FireChannel.ToString());
        SetElementValue(joystick, "FireThreshold", settings.FireThreshold.ToString());
        SetElementValue(joystick, "AccelerationChannel", settings.AccelerationChannel.ToString());
        SetElementValue(joystick, "AccelerationThreshold", settings.AccelerationThreshold.ToString());
    }

    public AvaloniaExpansionSettings LoadExpansionSettings()
    {
        try
        {
            XDocument document = LoadOrCreateDocument();
            XElement? expansionsElement = document
                .Element(RootElementName)?
                .Element(TVCElementName)?
                .Element(ExpansionsElementName);

            if (expansionsElement is null)
            {
                return AvaloniaExpansionSettings.Default;
            }

            var entries = expansionsElement
                .Elements("Expansion")
                .Select(element => (
                    Active: ReadBool(element.Attribute("Active")?.Value, true),
                    Settings: new AvaloniaActiveExpansionSettings(
                        element.Attribute("Id")?.Value ?? string.Empty,
                        ReadInt(element.Attribute("SlotIndex")?.Value, -1),
                        ReadExpansionProperties(element))))
                .Where(entry => !string.IsNullOrWhiteSpace(entry.Settings.Id))
                .GroupBy(entry => entry.Settings.Id, StringComparer.OrdinalIgnoreCase)
                .Select(group => group.First())
                .ToList();

            List<AvaloniaActiveExpansionSettings> activeExpansions = entries
                .Where(entry => entry.Active)
                .Select(entry => entry.Settings)
                .ToList();

            List<AvaloniaActiveExpansionSettings> rememberedExpansions = entries
                .Where(entry => !entry.Active)
                .Select(entry => entry.Settings)
                .ToList();

            if (ReadBool(expansionsElement.Element("Hbm32kMemoryEnabled")?.Value, false) &&
                activeExpansions.All(expansion => !string.Equals(expansion.Id, "HBM", StringComparison.OrdinalIgnoreCase)))
            {
                activeExpansions.Add(new AvaloniaActiveExpansionSettings("HBM", 0));
            }

            return new AvaloniaExpansionSettings(activeExpansions, rememberedExpansions);
        }
        catch
        {
            return AvaloniaExpansionSettings.Default;
        }
    }

    public void SaveExpansionSettings(AvaloniaExpansionSettings settings)
    {
        XDocument document = LoadOrCreateDocument();
        XElement root = GetOrCreateElement(document, RootElementName);
        XElement tvc = GetOrCreateTvcElement(root);
        XElement expansions = GetOrCreateElement(tvc, ExpansionsElementName);

        expansions.Elements("Expansion").Remove();
        expansions.Element("Hbm32kMemoryEnabled")?.Remove();

        foreach (AvaloniaActiveExpansionSettings expansion in settings.ActiveExpansions)
        {
            expansions.Add(CreateExpansionElement(expansion, active: true));
        }

        // Removed expansions are kept (flagged inactive) so their configuration can be recalled when
        // they are added again. Skip any that are also active to avoid duplicates.
        var activeIds = new HashSet<string>(
            settings.ActiveExpansions.Select(expansion => expansion.Id),
            StringComparer.OrdinalIgnoreCase);

        foreach (AvaloniaActiveExpansionSettings expansion in settings.RememberedExpansions)
        {
            if (!string.IsNullOrWhiteSpace(expansion.Id) && !activeIds.Contains(expansion.Id))
            {
                expansions.Add(CreateExpansionElement(expansion, active: false));
            }
        }

        Directory.CreateDirectory(Path.GetDirectoryName(_configFileName)!);
        document.Save(_configFileName);
    }

    private static XElement CreateExpansionElement(AvaloniaActiveExpansionSettings expansion, bool active)
    {
        XElement expansionElement = new(
            "Expansion",
            new XAttribute("Id", expansion.Id),
            new XAttribute("SlotIndex", expansion.SlotIndex),
            new XAttribute("Active", active ? "true" : "false"));

        foreach (KeyValuePair<string, string> property in expansion.Properties.OrderBy(property => property.Key, StringComparer.OrdinalIgnoreCase))
        {
            expansionElement.Add(new XElement(property.Key, property.Value));
        }

        return expansionElement;
    }

    private XDocument LoadOrCreateDocument()
    {
        if (File.Exists(_configFileName))
        {
            return XDocument.Load(_configFileName, LoadOptions.PreserveWhitespace);
        }

        return new XDocument(
            new XDeclaration("1.0", "UTF-8", string.Empty),
            new XElement(
                RootElementName,
                new XElement(EmulatorElementName),
                new XElement(TVCElementName, new XAttribute("Active", "true"))));
    }

    private static XElement GetOrCreateElement(XDocument document, string name)
    {
        XElement? element = document.Element(name);
        if (element is not null)
        {
            return element;
        }

        element = new XElement(name);
        document.Add(element);
        return element;
    }

    private static XElement GetOrCreateElement(XElement parent, string name)
    {
        XElement? element = parent.Element(name);
        if (element is not null)
        {
            return element;
        }

        element = new XElement(name);
        parent.Add(element);
        return element;
    }

    private static XElement? GetFirstElement(XElement? parent, params string[] names)
    {
        if (parent is null)
        {
            return null;
        }

        foreach (string name in names)
        {
            XElement? element = parent.Element(name);
            if (element is not null)
            {
                return element;
            }
        }

        return null;
    }

    private static string? ReadElementValue(XElement? parent, string primaryName, string legacyName)
    {
        return GetFirstElement(parent, primaryName, legacyName)?.Value;
    }

    private static XElement GetOrCreateTvcElement(XElement root)
    {
        XElement? element = root.Element(TVCElementName);
        if (element is not null)
        {
            return element;
        }

        element = new XElement(TVCElementName, new XAttribute("Active", "true"));
        root.Add(element);
        return element;
    }

    private static void SetElementValue(XElement parent, string name, string value)
    {
        XElement element = GetOrCreateElement(parent, name);
        element.Value = value;
    }

    private static WindowState ReadWindowState(string? value)
    {
        return Enum.TryParse(value, out WindowState state)
            ? state
            : WindowState.Normal;
    }

    private static DockWindowState ReadDockWindowState(string? value, DockWindowState fallback)
    {
        return Enum.TryParse(value, ignoreCase: true, out DockWindowState state)
            ? state
            : fallback;
    }

    private static double ReadDouble(string? value, double fallback)
    {
        return double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double result)
            ? result
            : fallback;
    }

    private static bool ReadBool(string? value, bool fallback)
    {
        return bool.TryParse(value, out bool result)
            ? result
            : fallback;
    }

    private static int ReadInt(string? value, int fallback)
    {
        return int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int result)
            ? result
            : fallback;
    }

    private static PortableCpmDiskFormat? ReadCpmDiskFormat(XElement? editorElement)
    {
        XElement? formatElement = editorElement?.Element("Format");
        if (formatElement is null)
        {
            return null;
        }

        int logicalSectorSize = ReadInt(formatElement.Element("LogicalSectorSize")?.Value, 0);
        int totalSectorCount = ReadInt(formatElement.Element("TotalSectorCount")?.Value, 0);
        int reservedSectorCount = ReadInt(formatElement.Element("ReservedSectorCount")?.Value, -1);
        int directoryEntryCount = ReadInt(formatElement.Element("DirectoryEntryCount")?.Value, 0);
        int blockSize = ReadInt(formatElement.Element("BlockSize")?.Value, 0);
        if (logicalSectorSize <= 0 ||
            totalSectorCount <= 0 ||
            reservedSectorCount < 0 ||
            directoryEntryCount <= 0 ||
            blockSize <= 0)
        {
            return null;
        }

        return new PortableCpmDiskFormat
        {
            LogicalSectorSize = logicalSectorSize,
            TotalSectorCount = totalSectorCount,
            ReservedSectorCount = reservedSectorCount,
            DirectoryEntryCount = directoryEntryCount,
            BlockSize = blockSize
        };
    }

    private static void WriteCpmDiskFormat(XElement editorElement, PortableCpmDiskFormat format)
    {
        XElement formatElement = GetOrCreateElement(editorElement, "Format");

        SetElementValue(formatElement, "LogicalSectorSize", format.LogicalSectorSize.ToString(CultureInfo.InvariantCulture));
        SetElementValue(formatElement, "TotalSectorCount", format.TotalSectorCount.ToString(CultureInfo.InvariantCulture));
        SetElementValue(formatElement, "ReservedSectorCount", format.ReservedSectorCount.ToString(CultureInfo.InvariantCulture));
        SetElementValue(formatElement, "DirectoryEntryCount", format.DirectoryEntryCount.ToString(CultureInfo.InvariantCulture));
        SetElementValue(formatElement, "BlockSize", format.BlockSize.ToString(CultureInfo.InvariantCulture));
    }

    private static AvaloniaDockSide ReadDockSide(string? value, AvaloniaDockSide fallback)
    {
        return Enum.TryParse(value, ignoreCase: true, out AvaloniaDockSide result)
            ? result
            : fallback;
    }

    private static CpmDiskImageEditorDockPlacement ReadCpmDiskImageEditorDockPlacement(string? value, CpmDiskImageEditorDockPlacement fallback)
    {
        return Enum.TryParse(value, ignoreCase: true, out CpmDiskImageEditorDockPlacement result)
            ? result
            : fallback;
    }

    private static AvaloniaAudioBackend ReadAudioBackend(string? value, AvaloniaAudioBackend fallback)
    {
        if (string.Equals(value, "WaveOut", StringComparison.OrdinalIgnoreCase))
        {
            return AvaloniaAudioBackend.Sdl2;
        }

        if (!Enum.TryParse(value, ignoreCase: true, out AvaloniaAudioBackend result))
        {
            return fallback;
        }

        return result;
    }

    private static int ReadCoordinate(string? value, int fallback)
    {
        if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int intResult))
        {
            return intResult;
        }

        return double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double doubleResult)
            ? (int)Math.Round(doubleResult)
            : fallback;
    }

    private static IReadOnlyDictionary<string, string> ReadExpansionProperties(XElement expansionElement)
    {
        return expansionElement
            .Elements()
            .Where(element => !string.IsNullOrWhiteSpace(element.Name.LocalName))
            .GroupBy(element => element.Name.LocalName, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(
                group => group.Key,
                group => group.First().Value,
                StringComparer.OrdinalIgnoreCase);
    }
}

internal readonly record struct WindowPlacement(WindowState State, double Width, double Height, int X, int Y)
{
    public static WindowPlacement Default => new(WindowState.Normal, 1024, 720, 100, 100);
    public static WindowPlacement SetupDialogDefault => new(WindowState.Normal, 700, 440, 140, 140);
}

internal readonly record struct FloatingDockWindowPlacement(
    bool Floating,
    DockWindowState State,
    double Width,
    double Height,
    double X,
    double Y)
{
    public static FloatingDockWindowPlacement CpmDiskImageEditorDefault => new(false, DockWindowState.Normal, 780, 520, 160, 160);
    public static FloatingDockWindowPlacement Fat12DiskImageEditorDefault => new(false, DockWindowState.Normal, 780, 520, 180, 180);

    /// <summary>In the middle of the main window.</summary>
    public static FloatingDockWindowPlacement KeyboardDefault => new(false, DockWindowState.Normal, 1000, 590, double.NaN, double.NaN);
}

internal readonly record struct AvaloniaDockLayoutSettings(
    bool TimingVisible,
    bool RegistersVisible,
    bool M6845Visible,
    bool AudioVisible,
    bool MemoryStatusVisible,
    bool ExecutionHistoryVisible,
    bool BasicEditorVisible,
    bool CpmDiskImageEditorVisible,
    CpmDiskImageEditorDockPlacement CpmDiskImageEditorDockPlacement,
    bool Fat12DiskImageEditorVisible,
    CpmDiskImageEditorDockPlacement Fat12DiskImageEditorDockPlacement,
    double DisplayProportion,
    double TimingProportion,
    AvaloniaDockSide TimingDockSide,
    bool AsmEditorVisible,
    bool ProjectManagerVisible,
    bool ErrorListVisible)
{
    public static AvaloniaDockLayoutSettings Default => new(true, true, true, true, true, true, false, false, CpmDiskImageEditorDockPlacement.CoreTools, false, CpmDiskImageEditorDockPlacement.CoreTools, 0.75, 0.25, AvaloniaDockSide.Right, false, false, false);
}

/// <param name="Proportion">Height of the debugger's dock.</param>
/// <param name="Panes">By the id of the window.</param>
internal sealed record DebuggerSettings(double Proportion, IReadOnlyDictionary<string, DebugPaneSettings> Panes)
{
    public const double DefaultProportion = 0.4;
}

/// <param name="State">What the window shows, in its own words.</param>
internal readonly record struct DebugPaneSettings(bool IsVisible, string? State);

internal enum AvaloniaDockSide
{
    Left,
    Right,
    Top,
    Bottom
}

internal enum CpmDiskImageEditorDockPlacement
{
    CoreTools,
    Documents,
    ToolLeft,
    ToolRight,
    ToolTop,
    ToolBottom
}

public readonly record struct AvaloniaAudioSettings(AvaloniaAudioBackend Backend, string DeviceName)
{
    public static AvaloniaAudioSettings Default => new(AvaloniaAudioBackend.Sdl2, string.Empty);
}

public enum AvaloniaAudioBackend
{
    Sdl2,
    Disabled
}

internal readonly record struct SetupDialogLayoutSettings(double TreeWidth)
{
    public static SetupDialogLayoutSettings Default => new(230);
}

public readonly record struct AvaloniaGamebaseSettings(
    string RootFolder,
    string DatabaseFile,
    bool Autostart)
{
    public static AvaloniaGamebaseSettings Default => new(string.Empty, string.Empty, true);
}

public readonly record struct CpmDiskImageEditorSettings(
    string ImageFileName,
    PortableCpmDiskFormat? Format)
{
    public static CpmDiskImageEditorSettings Default => new(string.Empty, null);
}

/// <summary>Where a toolbar is: X or Y along an edge of the window, or both on the screen when it floats.</summary>
internal readonly record struct ToolbarPlacement(bool IsVisible, ToolbarSide Side, double X, double Y);

internal enum ToolbarSide
{
    Top,
    Bottom,
    Left,
    Right,
    Floating
}

/// <param name="CassetteFolder">Where LOAD and SAVE work, or empty for the tape.</param>
/// <param name="FullSpeed">While a tape or a disk moves.</param>
/// <param name="RecentFiles">The newest first.</param>
internal sealed record LoadingSettings(string CassetteFolder, bool FullSpeed, IReadOnlyList<string> RecentFiles)
{
    public static LoadingSettings Default { get; } = new(string.Empty, true, []);
}

public readonly record struct AvaloniaBasicEditorSettings(bool AutoSync)
{
    public static AvaloniaBasicEditorSettings Default => new(false);
}

public readonly record struct AvaloniaTvcConfigurationSettings(
    int ComputerVersion,
    int HardwareVersion,
    int RomVersion,
    string RomPath,
    string ExtRomPath,
    bool FastBoot,
    bool ClockStretching,
    bool ColourSwitch = true)
{
    public static AvaloniaTvcConfigurationSettings Default => new(1, 1, 1, string.Empty, string.Empty, true, false);
}

public readonly record struct AvaloniaInputConfigurationSettings(
    string KeyboardMapping,
    AvaloniaJoystickSettings? Joystick1,
    AvaloniaJoystickSettings? Joystick2)
{
    public static AvaloniaInputConfigurationSettings Default => new(
        "default",
        AvaloniaJoystickSettings.Default,
        AvaloniaJoystickSettings.Default);
}

public readonly record struct AvaloniaJoystickSettings(
    string DeviceId,
    int DeviceIndex,
    int LeftChannel,
    int LeftThreshold,
    int RightChannel,
    int RightThreshold,
    int UpChannel,
    int UpThreshold,
    int DownChannel,
    int DownThreshold,
    int FireChannel,
    int FireThreshold,
    int AccelerationChannel,
    int AccelerationThreshold)
{
    public static AvaloniaJoystickSettings Default => new(
        "none",
        -1,
        0, 50,  // Left: Undefined, threshold 50
        0, 50,  // Right: Undefined, threshold 50
        0, 50,  // Up: Undefined, threshold 50
        0, 50,  // Down: Undefined, threshold 50
        0, 50,  // Fire: Undefined, threshold 50
        0, 50); // Acceleration: Undefined, threshold 50
}

public readonly record struct AvaloniaActiveExpansionSettings(
    string Id,
    int SlotIndex,
    IReadOnlyDictionary<string, string> Properties)
{
    public AvaloniaActiveExpansionSettings(string id, int slotIndex)
        : this(id, slotIndex, new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase))
    {
    }
}

public readonly record struct AvaloniaExpansionSettings(
    IReadOnlyList<AvaloniaActiveExpansionSettings> ActiveExpansions,
    IReadOnlyList<AvaloniaActiveExpansionSettings> RememberedExpansions)
{
    /// <summary>
    /// Backwards-compatible constructor. Expansions that are removed from the machine are kept in
    /// <see cref="RememberedExpansions"/> (flagged inactive in the config file) so that their
    /// configuration can be recalled when they are added again.
    /// </summary>
    public AvaloniaExpansionSettings(IReadOnlyList<AvaloniaActiveExpansionSettings> activeExpansions)
        : this(activeExpansions, Array.Empty<AvaloniaActiveExpansionSettings>())
    {
    }

    public bool ContentEquals(AvaloniaExpansionSettings other)
    {
        AvaloniaActiveExpansionSettings[] left = Normalize(ActiveExpansions).ToArray();
        AvaloniaActiveExpansionSettings[] right = Normalize(other.ActiveExpansions).ToArray();
        return left.Length == right.Length &&
            left.Zip(right).All(pair =>
                string.Equals(pair.First.Id, pair.Second.Id, StringComparison.OrdinalIgnoreCase) &&
                pair.First.SlotIndex == pair.Second.SlotIndex &&
                PropertiesEqual(pair.First.Properties, pair.Second.Properties));
    }

    public bool IsActive(string expansionId)
    {
        return ActiveExpansions.Any(expansion => string.Equals(expansion.Id, expansionId, StringComparison.OrdinalIgnoreCase));
    }

    public int GetSlotIndex(string expansionId)
    {
        return ActiveExpansions
            .FirstOrDefault(expansion => string.Equals(expansion.Id, expansionId, StringComparison.OrdinalIgnoreCase))
            .SlotIndex;
    }

    public AvaloniaActiveExpansionSettings? GetActiveExpansion(string expansionId)
    {
        return ActiveExpansions
            .Cast<AvaloniaActiveExpansionSettings?>()
            .FirstOrDefault(expansion => string.Equals(expansion?.Id, expansionId, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Returns the remembered (previously removed) configuration for an expansion, if any.</summary>
    public AvaloniaActiveExpansionSettings? GetRememberedExpansion(string expansionId)
    {
        return RememberedExpansions
            .Cast<AvaloniaActiveExpansionSettings?>()
            .FirstOrDefault(expansion => string.Equals(expansion?.Id, expansionId, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Returns a copy with <paramref name="updates"/> merged into the active expansion's
    /// <c>Properties</c>. Used to persist live runtime configuration (e.g. a card's USB mode toggle)
    /// back into the config file without exposing it on the Setup screen. Returns an unchanged copy
    /// when the expansion is not currently active.
    /// </summary>
    public AvaloniaExpansionSettings WithMergedActiveProperties(
        string expansionId,
        IReadOnlyDictionary<string, string> updates)
    {
        if (string.IsNullOrWhiteSpace(expansionId) || updates.Count == 0)
        {
            return this;
        }

        var activeExpansions = ActiveExpansions.ToList();
        int index = activeExpansions.FindIndex(
            expansion => string.Equals(expansion.Id, expansionId, StringComparison.OrdinalIgnoreCase));
        if (index < 0)
        {
            return this;
        }

        var mergedProperties = new Dictionary<string, string>(
            activeExpansions[index].Properties,
            StringComparer.OrdinalIgnoreCase);
        foreach (KeyValuePair<string, string> update in updates)
        {
            mergedProperties[update.Key] = update.Value;
        }

        activeExpansions[index] = new AvaloniaActiveExpansionSettings(
            activeExpansions[index].Id,
            activeExpansions[index].SlotIndex,
            mergedProperties);

        return new AvaloniaExpansionSettings(activeExpansions, RememberedExpansions);
    }

    public static AvaloniaExpansionSettings Default =>
        new(Array.Empty<AvaloniaActiveExpansionSettings>(), Array.Empty<AvaloniaActiveExpansionSettings>());

    private static IEnumerable<AvaloniaActiveExpansionSettings> Normalize(IEnumerable<AvaloniaActiveExpansionSettings> expansions)
    {
        return expansions
            .Where(expansion => !string.IsNullOrWhiteSpace(expansion.Id))
            .Select(expansion => new AvaloniaActiveExpansionSettings(
                expansion.Id.Trim(),
                expansion.SlotIndex,
                expansion.Properties))
            .OrderBy(expansion => expansion.Id, StringComparer.OrdinalIgnoreCase)
            .ThenBy(expansion => expansion.SlotIndex);
    }

    private static bool PropertiesEqual(IReadOnlyDictionary<string, string> left, IReadOnlyDictionary<string, string> right)
    {
        return left.Count == right.Count &&
            left.All(property =>
                right.TryGetValue(property.Key, out string? rightValue) &&
                string.Equals(property.Value, rightValue, StringComparison.Ordinal));
    }
}
