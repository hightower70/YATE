using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Threading.Tasks;
using Avalonia.Threading;
using YATE.Automation;
using YATE.Automation.Building;
using YATE.Automation.Mcp;
using YATE.AvaloniaHost.Configuration;
using YATE.AvaloniaHost.Debugging;
using YATE.AvaloniaHost.Ide;
using YATE.Ide.Contracts;

namespace YATE.AvaloniaHost.LanguageModel;

/// <summary>
/// Lets language models use the machine in the window: the switch and its settings, the list of their calls, and the
/// pause. For the user interface thread.
/// </summary>
public sealed class LanguageModelPaneViewModel : DebugPaneViewModel
{
    private const int MaxCalls = 500;
    private const int MinPort = 1024;
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private readonly IMachineHost _host;
    private readonly AvaloniaWindowPlacementSettings _storage;
    private readonly ToolCallLog _log = new();
    private LanguageModelSettings _settings;
    private TvcMachine? _machine;
    private TvcTools? _tools;
    private McpHttpServer? _server;
    private string _portText;
    private string _statusText = string.Empty;
    private ToolCallItem? _selectedCall;
    private bool _isChanging;

    internal LanguageModelPaneViewModel(DebuggerController debugger, IMachineHost host, AvaloniaWindowPlacementSettings storage)
        : base(debugger, "LanguageModel", "Language Model")
    {
        _host = host;
        _storage = storage;
        _settings = storage.LoadLanguageModelSettings();
        _portText = _settings.Port.ToString();
        _log.Changed += call => Dispatcher.UIThread.Post(() => Show(call));
        UpdateStatus();
    }

    public ObservableCollection<ToolCallItem> Calls { get; } = new();

    public ToolCallItem? SelectedCall
    {
        get => _selectedCall;
        set => SetProperty(ref _selectedCall, value);
    }

    /// <summary>The server listens.</summary>
    public bool IsOn => _server is not null;

    public bool CanEdit => !IsOn && !_isChanging;
    public bool CanSwitch => !_isChanging;
    public bool IsPaused => _log.IsPaused;
    public string PauseText => IsPaused ? "Resume model" : "Pause model";

    public string PortText
    {
        get => _portText;
        set => SetProperty(ref _portText, value);
    }

    public string Folder
    {
        get => _settings.Folder;
        set
        {
            _settings = _settings with { Folder = value ?? string.Empty };
            OnPropertyChanged();
        }
    }

    public bool AllowCommands
    {
        get => _settings.AllowCommands;
        set
        {
            _settings = _settings with { AllowCommands = value };
            OnPropertyChanged();
        }
    }

    public string StatusText
    {
        get => _statusText;
        private set => SetProperty(ref _statusText, value);
    }

    private string Url => $"http://127.0.0.1:{_settings.Port}{McpHttpServer.Path}";

    /// <summary>The command that adds this server to Claude Code.</summary>
    public string Command => $"claude mcp add --transport http yate {Url} --header \"Authorization: Bearer {_settings.Token}\"";

    /// <summary>The same for the many clients that have a JSON file for this.</summary>
    public string Json => JsonSerializer.Serialize(
        new { mcpServers = new { yate = new { type = "http", url = Url, headers = new { Authorization = $"Bearer {_settings.Token}" } } } }, JsonOptions);

    /// <summary>Switches the server on if it was on when the program was used last.</summary>
    public void Restore()
    {
        if (_settings.IsEnabled)
        {
            Start();
        }
    }

    public async Task SetOnAsync(bool isOn)
    {
        if (_isChanging || isOn == IsOn)
        {
            return;
        }

        if (!isOn)
        {
            await StopAsync();
        }
        else if (!Start())
        {
            return;
        }

        _settings = _settings with { IsEnabled = isOn };
        Save();
    }

