namespace YATE.Automation.Remote;

/// <summary>One client of a remote debugger. The listener calls one method at a time.</summary>
public abstract class RemoteConnection
{
    /// <summary>The connection is to be closed after the last answer is sent.</summary>
    public bool IsClosing { get; protected set; }

    /// <summary>Called when the client has connected; returns what to send first.</summary>
    public virtual Task<IReadOnlyList<byte[]>> OpenAsync() => Task.FromResult<IReadOnlyList<byte[]>>([]);

    /// <summary>Data from the client; returns the answers, each to be sent on its own.</summary>
    public abstract Task<IReadOnlyList<byte[]>> ReceiveAsync(ReadOnlyMemory<byte> data);

    /// <summary>Called often; returns a stop report once a machine that the client let run has stopped.</summary>
    public abstract Task<IReadOnlyList<byte[]>> PollAsync();

    /// <summary>The client is gone, or the server ends.</summary>
    public abstract Task CloseAsync();
}
