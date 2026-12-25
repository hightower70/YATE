#nullable enable

using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using YATE.Core.Emulation.Chips;

namespace YATE.Core.Emulation.Serial;

/// <summary>What is at the far end of the serial card's cable.</summary>
public enum SerialPeerKind
{
    /// <summary>No cable: CTS and DSR are off, so the TVC waits when it sends.</summary>
    Unplugged,

    /// <summary>YATE itself: text and files sent by the user, and a capture file.</summary>
    Host,

    /// <summary>A TCP client; the cable counts as unplugged while none is connected.</summary>
    Listen,

    /// <summary>YATE connects to a TCP server, and again and again while there is none. The cable is then unplugged.</summary>
    Connect,

    /// <summary>A serial port of this computer.</summary>
    SerialPort
}

/// <summary>
/// The far end of the serial card's cable, outside the machine's state, like a disk. The card takes bytes from it and gives
/// it what the TVC sends. It can be used from any thread.
/// </summary>
public sealed class SerialLine : IDisposable
{
    public const int DefaultPort = 6585;
    public const string ThisComputer = "127.0.0.1";
    private const int KeptLength = 64 * 1024;
    private const int MaxQueuedLength = 1024 * 1024; // more is left with a TCP peer
    private static readonly TimeSpan s_connectTime = TimeSpan.FromSeconds(10); // Windows takes seconds even to refuse
    private static readonly TimeSpan s_retryTime = TimeSpan.FromSeconds(1);

    private readonly object _lock = new();
    private readonly Queue<byte> _incoming = new();
    private readonly StringBuilder _kept = new();
    private TcpListener? _listener;
    private TcpClient? _client;
    private string _clientAddress = string.Empty;
    private string _connectError = string.Empty;
    private CancellationTokenSource? _stop;
    private FileStream? _capture;
    private bool _isDisposed;
    private readonly Func<string, IHostSerialPort> _openSerialPort;
    private IHostSerialPort? _serialPort;
    private SerialFormat _format = SerialFormat.Default;
    private (byte Mode, double BaudRate) _lastSetting;
    private bool _requestToSend;

    /// <param name="openSerialPort">Opens a serial port by its name, or null for those of this computer.</param>
    public SerialLine(Func<string, IHostSerialPort>? openSerialPort = null)
    {
        _openSerialPort = openSerialPort ?? (name => new HostSerialPort(name));
    }

    public SerialPeerKind Kind { get; private set; }
    public int Port { get; private set; }
    public string SerialPortName { get; private set; } = string.Empty;

    /// <summary>The name or address of the computer that YATE connects to.</summary>
    public string Host { get; private set; } = ThisComputer;

    /// <summary>Clients of other computers can connect too. There is no password, so it is off unless the user turns it on.</summary>
    public bool AllowsNetwork { get; private set; }

    /// <summary>The addresses at which other computers can reach this one.</summary>
    public static IReadOnlyList<string> GetAddresses()
    {
        try
        {
            var adapters = NetworkInterface.GetAllNetworkInterfaces()
                .Where(adapter => adapter.OperationalStatus == OperationalStatus.Up && adapter.NetworkInterfaceType != NetworkInterfaceType.Loopback)
                .Select(adapter => adapter.GetIPProperties())
                .ToLookup(adapter => adapter.GatewayAddresses.Any(gateway => gateway.Address.AddressFamily == AddressFamily.InterNetwork && !gateway.Address.Equals(IPAddress.Any)));

            // Those without a gateway are mostly virtual ones.
            return [.. (adapters.Contains(true) ? adapters[true] : adapters[false])
                .SelectMany(adapter => adapter.UnicastAddresses)
                .Where(address => address.Address.AddressFamily == AddressFamily.InterNetwork)
                .Select(address => address.Address.ToString())
                .Distinct()];
        }
        catch (Exception exception) when (exception is NetworkInformationException or PlatformNotSupportedException)
        {
            return [];
        }
    }

    /// <summary>The peer sends only while the TVC's RTS is on, as with the factory cable. Off: whenever the card can take a byte.</summary>
    public bool WaitsForRequestToSend { get; set; } = true;

