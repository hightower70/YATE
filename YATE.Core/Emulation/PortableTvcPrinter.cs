#nullable enable

using System.Text;
using YATE.Core.Emulation.States;

namespace YATE.Core.Emulation;

public sealed class PortableTvcPrinter : IPortableTvcState, IDisposable
{
    private readonly Func<ulong> _getCpuTicks;
    private readonly ulong _ackDelay;
    private readonly StringBuilder _lineBuffer = new();

    private byte _dataRegister;
    private int _dstrb;
    private int _nack;
    private ulong _timestamp;
    private StreamWriter? _logWriter;

    public PortableTvcPrinter(PortableTvcPorts ports, Func<ulong> getCpuTicks, Func<int, ulong> microsecToCpuTicks)
    {
        _getCpuTicks = getCpuTicks;
        _ackDelay = microsecToCpuTicks(10);

        ports.AddPortWriter(0x01, PortWrite01H);
        ports.AddPortReset(0x01, PortReset01H);

        ports.AddPortWriter(0x06, PortWrite06H);
        ports.AddPortReset(0x06, PortReset06H);

        ports.AddPortReader(0x5b, PortRead5BH);
        ports.AddPortReset(0x5b, PortReset5BH);

        Reset();
    }

    public string? LogFilePath { get; private set; }

    /// <summary>The machine repeats something it has printed already.</summary>
    internal bool IsMuted { get; set; }

    public bool IsLoggingEnabled => _logWriter is not null;

    public void StartLogging(string filePath)
    {
        StopLogging();

        string? directory = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        _logWriter = new StreamWriter(filePath, append: true, encoding);
        _logWriter.AutoFlush = true;
        LogFilePath = filePath;
    }

    public void StopLogging()
    {
        _lineBuffer.Clear();
        _logWriter?.Dispose();
        _logWriter = null;
        LogFilePath = null;
    }

    public void Reset()
    {
        _dataRegister = 0;
        _dstrb = 1;
        _nack = 1;
        _timestamp = 0;
    }

    public void SyncState(StateArchive archive)
    {
        archive.Sync(ref _dataRegister);
        archive.Sync(ref _dstrb);
        archive.Sync(ref _nack);
        archive.Sync(ref _timestamp);
        string line = archive.Sync(_lineBuffer.ToString());
        _lineBuffer.Clear().Append(line);
    }

    public void Dispose()
    {
        StopLogging();
    }

    private void PortWrite01H(ushort address, byte data)
    {
        _dataRegister = data;
    }

    private void PortReset01H()
    {
        _dataRegister = 0;
    }

    private void PortWrite06H(ushort address, byte data)
    {
        int dstrb = (data >> 7) & 0x01;

        // DSTRB falling edge latches one byte to the printer.
        if (_dstrb != 0 && dstrb == 0)
        {
            WriteCharacter(_dataRegister);
            _timestamp = _getCpuTicks();
            _nack = 1;
        }

        _dstrb = dstrb;
    }

    private void PortReset06H()
    {
        _dstrb = 1;
    }

    private void PortRead5BH(ushort address, ref byte data)
    {
        if (_getCpuTicks() - _timestamp > _ackDelay)
        {
            _nack = 0;
        }

        data = (byte)((data & 0x7f) | (_nack != 0 ? 0x80 : 0));
    }

    private void PortReset5BH()
    {
        _nack = 1;
        _timestamp = _getCpuTicks();
    }

    private void WriteCharacter(byte value)
    {
        char tvcChar = TvcCharacterCodePage.TvcCharToUnicodeChar((char)value);

        if (tvcChar != '\r' && tvcChar != '\n')
        {
            _lineBuffer.Append(tvcChar);
        }

        if (tvcChar != '\r')
        {
            return;
        }

        if (_logWriter is null || IsMuted)
        {
            _lineBuffer.Clear();
            return;
        }

        try
        {
            _logWriter.WriteLine(_lineBuffer.ToString());
        }
        catch
        {
            // Keep emulation running even if file write fails.
        }

        _lineBuffer.Clear();
    }

    private static class TvcCharacterCodePage
    {
        public static char TvcCharToUnicodeChar(char tvc)
        {
            return (byte)tvc < 128 ? tvc : TvcToUnicode[(byte)tvc - 128];
        }

        private static readonly char[] TvcToUnicode =
        {
            '\x00c1', '\x00c9', '\x00cd', '\x00d3', '\x00d6', '\x0150', '\x00da', '\x00dc', '\x0170', '\x0089', '\x008a', '\x008b', '\x008c', '\x008d', '\x008e', '\x008f',
            '\x00e1', '\x00e9', '\x00ed', '\x00f3', '\x00f6', '\x0151', '\x00fa', '\x00fc', '\x0171', '\x0099', '\x009a', '\x009b', '\x009c', '\x009d', '\x009e', '\x009f',
            '\x00a0', '\x00a1', '\x00a2', '\x00a3', '\x00a4', '\x00a5', '\x00a6', '\x00a7', '\x00a8', '\x00a9', '\x00aa', '\x00ab', '\x00ac', '\x00ad', '\x00ae', '\x00af',
            '\x00b0', '\x00b1', '\x00b2', '\x00b3', '\x00b4', '\x00b5', '\x00b6', '\x00b7', '\x00b8', '\x00b9', '\x00ba', '\x00bb', '\x00bc', '\x00bd', '\x00be', '\x00bf',
            '\x00c0', '\x00c1', '\x00c2', '\x00c3', '\x00c4', '\x00c5', '\x00c6', '\x00c7', '\x00c8', '\x00c9', '\x00ca', '\x00cb', '\x00cc', '\x00cd', '\x00ce', '\x00cf',
            '\x00d0', '\x00d1', '\x00d2', '\x00d3', '\x00d4', '\x00d5', '\x00d6', '\x00d7', '\x00d8', '\x00d9', '\x00da', '\x00db', '\x00dc', '\x00dd', '\x00de', '\x00df',
            '\x00e0', '\x00e1', '\x00e2', '\x00e3', '\x00e4', '\x00e5', '\x00e6', '\x00e7', '\x00e8', '\x00e9', '\x00ea', '\x00eb', '\x00ec', '\x00ed', '\x00ee', '\x00ef',
            '\x00f0', '\x00f1', '\x00f2', '\x00f3', '\x00f4', '\x00f5', '\x00f6', '\x00f7', '\x00f8', '\x00f9', '\x00fa', '\x00fb', '\x00fc', '\x00fd', '\x00fe', '\x00ff'
        };
    }
}