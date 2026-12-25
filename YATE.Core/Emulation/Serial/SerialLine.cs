#nullable enable

using System.Net;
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

    /// <summary>A TCP client on this computer; the cable counts as unplugged while none is connected.</summary>
    Listen,

    /// <summary>YATE connects to a TCP server on this computer.</summary>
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
    private const int KeptLength = 64 * 1024;

    private readonly object _lock = new();
    private readonly Queue<byte> _incoming = new();
    private readonly StringBuilder _kept = new();
    private TcpListener? _listener;
    private TcpClient? _client;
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
    /// Changes the peer. A TCP port that cannot be used throws a <see cref="SocketException"/>, a serial port an
    /// <see cref="IOException"/>, and the line is then unplugged.
    /// </summary>
    public void SetPeer(SerialPeerKind kind, int port = DefaultPort, string serialPortName = "")
    {
        StopPeer();
        lock (_lock)
        {
            Kind = kind;
            Port = port;
            SerialPortName = serialPortName;
            _incoming.Clear();
        }

        try
        {
            if (kind == SerialPeerKind.Listen)
            {
                var listener = new TcpListener(IPAddress.Loopback, port);
                listener.Start();
                Port = ((IPEndPoint)listener.LocalEndpoint).Port;
                _stop = new CancellationTokenSource();
                _listener = listener;
                _ = AcceptAsync(listener, _stop.Token);
            }
            else if (kind == SerialPeerKind.Connect)
            {
                var client = new TcpClient { NoDelay = true };
                if (!client.ConnectAsync(IPAddress.Loopback, port).Wait(TimeSpan.FromSeconds(3)))
                {
                    client.Dispose();
                    throw new SocketException((int)SocketError.TimedOut);
                }

                _stop = new CancellationTokenSource();
                Attach(client, _stop.Token);
            }
            else if (kind == SerialPeerKind.SerialPort)
            {
                Attach(serialPortName.Length > 0 ? _openSerialPort(serialPortName) : throw new IOException("No serial port is chosen."));
            }
        }
        catch (Exception exception) when (exception is SocketException or AggregateException or IOException)
        {
            StopPeer();
            lock (_lock)
            {
                Kind = SerialPeerKind.Unplugged;
            }

            Changed?.Invoke();
            if (exception is IOException)
            {
                throw;
            }

            throw exception as SocketException ?? exception.InnerException as SocketException ?? new SocketException();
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
                SerialPeerKind.Listen => _client is null ? $"waiting for a client on TCP port {Port}" : $"a client on TCP port {Port}",
                SerialPeerKind.SerialPort => _serialPort is null ? $"{SerialPortName}, closed"
                    : $"{SerialPortName}, {_format}" + (IsReady ? string.Empty : ", not ready to receive"),
                SerialPeerKind.Connect => _client is null ? $"TCP port {Port}, closed" : $"the server on TCP port {Port}",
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
        NetworkStream? stream;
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
            stream = _client?.GetStream();
        }

        try
        {
            stream?.Write([value]);
        }
        catch (Exception exception) when (exception is IOException or ObjectDisposedException or InvalidOperationException)
        {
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

                client.NoDelay = true;
                Attach(client, stop);
                Changed?.Invoke();
            }
        }
        catch (Exception exception) when (exception is OperationCanceledException or SocketException or ObjectDisposedException)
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

    private void Attach(TcpClient client, CancellationToken stop)
    {
        lock (_lock)
        {
            _client = client;
        }

        _ = ReadAsync(client, stop);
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
        lock (_lock)
        {
            client = _client;
            _client = null;
            serialPort = _serialPort;
            _serialPort = null;
        }

        _stop?.Cancel();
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
