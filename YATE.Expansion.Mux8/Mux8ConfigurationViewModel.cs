using System.ComponentModel;
using System.Runtime.CompilerServices;
using YATE.AvaloniaExpansion;
using YATE.Core.Emulation.Serial;

namespace YATE.Expansion.Mux8;

public sealed class Mux8ConfigurationViewModel
{
    private Mux8ConfigurationViewModel(IReadOnlyList<Mux8LineViewModel> lines)
    {
        Lines = lines;
    }

    public IReadOnlyList<Mux8LineViewModel> Lines { get; }

    public static Mux8ConfigurationViewModel FromSettings(IDictionary<string, string> settings, IReadOnlyList<ExpansionSerialPortInfo> serialPorts)
    {
        var values = new Dictionary<string, string>(settings, StringComparer.OrdinalIgnoreCase);
        return new(
        [
            .. Enumerable.Range(0, Mux8Expansion.LineCount)
                .Select(i => new Mux8LineViewModel(i, Mux8LineSettings.Read(values, i), [.. serialPorts.Select(port => port.PortName)]))
        ]);
    }

    public void Save(IDictionary<string, string> settings)
    {
        for (int i = 0; i < Lines.Count; i++)
        {
            Lines[i].ToSettings().Write(settings, i);
        }
    }
}

/// <summary>A choice of what a line goes to.</summary>
public sealed record Mux8PeerChoice(SerialPeerKind Kind, string Name);

public sealed class Mux8LineViewModel : INotifyPropertyChanged
{
    private static readonly Mux8PeerChoice[] s_peers =
    [
        new(SerialPeerKind.Unplugged, "Nothing (unplugged)"),
        new(SerialPeerKind.Host, "YATE: text and files"),
        new(SerialPeerKind.Listen, "TCP: wait for a client"),
        new(SerialPeerKind.Connect, "TCP: connect to server"),
        new(SerialPeerKind.SerialPort, "A serial port")
    ];

    private Mux8PeerChoice _peer;

    public Mux8LineViewModel(int index, Mux8LineSettings settings, IReadOnlyList<string> serialPorts)
    {
        Name = $"Line {index}:";
        _peer = Peers.First(peer => peer.Kind == settings.Peer);
        TcpPort = settings.TcpPort;
        SerialPortName = settings.SerialPortName;
        RtsFlow = settings.RtsFlow;

        // One that is not there now stays chosen.
        SerialPorts = SerialPortName.Length == 0 || serialPorts.Contains(SerialPortName) ? serialPorts : [SerialPortName, .. serialPorts];
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Name { get; }
    public IReadOnlyList<Mux8PeerChoice> Peers => s_peers;
    public IReadOnlyList<string> SerialPorts { get; }

    public Mux8PeerChoice Peer
    {
        get => _peer;
        set
        {
            if (value is not null && _peer != value)
            {
                _peer = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(IsTcp));
                OnPropertyChanged(nameof(IsSerialPort));
                OnPropertyChanged(nameof(IsPlugged));
            }
        }
    }

    public decimal? TcpPort { get; set; }
    public string? SerialPortName { get; set; }
    public bool RtsFlow { get; set; }

    public bool IsTcp => Peer.Kind is SerialPeerKind.Listen or SerialPeerKind.Connect;
    public bool IsSerialPort => Peer.Kind == SerialPeerKind.SerialPort;
    public bool IsPlugged => Peer.Kind != SerialPeerKind.Unplugged;

    public Mux8LineSettings ToSettings() =>
        new(Peer.Kind, (int)Math.Clamp(TcpPort ?? SerialLine.DefaultPort, 1, 65535), SerialPortName ?? string.Empty, RtsFlow);

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
