using System.Net.Sockets;
using YATE.Core.Emulation;
using YATE.Core.Emulation.Expansions;
using YATE.Core.Emulation.Serial;
using YATE.Core.Emulation.States;

namespace YATE.Expansion.Mux8;

/// <summary>
/// Videoton's 8 line multiplexer: the serial card's 8251A with a register that chooses the line it receives from, and
/// one that keeps lines from getting what it sends. After its manual, 210-07696-11.
/// </summary>
public sealed class Mux8Expansion : IPortableTvcExpansion, IPortableTvcState
{
    public const string ExpansionId = "MUX8";
    public const string SlotIndexSettingName = "SlotIndex";
    public const int LineCount = 8;

    private readonly int _slotIndex;
    private readonly IReadOnlyList<Mux8LineSettings> _settings;
    private readonly Func<string, IHostSerialPort>? _openSerialPort;
    private readonly SerialLine?[] _lines = new SerialLine?[LineCount];
    private readonly string?[] _errors = new string?[LineCount];

    /// <param name="settings">What is at the end of each line; those that are missing are unplugged.</param>
    /// <param name="openSerialPort">Opens a serial port by its name, or null for those of this computer.</param>
    public Mux8Expansion(int slotIndex, IReadOnlyList<Mux8LineSettings> settings, Func<string, IHostSerialPort>? openSerialPort = null)
    {
        _slotIndex = Math.Clamp(slotIndex, 0, PortableTvcCardSlotManager.SlotCount - 1);
        _settings = settings;
        _openSerialPort = openSerialPort;
    }

    public string Id => ExpansionId;
    public string DisplayName => "8-Line Multiplexer Card";

    /// <summary>The far ends of the cables while the card is in.</summary>
    public IReadOnlyList<SerialLine?> Lines => _lines;

    /// <summary>Why the chosen peer of a line could not be set up, or null.</summary>
    public IReadOnlyList<string?> LineErrors => _errors;

    /// <summary>The card that is in, for the window's pane.</summary>
    internal static Mux8Expansion? Installed { get; private set; }

    internal int SlotIndex => _slotIndex;
    internal Mux8Card Card { get; } = new();

    public void Install(PortableTvcCore core)
    {
        // Together, as a serial port can take seconds.
        Task.WaitAll([.. Enumerable.Range(0, LineCount).Select(i => Task.Run(() => SetUpLine(i)))]);
        for (int i = 0; i < LineCount; i++)
        {
            Card.Lines[i] = _lines[i];
        }

        Card.Sound = core.Sound;
        Card.Now = () => core.Cpu.TotalTState;
        Card.HostInput = core.HostInput;
        core.CardSlots.InsertCard(_slotIndex, Card);
        Installed = this;
    }

    public void Remove(PortableTvcCore core)
    {
        core.CardSlots.RemoveCard(_slotIndex);
        if (Installed == this)
        {
            Installed = null;
        }

        Card.HostInput = null;
        for (int i = 0; i < LineCount; i++)
        {
            Card.Lines[i] = null;
            _lines[i]?.Dispose();
            _lines[i] = null;
        }
    }

    public void SyncState(StateArchive archive)
    {
        archive.ExpectSlot(_slotIndex, DisplayName);
        Card.SyncState(archive);
    }

    private void SetUpLine(int index)
    {
        Mux8LineSettings settings = index < _settings.Count ? _settings[index] : Mux8LineSettings.GetDefault(index);
        var line = new SerialLine(_openSerialPort) { WaitsForRequestToSend = settings.RtsFlow };
        _errors[index] = null;
        try
        {
            line.SetPeer(settings.Peer, settings.TcpPort, settings.SerialPortName, settings.Host, settings.AllowsNetwork);
        }
        catch (SocketException exception)
        {
            _errors[index] = $"TCP port {settings.TcpPort} cannot be used: {exception.Message}";
        }
        catch (IOException exception)
        {
            _errors[index] = exception.Message;
        }

        _lines[index] = line;
    }
}

/// <summary>What is at the far end of a line.</summary>
/// <param name="RtsFlow">The other end sends only while the TVC receives from this line, and the TVC is told when it cannot take data.</param>
/// <param name="Host">The computer to connect to.</param>
/// <param name="AllowsNetwork">Other computers can connect. All lines of the card share it.</param>
public sealed record Mux8LineSettings(SerialPeerKind Peer, int TcpPort, string SerialPortName = "", bool RtsFlow = true,
    string Host = SerialLine.ThisComputer, bool AllowsNetwork = false)
{
    private const string PeerName = "Line";
    private const string TcpPortName = "TcpPort";
    private const string SerialPortSettingName = "SerialPort";
    private const string RtsFlowName = "RtsFlow";
    private const string HostName = "Host";
    private const string AllowsNetworkName = "AllowsNetwork";

    public static Mux8LineSettings GetDefault(int index) => new(SerialPeerKind.Unplugged, SerialLine.DefaultPort + index);

    public static Mux8LineSettings Read(IReadOnlyDictionary<string, string> settings, int index)
    {
        Mux8LineSettings line = GetDefault(index);
        if (settings.TryGetValue(PeerName + index, out string? peerText) && Enum.TryParse(peerText, ignoreCase: true, out SerialPeerKind peer) && Enum.IsDefined(peer))
        {
            line = line with { Peer = peer };
        }

        if (settings.TryGetValue(TcpPortName + index, out string? portText) && int.TryParse(portText, out int port) && port is > 0 and < 65536)
        {
            line = line with { TcpPort = port };
        }

        if (settings.TryGetValue(SerialPortSettingName + index, out string? serialPortName))
        {
            line = line with { SerialPortName = serialPortName };
        }

        if (settings.TryGetValue(RtsFlowName + index, out string? flowText) && bool.TryParse(flowText, out bool rtsFlow))
        {
            line = line with { RtsFlow = rtsFlow };
        }

        if (settings.TryGetValue(HostName + index, out string? host) && !string.IsNullOrWhiteSpace(host))
        {
            line = line with { Host = host };
        }

        if (settings.TryGetValue(AllowsNetworkName, out string? networkText) && bool.TryParse(networkText, out bool allowsNetwork))
        {
            line = line with { AllowsNetwork = allowsNetwork };
        }

        return line;
    }

    public void Write(IDictionary<string, string> settings, int index)
    {
        settings[PeerName + index] = Peer.ToString();
        settings[TcpPortName + index] = TcpPort.ToString();
        settings[SerialPortSettingName + index] = SerialPortName;
        settings[RtsFlowName + index] = RtsFlow.ToString();
        settings[HostName + index] = Host;
        settings[AllowsNetworkName] = AllowsNetwork.ToString();
    }
}
