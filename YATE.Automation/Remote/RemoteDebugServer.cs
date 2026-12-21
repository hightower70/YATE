using System.Net;
using System.Net.Sockets;

namespace YATE.Automation.Remote;

public enum RemoteProtocol
{
    /// <summary>VICE's text monitor, several clients at once.</summary>
    Monitor,

    /// <summary>The GDB remote serial protocol, one client.</summary>
    Gdb,

    /// <summary>DeZog's DZRP, one client.</summary>
    Dzrp
}

/// <summary>
/// Listens for a remote debugger on the loopback address only. Clients need no password, so anything that runs on this
/// computer as the user can debug the machine and, through the monitor, read and write the user's files.
/// </summary>
public sealed class RemoteDebugServer : IAsyncDisposable
{
    private const int PollMilliseconds = 20;
    private const int BufferSize = 64 * 1024;

    private readonly TcpListener _listener;
    private readonly RemoteMachine _machine;
    private readonly CancellationTokenSource _stop = new();
    private readonly List<Task> _clients = [];
    private readonly Task _accepting;
    private int _clientCount;

    /// <param name="port">0 takes any free port, see <see cref="Port"/>.</param>
    /// <exception cref="InvalidOperationException">The port cannot be used.</exception>
    public RemoteDebugServer(RemoteProtocol protocol, int port, RemoteMachine machine)
    {
        Protocol = protocol;
        _machine = machine;
        _listener = new TcpListener(IPAddress.Loopback, port);
        try
        {
            _listener.Start();
        }
        catch (SocketException ex)
        {
            throw new InvalidOperationException($"Port {port} cannot be used for the {Name(protocol)}: {ex.Message.TrimEnd('.')}.", ex);
        }

        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _accepting = Task.Run(AcceptAsync);
    }

    public RemoteProtocol Protocol { get; }
    public int Port { get; }

    /// <summary>Connected clients; the window shows it.</summary>
    public int ClientCount => Volatile.Read(ref _clientCount);

    /// <summary>A client has connected or left. Called on a thread of the pool.</summary>
    public event Action? ClientsChanged;

    public static int DefaultPort(RemoteProtocol protocol) => protocol switch
    {
        RemoteProtocol.Monitor => MonitorConnection.DefaultPort,
        RemoteProtocol.Gdb => GdbConnection.DefaultPort,
        _ => DzrpConnection.DefaultPort
    };

    public static string Name(RemoteProtocol protocol) => protocol switch
    {
        RemoteProtocol.Monitor => "text monitor",
        RemoteProtocol.Gdb => "GDB stub",
        _ => "DeZog server"
    };

    /// <summary>Disconnects the clients, which removes their breakpoints and lets the machine run on.</summary>
    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        _listener.Stop();
        Task[] clients;
        lock (_clients)
        {
            clients = [.. _clients];
        }

        await Task.WhenAll([_accepting, .. clients]).ConfigureAwait(false);
        _stop.Dispose();
    }

    private async Task AcceptAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await _listener.AcceptTcpClientAsync(_stop.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is OperationCanceledException or SocketException or ObjectDisposedException)
            {
                return;
            }

            if (Protocol != RemoteProtocol.Monitor && ClientCount > 0)
            {
                client.Dispose(); // one debugger at a time
                continue;
            }

            Interlocked.Increment(ref _clientCount);
            lock (_clients)
            {
                _clients.RemoveAll(task => task.IsCompleted);
                _clients.Add(Task.Run(() => ServeAsync(client)));
            }
        }
    }

    private async Task ServeAsync(TcpClient client)
    {
        RemoteConnection connection = Protocol switch
        {
            RemoteProtocol.Monitor => new MonitorConnection(_machine),
            RemoteProtocol.Gdb => new GdbConnection(_machine),
            _ => new DzrpConnection(_machine)
        };
        ClientsChanged?.Invoke();
        try
        {
            using (client)
            {
                client.NoDelay = true;
                NetworkStream stream = client.GetStream();
                await SendAsync(stream, await connection.OpenAsync().ConfigureAwait(false)).ConfigureAwait(false);
                byte[] buffer = new byte[BufferSize];
                Task<int> reading = stream.ReadAsync(buffer, _stop.Token).AsTask();
                while (!connection.IsClosing)
                {
                    if (await Task.WhenAny(reading, Task.Delay(PollMilliseconds, _stop.Token)).ConfigureAwait(false) == reading)
                    {
                        int count = await reading.ConfigureAwait(false);
                        if (count == 0)
                        {
                            break;
                        }

                        await SendAsync(stream, await connection.ReceiveAsync(buffer.AsMemory(0, count)).ConfigureAwait(false)).ConfigureAwait(false);
                        reading = stream.ReadAsync(buffer, _stop.Token).AsTask();
                    }
                    else
                    {
                        await SendAsync(stream, await connection.PollAsync().ConfigureAwait(false)).ConfigureAwait(false);
                    }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or ObjectDisposedException or InvalidOperationException)
        {
            // The client has gone, the server ends, or the window has closed
        }
        finally
        {
            try
            {
                await connection.CloseAsync().ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException)
            {
                // The window has closed
            }

            Interlocked.Decrement(ref _clientCount);
            ClientsChanged?.Invoke();
        }
    }

    /// <summary>Each answer on its own: DeZog's GDB remote reads only one packet per read.</summary>
    private async Task SendAsync(NetworkStream stream, IReadOnlyList<byte[]> answers)
    {
        for (int i = 0; i < answers.Count; i++)
        {
            if (i > 0 && Protocol == RemoteProtocol.Gdb)
            {
                await Task.Delay(1, _stop.Token).ConfigureAwait(false);
            }

            await stream.WriteAsync(answers[i], _stop.Token).ConfigureAwait(false);
        }
    }
}
