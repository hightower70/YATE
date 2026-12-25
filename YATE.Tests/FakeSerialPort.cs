using YATE.Core.Emulation.Serial;

namespace YATE.Tests;

/// <summary>A serial port of the host that the test holds the other end of.</summary>
internal sealed class FakeSerialPort(string name) : IHostSerialPort
{
    public string Name { get; } = name;
    public bool IsPeerReady { get; set; }
    public bool RequestToSend { get; private set; }
    public bool IsDisposed { get; private set; }
    public SerialFormat? Format { get; private set; }
    public List<byte> Written { get; } = [];

    public event Action<byte[]>? Received;
    public event Action? Closed;

    public void Write(byte value) => Written.Add(value);
    public void SetRequestToSend(bool isOn) => RequestToSend = isOn;
    public void SetFormat(SerialFormat format) => Format = format;
    public void Dispose() => IsDisposed = true;
    public void Receive(params byte[] bytes) => Received?.Invoke(bytes);
    public void Unplug() => Closed?.Invoke();
}
