using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Threading;
using YATE.Automation;
using YATE.Automation.Remote;
using YATE.AvaloniaHost.Configuration;
using YATE.AvaloniaHost.Debugging;
using YATE.AvaloniaHost.ViewModels;

namespace YATE.AvaloniaHost.RemoteDebugging;

/// <summary>The switches of the text monitor, the GDB stub and the DeZog server. For the user interface thread.</summary>
public sealed class RemoteDebugPaneViewModel : DebugPaneViewModel
{
    private readonly IMachineHost _host;
    private readonly AvaloniaWindowPlacementSettings _storage;
    private RemoteMachine? _machine;

    internal RemoteDebugPaneViewModel(DebuggerController debugger, IMachineHost host, AvaloniaWindowPlacementSettings storage)
        : base(debugger, "RemoteDebugging", "Remote Debugging")
    {
        _host = host;
        _storage = storage;
        Servers = [.. storage.LoadRemoteDebugSettings().Select(settings => new RemoteServerItem(this, settings))];
    }

    public IReadOnlyList<RemoteServerItem> Servers { get; }

    /// <summary>Some server is on; the window shows it.</summary>
    public bool IsAnyOn => Servers.Any(server => server.IsOn);

    /// <summary>Switches the servers on that were on when the program was used last.</summary>
    public void Restore()
    {
        foreach (RemoteServerItem server in Servers.Where(server => server.Settings.IsEnabled))
        {
            server.Start();
        }
    }

    /// <summary>For the end of the program: does not wait.</summary>
    public void Shutdown()
    {
        foreach (RemoteServerItem server in Servers)
        {
            server.Shutdown();
        }

        _machine?.Dispose();
    }

    protected override void Refresh()
    {
    }

    internal RemoteMachine Machine => _machine ??= new RemoteMachine(new TvcMachine(Debugger.Session, Debugger.Program), _host);

    internal void Save()
    {
        try
        {
            _storage.SaveRemoteDebugSettings([.. Servers.Select(server => server.Settings)]);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Servers[0].StatusText = $"The settings could not be saved. {ex.Message}";
        }

        OnPropertyChanged(nameof(IsAnyOn));
    }
}

/// <summary>One server: its switch, port and state.</summary>
public sealed class RemoteServerItem : ViewModelBase
{
    private const int MinPort = 1024;

    private readonly RemoteDebugPaneViewModel _owner;
    private RemoteDebugServer? _server;
    private string _portText;
    private string _statusText = string.Empty;
    private bool _isChanging;

    internal RemoteServerItem(RemoteDebugPaneViewModel owner, RemoteServerSettings settings)
    {
        _owner = owner;
        Settings = settings;
        _portText = settings.Port.ToString();
        UpdateStatus();
    }

    internal RemoteServerSettings Settings { get; private set; }

    public string Name => Settings.Protocol switch
    {
        RemoteProtocol.Monitor => "Text monitor (VICE commands)",
        RemoteProtocol.Gdb => "GDB stub (gdb, DeZog, Ghidra, IDA)",
        _ => "DeZog server (DZRP)"
    };

    public bool IsOn => _server is not null;
    public bool CanEdit => !IsOn && !_isChanging;
    public bool CanSwitch => !_isChanging;

    public string PortText
    {
        get => _portText;
        set => SetProperty(ref _portText, value);
    }

    public string StatusText
    {
        get => _statusText;
        set => SetProperty(ref _statusText, value);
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

        Settings = Settings with { IsEnabled = isOn };
        _owner.Save();
    }

    internal bool Start()
    {
        if (!int.TryParse(_portText, out int port) || port is < MinPort or > ushort.MaxValue)
        {
            StatusText = $"The port must be a number from {MinPort} to {ushort.MaxValue}.";
            return false;
        }

        try
        {
            _server = new RemoteDebugServer(Settings.Protocol, port, _owner.Machine);
        }
        catch (InvalidOperationException ex)
        {
            StatusText = $"Not switched on. {ex.Message}";
            return false;
        }

        _server.ClientsChanged += () => Dispatcher.UIThread.Post(UpdateStatus);
        Settings = Settings with { Port = port };
        OnSwitched();

        return true;
    }

    internal void Shutdown()
    {
        _ = _server?.DisposeAsync().AsTask();
        _server = null;
    }

    private async Task StopAsync()
    {
        RemoteDebugServer server = _server!;
        _isChanging = true;
        _server = null;
        OnSwitched();
        await server.DisposeAsync(); // the clients' breakpoints go, and the machine runs on
        _isChanging = false;
        OnSwitched();
    }

    private void OnSwitched()
    {
        OnPropertyChanged(nameof(IsOn));
        OnPropertyChanged(nameof(CanEdit));
        OnPropertyChanged(nameof(CanSwitch));
        UpdateStatus();
    }

    private void UpdateStatus()
    {
        if (_server is null)
        {
            StatusText = "Off";
            return;
        }

        int port = _server.Port;
        string connect = Settings.Protocol switch
        {
            RemoteProtocol.Monitor => $"telnet 127.0.0.1 {port}",
            RemoteProtocol.Gdb => $"target remote 127.0.0.1:{port}",
            _ => $"\"remoteType\": \"dzrp\", \"dzrp\": {{ \"hostname\": \"127.0.0.1\", \"port\": {port} }}"
        };
        int clients = _server.ClientCount;
        StatusText = $"{(clients == 0 ? "Waiting" : clients == 1 ? "1 client" : $"{clients} clients")}. Connect with: {connect}";
    }
}
