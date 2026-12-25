#nullable enable

using System.Collections.Concurrent;
using System.IO.Ports;

namespace YATE.Core.Emulation.Serial;

/// <summary>How characters look on the line. Stop bits are counted in halves: 2, 3 or 4.</summary>
public sealed record SerialFormat(int BaudRate, int DataBits, bool HasParity, bool IsEvenParity, int StopHalves)
{
    private static readonly int[] s_rates = [110, 150, 300, 600, 1200, 2400, 4800, 9600, 19200, 38400];

    /// <summary>The TVC's own default.</summary>
    public static SerialFormat Default { get; } = new(1200, 8, false, false, 4);

    /// <summary>
    /// The format an 8251A is set to, or null if its rate is not a usual one within 3%: the sound generator makes the
    /// clock, so it is anything while there is sound.
    /// </summary>
    public static SerialFormat? FromUsart(byte mode, double rate)
    {
        int nearest = s_rates.MinBy(value => Math.Abs(value - rate));
        if (Math.Abs(nearest - rate) > nearest * 0.03)
        {
            return null;
        }

        int stopHalves = (mode >> 6) switch { 2 => 3, 3 => 4, _ => 2 };
        return new SerialFormat(nearest, 5 + ((mode >> 2) & 3), (mode & 0x10) != 0, (mode & 0x30) == 0x30, stopHalves);
    }

    public override string ToString() =>
        $"{BaudRate} baud, {DataBits}{(!HasParity ? "N" : IsEvenParity ? "E" : "O")}{StopHalves switch { 2 => "1", 3 => "1.5", _ => "2" }}";
}

/// <summary>A serial port of the computer that YATE runs on. Nothing here waits for the line.</summary>
public interface IHostSerialPort : IDisposable
{
    /// <summary>The other end can take data: CTS and DSR are on.</summary>
    bool IsPeerReady { get; }

    void Write(byte value);
    void SetRequestToSend(bool isOn);
    void SetFormat(SerialFormat format);

    /// <summary>Bytes that came, on any thread.</summary>
    event Action<byte[]>? Received;

    /// <summary>The port is gone, such as an adapter that was pulled out.</summary>
    event Action? Closed;
}

public sealed class HostSerialPort : IHostSerialPort
{
    private readonly SerialPort _port;
    private readonly BlockingCollection<Action> _work = new();
    private volatile bool _isPeerReady;
    private volatile bool _isDisposed;
    private int _isClosed;

    /// <summary>Opens the port, or throws an <see cref="IOException"/>.</summary>
    public HostSerialPort(string name)
    {
        try
        {
            _port = new SerialPort(name) { DtrEnable = true, WriteTimeout = 2000 };
            Apply(SerialFormat.Default);
            _port.PinChanged += (_, _) => ReadPins();
            _port.Open();
            ReadPins();
        }
        catch (Exception exception) when (IsPortError(exception))
        {
            _port?.Dispose();
            throw new IOException($"{name} cannot be used: {exception.Message}", exception);
        }

        new Thread(Work) { IsBackground = true, Name = "Serial port " + name }.Start();
    }

    public event Action<byte[]>? Received
    {
        add
        {
            bool isFirst = _received is null;
            _received += value;
            if (isFirst)
            {
                _ = ReadAsync();
            }
        }
        remove => _received -= value;
    }

    public event Action? Closed;

    private event Action<byte[]>? _received;

    public bool IsPeerReady => _isPeerReady;

    public static IReadOnlyList<string> GetNames()
    {
        try
        {
            return [.. SerialPort.GetPortNames().Distinct().OrderBy(name => name.Length).ThenBy(name => name, StringComparer.OrdinalIgnoreCase)];
        }
        catch (Exception exception) when (IsPortError(exception))
        {
            return [];
        }
    }

    public void Write(byte value) => Post(() => _port.Write([value], 0, 1));
    public void SetRequestToSend(bool isOn) => Post(() => _port.RtsEnable = isOn);
    public void SetFormat(SerialFormat format) => Post(() => Apply(format));

    public void Dispose()
    {
        if (_isDisposed)
        {
            return;
        }

        _isDisposed = true;
        _work.CompleteAdding();
        Close();
    }

    private static bool IsPortError(Exception exception) =>
        exception is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or PlatformNotSupportedException;

    private void Post(Action action)
    {
        try
        {
            _work.Add(action);
        }
        catch (InvalidOperationException)
        {
            // closed meanwhile
        }
    }

    private void Work()
    {
        foreach (Action action in _work.GetConsumingEnumerable())
        {
            if (_isDisposed)
            {
                return;
            }

            try
            {
                action();
            }
            catch (Exception exception) when (exception is TimeoutException || IsPortError(exception))
            {
                // A character that does not go out or a format the port does not know: the line goes on without it.
            }
        }
    }

    private void Apply(SerialFormat format)
    {
        _port.BaudRate = format.BaudRate;
        _port.DataBits = format.DataBits;
        _port.Parity = !format.HasParity ? Parity.None : format.IsEvenParity ? Parity.Even : Parity.Odd;
        _port.StopBits = format.StopHalves switch { 2 => StopBits.One, 3 => StopBits.OnePointFive, _ => StopBits.Two };
    }

    private void ReadPins()
    {
        try
        {
            _isPeerReady = _port.CtsHolding && _port.DsrHolding;
        }
        catch (Exception exception) when (IsPortError(exception))
        {
            _isPeerReady = false;
        }
    }

    private async Task ReadAsync()
    {
        byte[] buffer = new byte[1024];
        try
        {
            Stream stream = _port.BaseStream;
            int length;
            while ((length = await stream.ReadAsync(buffer).ConfigureAwait(false)) > 0)
            {
                _received?.Invoke(buffer[..length]);
            }
        }
        catch (Exception exception) when (exception is OperationCanceledException or TimeoutException || IsPortError(exception))
        {
        }

        if (!_isDisposed)
        {
            Close();
            Closed?.Invoke();
        }
    }

    private void Close()
    {
        if (Interlocked.Exchange(ref _isClosed, 1) != 0)
        {
            return;
        }

        try
        {
            _port.Dispose();
        }
        catch (Exception exception) when (IsPortError(exception))
        {
            // an adapter that was pulled out
        }
    }
}