    /// <summary>Ends what a model is doing now, and refuses its calls until the user presses the button again.</summary>
    public void TogglePause()
    {
        if (IsPaused)
        {
            _log.Resume();
        }
        else
        {
            _log.Pause();
            _tools?.ReleaseJoysticks();
        }

        UpdateStatus();
    }

    /// <summary>Clients that know the old token are locked out.</summary>
    public void RenewToken()
    {
        if (CanEdit)
        {
            _settings = _settings with { Token = McpHttpServer.CreateToken() };
            StatusText = "There is a new token. Set up your clients again.";
            Save();
        }
    }

    public void ReportCopied(string what) => StatusText = $"{what} copied. It contains the token, which is like a password for the emulator.";

    /// <summary>For the end of the program: does not wait.</summary>
    public void Shutdown()
    {
        _ = _server?.DisposeAsync().AsTask();
        _server = null;
    }

    protected override void Refresh()
    {
    }

    private bool Start()
    {
        if (!int.TryParse(_portText, out int port) || port is < MinPort or > ushort.MaxValue)
        {
            StatusText = $"The port must be a number from {MinPort} to {ushort.MaxValue}.";
            return false;
        }

        _settings = _settings with
        {
            Port = port,
            Folder = _settings.Folder.Trim(),
            Token = _settings.Token.Length == 0 ? McpHttpServer.CreateToken() : _settings.Token
        };
        try
        {
            if (!Path.IsPathFullyQualified(_settings.Folder))
            {
                throw new IOException("The folder needs a full path.");
            }

            Directory.CreateDirectory(_settings.Folder);
            _machine ??= new TvcMachine(Debugger.Session, Debugger.Program);
            _tools = new TvcTools(
                new Workspace([_settings.Folder]), IdePlugins.Instance.ProjectTypes.ToArray(),
                GetBuildOptions, _machine, _host);
            _server = new McpHttpServer(port, _settings.Token, _tools, _log);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or NotSupportedException)
        {
            StatusText = $"Not switched on. {ex.Message}";
            return false;
        }

        _log.Resume();
        OnSwitched();

        return true;
    }

    private async Task StopAsync()
    {
        McpHttpServer server = _server!;
        _isChanging = true;
        _server = null;
        OnSwitched();
        await server.DisposeAsync();
        _tools?.Dispose();
        _tools = null;
        _isChanging = false;
        OnSwitched();
    }

    private BuildOptions GetBuildOptions(IProjectType projectType) => new()
    {
        PluginSettings = IdePlugins.Instance.FindPluginForProjectType(projectType.Id) is { } plugin
            ? IdePluginSettings.Instance.GetAll(plugin.Id)
            : new Dictionary<string, string>(),
        AllowCommands = _settings.AllowCommands
    };

    private void Show(ToolCall call)
    {
        if (Calls.LastOrDefault(item => item.Call.Id == call.Id) is { } known)
        {
            known.Call = call;
            return;
        }

        if (call.State != ToolCallState.Running)
        {
            return; // the user has cleared the list
        }

        if (Calls.Count == MaxCalls)
        {
            Calls.RemoveAt(0);
        }

        Calls.Add(new ToolCallItem(call));
    }

    private void OnSwitched()
    {
        OnPropertyChanged(nameof(IsOn));
        OnPropertyChanged(nameof(CanEdit));
        OnPropertyChanged(nameof(CanSwitch));
        OnPropertyChanged(nameof(Folder));
        UpdateStatus();
    }

    private void UpdateStatus()
    {
        OnPropertyChanged(nameof(IsPaused));
        OnPropertyChanged(nameof(PauseText));
        StatusText = (IsOn, IsPaused) switch
        {
            (false, _) => "Off. When it is on, a language model on this computer can see, use and debug the TVC in this window.",
            (true, true) => "Paused. All calls are refused.",
            _ => $"On, at {Url}"
        };
    }

    private void Save()
    {
        try
        {
            _storage.SaveLanguageModelSettings(_settings);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            StatusText = $"The settings could not be saved. {ex.Message}";
        }
    }
}