    public string? CapturePath { get; private set; }
    public long SentCount { get; private set; }
    public long ReceivedCount { get; private set; }

    /// <summary>The connection or what was sent has changed. It may come on any thread.</summary>
    public event Action? Changed;

    public bool IsConnected
    {
        get
        {
            lock (_lock)
            {
                return Kind == SerialPeerKind.Host || _client is not null || _serialPort is not null;
            }
        }
    }

    /// <summary>The peer can take data. Only a serial port can tell that it cannot, and only with flow control.</summary>
    public bool IsReady
    {
        get
        {
            lock (_lock)
            {
                return IsConnected && (_serialPort is null || !WaitsForRequestToSend || _serialPort.IsPeerReady);
            }
        }
    }

    /// <summary>Bytes for the TVC that wait.</summary>
    public int QueuedCount
    {
        get
        {
            lock (_lock)
            {
                return _incoming.Count;
            }
        }
    }

    /// <summary>
    /// Changes the peer. A TCP port that YATE cannot wait on throws a <see cref="SocketException"/>, a serial port that
    /// cannot be used an <see cref="IOException"/>, and the line is then unplugged. A server that is not there is no
    /// error: YATE goes on trying.
    /// </summary>
    /// <param name="host">The computer to connect to.</param>
    /// <param name="allowsNetwork">Other computers can connect when YATE waits for a client.</param>
    public void SetPeer(SerialPeerKind kind, int port = DefaultPort, string serialPortName = "", string host = ThisComputer, bool allowsNetwork = false)
    {
        StopPeer();
        lock (_lock)
        {
            Kind = kind;
            Port = port;
            SerialPortName = serialPortName;
            Host = string.IsNullOrWhiteSpace(host) ? ThisComputer : host.Trim();
            AllowsNetwork = allowsNetwork;
            _connectError = string.Empty;
            _incoming.Clear();
        }

        try
        {
            if (kind == SerialPeerKind.Listen)
            {
                var listener = new TcpListener(allowsNetwork ? IPAddress.Any : IPAddress.Loopback, port);
                listener.Start();
                Port = ((IPEndPoint)listener.LocalEndpoint).Port;
                _stop = new CancellationTokenSource();
                _listener = listener;
                CancellationToken stop = _stop.Token;
                _ = Task.Run(() => AcceptAsync(listener, stop));
            }
            else if (kind == SerialPeerKind.Connect)
            {
                _stop = new CancellationTokenSource();
                CancellationToken stop = _stop.Token;
                string server = Host;
                _ = Task.Run(() => ConnectAsync(server, port, stop));
            }
            else if (kind == SerialPeerKind.SerialPort)
            {
                Attach(serialPortName.Length > 0 ? _openSerialPort(serialPortName) : throw new IOException("No serial port is chosen."));
            }
        }
        catch (Exception exception) when (exception is SocketException or IOException)
        {
            StopPeer();
            lock (_lock)
            {
                Kind = SerialPeerKind.Unplugged;
            }

            Changed?.Invoke();
            throw;
        }

        Changed?.Invoke();
    }

    /// <summary>Bytes for the TVC, after those that wait. A TCP peer's own bytes are mixed in as they come.</summary>
    public void Queue(ReadOnlySpan<byte> bytes)
    {
        lock (_lock)
        {
            foreach (byte value in bytes)
            {
                _incoming.Enqueue(value);
            }
        }

        Changed?.Invoke();
    }

    public void QueueFile(string path) => Queue(File.ReadAllBytes(path));

    /// <summary>Everything the TVC sends is also appended to this file; null stops it.</summary>
    public void SetCapture(string? path)
    {
        lock (_lock)
        {
            _capture?.Dispose();
            _capture = null;
            CapturePath = null;
            if (path is not null)
            {
                _capture = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read);
                CapturePath = path;
            }
        }

