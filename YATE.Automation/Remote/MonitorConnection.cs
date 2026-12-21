using System.Text;

namespace YATE.Automation.Remote;

/// <summary>The text monitor over a connection, line by line, as with telnet or netcat.</summary>
public sealed class MonitorConnection(RemoteMachine machine) : RemoteConnection
{
    public const int DefaultPort = 6580;

    private const int MaxLine = 4096;
    private static readonly string[] HttpMethods = ["GET ", "POST ", "PUT ", "HEAD ", "OPTIONS ", "DELETE ", "PATCH ", "CONNECT "];

    private readonly RemoteMonitor _monitor = new(machine);
    private readonly StringBuilder _line = new();
    private bool _isFirstLine = true;
    private bool _afterReturn;

    public override Task<IReadOnlyList<byte[]>> OpenAsync() =>
        Task.FromResult<IReadOnlyList<byte[]>>([Encoding.ASCII.GetBytes("YATE monitor. A command stops the machine; help lists them.\n")]);

    public override async Task<IReadOnlyList<byte[]>> ReceiveAsync(ReadOnlyMemory<byte> data)
    {
        var output = new List<byte[]>();
        foreach (char c in Encoding.Latin1.GetString(data.Span))
        {
            if (c is '\r' or '\n')
            {
                if (c == '\n' && _afterReturn)
                {
                    _afterReturn = false;
                    continue;
                }

                _afterReturn = c == '\r';
                string line = _line.ToString();
                _line.Clear();
                if (_isFirstLine && HttpMethods.Any(m => line.StartsWith(m, StringComparison.Ordinal)))
                {
                    IsClosing = true; // a web page that posts to this port, not a person
                    break;
                }

                _isFirstLine = false;
                output.Add(Encoding.Latin1.GetBytes(await ExecuteAsync(line)));
                if (_monitor.HasQuit)
                {
                    IsClosing = true;
                    break;
                }
            }
            else
            {
                _afterReturn = false;
                if (_line.Length < MaxLine)
                {
                    _line.Append(c);
                }
            }
        }

        return output;
    }

    public override async Task<IReadOnlyList<byte[]>> PollAsync() =>
        await _monitor.PollAsync() is { } text ? [Encoding.Latin1.GetBytes(text)] : [];

    public override Task CloseAsync() => Task.CompletedTask;

    private async Task<string> ExecuteAsync(string line)
    {
        try
        {
            return await _monitor.ExecuteAsync(line);
        }
        catch (InvalidOperationException ex)
        {
            return $"Error: {ex.Message}\n"; // the window does not allow it now
        }
    }
}
