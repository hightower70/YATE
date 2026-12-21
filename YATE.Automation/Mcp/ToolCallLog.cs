using System.Diagnostics;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;

namespace YATE.Automation.Mcp;

public enum ToolCallState
{
    Running,
    Done,

    /// <summary>The tool reported a mistake.</summary>
    Failed,

    /// <summary>The user's pause ended it, or did not let it begin.</summary>
    Refused
}

/// <summary>A call of a language model, for the user to see.</summary>
/// <param name="Client">The name of the program the model runs in.</param>
/// <param name="Result">The text of the answer; empty while it runs.</param>
public sealed record ToolCall(
    long Id, DateTime Time, string Client, string Tool, string Arguments, ToolCallState State, string Result, TimeSpan Duration);

/// <summary>Every tool call passes here, so that a person can watch the calls and stop them at any moment.</summary>
public sealed class ToolCallLog
{
    private const int MaxArgumentLength = 2000;
    private const int MaxResultLength = 4000;
    private const string PausedMessage =
        "The user has paused your access to the emulator. Do not try again by yourself: tell the user, and go on when they say so.";

    private readonly object _lock = new();
    private CancellationTokenSource _pause = new();
    private long _lastId;

    /// <summary>A call has begun or ended; it has the same id both times. Raised on any thread.</summary>
    public event Action<ToolCall>? Changed;

    public bool IsPaused => _pause.IsCancellationRequested;

    /// <summary>Ends the calls that are running and refuses new ones.</summary>
    public void Pause() => _pause.Cancel();

    public void Resume()
    {
        lock (_lock)
        {
            if (IsPaused)
            {
                _pause = new CancellationTokenSource();
            }
        }
    }

    internal async ValueTask<CallToolResult> RunAsync(
        string client, string tool, string arguments, Func<CancellationToken, ValueTask<CallToolResult>> run, CancellationToken cancellationToken)
    {
        CancellationToken pause = _pause.Token;
        var call = new ToolCall(
            Interlocked.Increment(ref _lastId), DateTime.Now, client, tool, Shorten(arguments, MaxArgumentLength), ToolCallState.Running, string.Empty, TimeSpan.Zero);
        long start = Stopwatch.GetTimestamp();
        Changed?.Invoke(call);

        void Finish(ToolCallState state, string text) =>
            Changed?.Invoke(call with { State = state, Result = Shorten(text, MaxResultLength), Duration = Stopwatch.GetElapsedTime(start) });

        CallToolResult Refuse()
        {
            Finish(ToolCallState.Refused, "Paused by the user.");

            return new CallToolResult { IsError = true, Content = [new TextContentBlock { Text = PausedMessage }] };
        }

        if (pause.IsCancellationRequested)
        {
            return Refuse();
        }

        using var either = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, pause);
        try
        {
            CallToolResult result = await run(either.Token);
            if (pause.IsCancellationRequested)
            {
                return Refuse();
            }

            Finish(result.IsError == true ? ToolCallState.Failed : ToolCallState.Done, DescribeContent(result));

            return result;
        }
        catch (OperationCanceledException) when (pause.IsCancellationRequested)
        {
            return Refuse();
        }
        catch (Exception ex)
        {
            Finish(ToolCallState.Failed, ex is OperationCanceledException ? "Cancelled by the client." : ex.Message);
            throw;
        }
    }

    private static string DescribeContent(CallToolResult result) => string.Join('\n', result.Content.Select(content => content switch
    {
        TextContentBlock text => text.Text,
        ImageContentBlock => "[picture]",
        AudioContentBlock => "[sound]",
        _ => $"[{content.Type}]"
    }));

    private static string Shorten(string text, int length) => text.Length <= length ? text : text[..length] + " …";
}