        Changed?.Invoke();
    }

    /// <summary>The last 64 KiB the TVC sent, each byte as a character.</summary>
    public string Kept
    {
        get
        {
            lock (_lock)
            {
                return _kept.ToString();
            }
        }
    }

    public void ClearKept()
    {
        lock (_lock)
        {
            _kept.Clear();
        }

        Changed?.Invoke();
    }

    public string Describe()
    {
        lock (_lock)
        {
            string peer = Kind switch
            {
                SerialPeerKind.Host => "YATE",
                SerialPeerKind.Listen => (_client is null ? "waiting for a client" : "a client")
                    + (AllowsNetwork ? _client is null ? " from any computer" : $" from {_clientAddress}" : string.Empty) + $" on TCP port {Port}",
                SerialPeerKind.SerialPort => _serialPort is null ? $"{SerialPortName}, closed"
                    : $"{SerialPortName}, {_format}" + (IsReady ? string.Empty : ", not ready to receive"),
                SerialPeerKind.Connect => _client is not null ? $"connected to {Host}, TCP port {Port}"
                    : $"{Host}, TCP port {Port}: " + (_connectError.Length > 0 ? $"{_connectError}, trying again" : "connecting"),
                _ => "unplugged"
            };
            return $"{peer}; sent {SentCount}, received {ReceivedCount}" + (_incoming.Count > 0 ? $", {_incoming.Count} waiting" : string.Empty);
        }
    }

    /// <summary>For the card: at most this many bytes for the TVC.</summary>
    public byte[] Take(int count)
    {
        lock (_lock)
        {
            count = Math.Min(count, _incoming.Count);
            if (count <= 0)
            {
                return [];
            }

            byte[] bytes = new byte[count];
            for (int i = 0; i < count; i++)
            {
                bytes[i] = _incoming.Dequeue();
            }

            ReceivedCount += count;
            return bytes;
        }
    }

    /// <summary>
    /// For the card: what the 8251A tells the other end. It reaches a serial port only, which takes over the speed and
    /// format of the TVC.
    /// </summary>
    /// <param name="baudRate">The rate the 8251A runs at now.</param>
    /// <param name="isReceived">The TVC receives from this line.</param>
    public void FollowUsart(I8251 usart, double baudRate, bool isReceived = true)
    {
        lock (_lock)
        {
            bool requestToSend = (isReceived && usart.RequestToSend) || !WaitsForRequestToSend;
            if (_requestToSend != requestToSend)
            {
                _requestToSend = requestToSend;
                _serialPort?.SetRequestToSend(requestToSend);
            }

            var setting = (usart.Control, baudRate);
            if (setting == _lastSetting || usart.IsModeWritePending)
            {
                return;
            }

            _lastSetting = setting;
            if (baudRate > 0 && SerialFormat.FromUsart(usart.Control, baudRate) is { } format && format != _format)
            {
                _format = format;
                _serialPort?.SetFormat(format);
            }
        }
    }

    /// <summary>For the card: a character the TVC sent.</summary>
    public void Send(byte value)
    {
        TcpClient? client;
        lock (_lock)
        {
            SentCount++;
            if (_kept.Length >= KeptLength)
            {
                _kept.Remove(0, KeptLength / 4);
            }

            _kept.Append((char)value);
            try
            {
                _capture?.WriteByte(value);
                _capture?.Flush();
            }
            catch (IOException)
            {
            }

            _serialPort?.Write(value);
            client = _client;
        }

        try
        {
            client?.GetStream().Write([value]);
        }
        catch (Exception exception) when (exception is IOException or ObjectDisposedException or InvalidOperationException)
        {
            client?.Dispose(); // it is gone or does not take anything
        }

        Changed?.Invoke();
    }

    private async Task AcceptAsync(TcpListener listener, CancellationToken stop)
    {
        try
        {
            while (!stop.IsCancellationRequested)
            {
                TcpClient client = await listener.AcceptTcpClientAsync(stop);
                bool isBusy;
                lock (_lock)
                {
                    isBusy = _client is not null;
                }

                if (isBusy)
                {
                    client.Dispose(); // one cable, one peer
                    continue;
                }

                try
                {
                    if (Attach(client, stop))
                    {
                        _ = ReadAsync(client, stop);
                    }
                }
                catch (SocketException)
                {
                    client.Dispose(); // it has gone already
                }
            }
        }
        catch (Exception exception) when (exception is OperationCanceledException or SocketException or ObjectDisposedException)
        {
        }
    }

    private async Task ConnectAsync(string host, int port, CancellationToken stop)
    {
        try
        {
            while (true)
            {
                var client = new TcpClient();
                string error = "the connection was closed";
                try
                {
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
                    timeout.CancelAfter(s_connectTime);
                    await client.ConnectAsync(host, port, timeout.Token);
                    if (Attach(client, stop))
                    {
                        await ReadAsync(client, stop);
                    }
                }
                catch (SocketException exception)
                {
                    error = exception.SocketErrorCode switch
                    {
                        SocketError.ConnectionRefused => "nothing waits there",
                        SocketError.HostNotFound or SocketError.NoData or SocketError.TryAgain => "no such computer",
                        SocketError.TimedOut or SocketError.HostUnreachable or SocketError.NetworkUnreachable => "no answer",
                        _ => new SocketException((int)exception.SocketErrorCode).Message.TrimEnd('.')
                    };
                }
                catch (ArgumentException)
                {
                    error = "no such computer";
                }
                catch (OperationCanceledException) when (!stop.IsCancellationRequested)
                {
                    error = "no answer";
                }

                client.Dispose();
                stop.ThrowIfCancellationRequested();
                lock (_lock)
                {
                    _connectError = error;
                }

                Changed?.Invoke();
                await Task.Delay(s_retryTime, stop);
            }
        }
        catch (Exception exception) when (exception is OperationCanceledException or ObjectDisposedException)
        {
        }
    }

    private void Attach(IHostSerialPort port)
    {
        lock (_lock)
        {
            _serialPort = port;
            port.SetFormat(_format);
            port.SetRequestToSend(_requestToSend);
        }

        port.Closed += () =>
        {
            lock (_lock)
            {
                if (_serialPort != port)
                {
                    return;
                }

                _serialPort = null;
            }

            port.Dispose();
            Changed?.Invoke();
        };
        port.Received += bytes => Queue(bytes);
    }

    /// <summary>False if the peer was changed meanwhile; the client is then closed.</summary>
    private bool Attach(TcpClient client, CancellationToken stop)
    {
        client.NoDelay = true;
        client.SendTimeout = 1000; // the machine waits for it

        // A computer that is turned off does not close the connection.
        client.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true);
        client.Client.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveTime, 5);
        client.Client.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveInterval, 2);
        client.Client.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveRetryCount, 3);
        string address = (client.Client.RemoteEndPoint as IPEndPoint)?.Address.ToString() ?? string.Empty;
        lock (_lock)
        {
            if (stop.IsCancellationRequested)
            {
                client.Dispose();
                return false;
            }

            _client = client;
            _clientAddress = address;
        }

        Changed?.Invoke();
        return true;
    }

    private async Task ReadAsync(TcpClient client, CancellationToken stop)
    {
        byte[] buffer = new byte[4096];
        try
        {
            NetworkStream stream = client.GetStream();
            int length;
            while ((length = await stream.ReadAsync(buffer, stop)) > 0)
            {
                Queue(buffer.AsSpan(0, length));
                while (QueuedCount > MaxQueuedLength)
                {
                    await Task.Delay(50, stop);
                }
            }
        }
        catch (Exception exception) when (exception is IOException or OperationCanceledException or ObjectDisposedException or SocketException)
        {
        }

        lock (_lock)
        {
            if (_client == client)
            {
                _client = null;
            }
        }

        client.Dispose();
        if (!_isDisposed)
        {
            Changed?.Invoke();
        }
    }

    private void StopPeer()
    {
        TcpClient? client;
        IHostSerialPort? serialPort;
        _stop?.Cancel(); // before the lock, so that no client comes after it
        lock (_lock)
        {
            client = _client;
            _client = null;
            serialPort = _serialPort;
            _serialPort = null;
        }

        _stop?.Dispose();
        _stop = null;
        _listener?.Stop();
        _listener = null;
        client?.Dispose();
        serialPort?.Dispose();
    }

    public void Dispose()
    {
        _isDisposed = true;
        StopPeer();
        lock (_lock)
        {
            _capture?.Dispose();
            _capture = null;
        }
    }
}
