using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Xunit;
using YATE.Automation;
using YATE.Automation.Building;
using YATE.Automation.Debugging;
using YATE.Automation.Mcp;
using YATE.Core.Emulation;
using YATE.Core.Emulation.Debugging;
using YATE.Ide.Plugin.Sjasmplus;

namespace YATE.Tests;

/// <summary>A model and a person at the same running machine: the MCP server over HTTP, with a stand-in for the window.</summary>
public sealed class LiveMcpTests : IAsyncLifetime
{
    private const string NewestWithSessions = "2025-11-25";
    private const string WithoutSessions = "2026-07-28";

    private readonly TemporaryFolder _folder = new();
    private readonly EmulatorSession _session = new();
    private readonly ToolCallLog _log = new();
    private readonly ConcurrentQueue<ToolCall> _calls = new();
    private readonly string _token = McpHttpServer.CreateToken();
    private readonly int _port = FindFreePort();
    private TestWindow _window = null!;
    private TvcTools _tools = null!;
    private McpHttpServer _server = null!;

    public async Task InitializeAsync()
    {
        _window = new TestWindow();
        _log.Changed += _calls.Enqueue;
        _tools = new TvcTools(
            new Workspace([_folder.Path]), new SjasmplusPlugin().ProjectTypes, _ => new BuildOptions(),
            new TvcMachine(_session, new ProgramDebugger(_session)), _window);
        _server = new McpHttpServer(_port, _token, _tools, _log);
        await using McpClient client = await Connect();
        await Text(client, "machine", ("action", "power_on"));
    }

    public async Task DisposeAsync()
    {
        await _server.DisposeAsync();
        _tools.Dispose();
        _session.Dispose();
        _window.Dispose();
        _folder.Dispose();
    }

    [Theory]
    [InlineData(NewestWithSessions)]
    [InlineData(WithoutSessions)]
    public async Task ACallLeavesTheMachineAsItWas(string protocol)
    {
        await using McpClient client = await Connect(protocol);
        Assert.Contains("real time", client.ServerInstructions);

        var time = Stopwatch.StartNew();
        Assert.Contains("stands still", await Text(client, "run", ("frames", 50)));
        Assert.InRange(time.ElapsedMilliseconds, 700, 4000);
        Assert.False(_session.IsRunning);

        _session.Start(); // the user
        string report = await Text(client, "type_text", ("text", "PRINT 6*7\n"));
        Assert.StartsWith("Time limit reached", report);
        Assert.Contains("runs on", report);
        Assert.True(_session.IsRunning);
        Assert.Contains(" 42", await Text(client, "screen_text"));
        Assert.Contains("runs on", await Text(client, "machine", ("action", "power_on")));

        Assert.Contains("stands still", await Text(client, "machine", ("action", "pause")));
        Assert.False(_session.IsRunning);
        Assert.Contains("runs on", await Text(client, "machine", ("action", "resume")));
        Assert.True(_session.IsRunning);
    }

    [Fact]
    public async Task DebuggingStopsTheMachine()
    {
        await using McpClient client = await Connect();
        await Text(client, "memory", ("action", "write"), ("address", "1A00"), ("data", "06 03 10 FE CD 08 1A C9 3E 07 C9")); // LD B,3; DJNZ self; CALL 1A08; RET; LD A,7; RET
        await Text(client, "breakpoints", ("action", "add"), ("address", "1A02"));
        _session.Start();
        await Text(client, "type_text", ("text", "PRINT USR(6656)"), ("frames", 1));

        string stop = await Text(client, "press_keys", ("keys", new[] { "Return" }), ("frames", 250));
        Assert.StartsWith("Stopped by breakpoint 1", stop);
        Assert.Contains("stands still", stop);

        await Text(client, "breakpoints", ("action", "clear"));
        Assert.Contains("PC=1A04", await Text(client, "run", ("until", "1A04")));
        Assert.Contains("PC=1A08", await Text(client, "step"));
        Assert.Contains("AF=07", await Text(client, "step"));
        Assert.Contains("PC=1A07", await Text(client, "step", ("kind", "out")));
        Assert.True(_window.Changes > 0);

        _session.Start();
        CallToolResult refused = await Call(client, "registers", ("set", "A=1"));
        Assert.True(refused.IsError);
        Assert.Contains("Pause it", Describe(refused));
    }

    [Fact]
    public async Task GoingBackStopsTheMachine_AndAStateGoesOn()
    {
        _session.History.IsEnabled = true; // as the window does
        await using McpClient client = await Connect();
        await Text(client, "type_text", ("text", "PRINT 6*7\n"), ("frames", 20));
        _session.Start(); // the user
        await Text(client, "state", ("action", "save"), ("path", "a.tvcstate"));
        Assert.True(_session.IsRunning);
        await Text(client, "type_text", ("text", "PRINT 11*11\n"), ("frames", 20));

        Assert.Contains("runs on", await Text(client, "state", ("action", "load"), ("path", "a.tvcstate")));
        string screen = await Text(client, "screen_text");
        Assert.Contains(" 42", screen);
        Assert.DoesNotContain("121", screen);

        string back = await Text(client, "go_back", ("to", "frames"), ("count", 500));
        Assert.Contains("stands still", back);
        Assert.Contains("Went back", back);
        Assert.DoesNotContain(" 42", await Text(client, "screen_text"));
    }

    [Fact]
    public async Task TheUsersStopEndsARun()
    {
        await using McpClient client = await Connect();
        Task<string> run = Text(client, "run", ("frames", 3000));
        await WaitFor(() => _session.IsRunning);
        Assert.True(_session.IsLiveRun);

        await _window.Do(_session.Stop);

        Assert.StartsWith("Interrupted", await run.WaitAsync(TimeSpan.FromSeconds(3)));
        Assert.False(_session.IsRunning);
        Assert.Contains("stands still", await Text(client, "run", ("frames", 1)));
    }

    [Fact]
    public async Task StoppingWhileTypingForgetsTheRest()
    {
        await using McpClient client = await Connect();
        Task<string> typing = Text(client, "type_text", ("text", new string('A', 500)));
        await WaitFor(() => _session.IsTyping);
        await Task.Delay(300);

        await _window.Do(_session.Stop);

        Assert.StartsWith("Interrupted", await typing);
        Assert.False(_session.IsTyping);
        await Text(client, "run", ("frames", 10)); // a key that was down at the stop may still appear
        string before = await Text(client, "screen_text");
        await Text(client, "run", ("frames", 60));
        Assert.Equal(before.TrimEnd().Count(c => c == 'A'), (await Text(client, "screen_text")).Count(c => c == 'A')); // no key is stuck
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PausingTheModelAlwaysWorks(bool userWasRunning)
    {
        await using McpClient client = await Connect();
        if (userWasRunning)
        {
            _session.Start();
        }

        Task<CallToolResult> run = Call(client, "run", ("frames", 3000));
        await WaitFor(() => _calls.Any(call => call.Tool == "run") && _session.IsRunning);
        await Task.Delay(100);

        await _window.Do(_log.Pause);

        CallToolResult result = await run.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.True(result.IsError);
        Assert.Contains("paused your access", Describe(result));
        Assert.Equal(userWasRunning, _session.IsRunning); // only what the model has started stops

        Assert.Contains("paused your access", Describe(await Call(client, "machine", ("action", "resume"))));
        Assert.Equal(userWasRunning, _session.IsRunning);
        Assert.Equal(ToolCallState.Refused, _calls.Last().State);

        _log.Resume();
        await Text(client, "run", ("frames", 1));
        Assert.Equal((ToolCallState.Done, "run", "frames: 1"), (_calls.Last().State, _calls.Last().Tool, _calls.Last().Arguments));
        Assert.Contains("Time limit", _calls.Last().Result);
    }

    [Theory]
    [InlineData(NewestWithSessions)]
    [InlineData(WithoutSessions)]
    public async Task CancellingACallStopsTheMachine(string protocol)
    {
        const int frames = 30000; // the longest run: it must not end by itself while the test waits
        await using McpClient client = await Connect(protocol);
        using var cancellation = new CancellationTokenSource();
        ulong start = _session.Core.Diagnostics.TotalFrames;
        Task run = client.CallToolAsync("run", new Dictionary<string, object?> { ["frames"] = frames }, cancellationToken: cancellation.Token).AsTask();
        await WaitFor(() => _session.IsRunning, seconds: 30);

        await cancellation.CancelAsync();

        // The client only closes the connection; the server notices when a keep-alive cannot be written, which takes
        // two of them (4 s) on a quiet machine. With the whole test suite running, the thread pool can be so busy that
        // this takes many times longer, so there is time; that the run was given up shows in the frames it ran.
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
        await WaitFor(() => !_session.IsRunning, seconds: 60);
        Assert.True(_session.Core.Diagnostics.TotalFrames - start < frames / 2, "The run was not given up.");
    }

    [Fact]
    public async Task AFileWithTheUsersChangesIsNotReplaced()
    {
        await using McpClient client = await Connect();
        _window.ChangedFile = "mine.asm";

        Assert.Contains("unsaved", Describe(await Call(client, "build", ("path", "mine.asm"), ("source", " NOP\n"))));
        Assert.False(File.Exists(Path.Combine(_folder.Path, "mine.asm")));
    }

    [Fact]
    public async Task AJoystickIsGivenBack()
    {
        await using McpClient client = await Connect();
        await Text(client, "joystick", ("directions", new[] { "up" }), ("frames", 1));
        Assert.Equal(0, _window.RestoredJoysticks);
        await Text(client, "joystick", ("directions", Array.Empty<string>()), ("frames", 1));
        Assert.Equal(1, _window.RestoredJoysticks);
    }

    [Theory]
    [InlineData("/mcp", "wrong", null, HttpStatusCode.Unauthorized)]
    [InlineData("/mcp", null, null, HttpStatusCode.Unauthorized)]
    [InlineData("/", "", null, HttpStatusCode.NotFound)]
    [InlineData("/mcp", "", "https://example.com", HttpStatusCode.Forbidden)]
    [InlineData("/mcp", "", "null", HttpStatusCode.Forbidden)]
    [InlineData("/mcp", "", "http://localhost:6274", HttpStatusCode.BadRequest)] // allowed, but the body is no message
    public async Task StrangersAreRefused(string path, string? token, string? origin, HttpStatusCode expected)
    {
        using var http = new HttpClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, $"http://127.0.0.1:{_port}{path}") { Content = new StringContent("hello", Encoding.UTF8, "application/json") };
        if (token is not null)
        {
            request.Headers.Add("Authorization", $"Bearer {(token.Length == 0 ? _token : token)}");
        }

        if (origin is not null)
        {
            request.Headers.Add("Origin", origin);
        }

        Assert.Equal(expected, (await http.SendAsync(request)).StatusCode);
    }

    [Fact]
    public void AUsedPortIsReported()
    {
        var error = Assert.Throws<InvalidOperationException>(() => new McpHttpServer(_port, _token, _tools, _log));
        Assert.Contains(_port.ToString(), error.Message);
    }

    [Fact]
    public async Task StoppingTheServerEndsItsCalls()
    {
        await using McpClient client = await Connect();
        Task<CallToolResult> run = Call(client, "run", ("frames", 3000));
        await WaitFor(() => _session.IsRunning);

        await _server.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(3));

        await WaitFor(() => !_session.IsRunning);
        await Assert.ThrowsAnyAsync<Exception>(() => run.WaitAsync(TimeSpan.FromSeconds(20)));
    }

    private Task<McpClient> Connect(string protocol = NewestWithSessions) => McpClient.CreateAsync(
        new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = new Uri(_server.Url),
            TransportMode = HttpTransportMode.StreamableHttp,
            AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = $"Bearer {_token}" },
        }),
        new McpClientOptions { ProtocolVersion = protocol });

    private static async Task<CallToolResult> Call(McpClient client, string tool, params (string Name, object Value)[] arguments) =>
        await client.CallToolAsync(tool, arguments.ToDictionary(argument => argument.Name, argument => (object?)argument.Value));

    private static async Task<string> Text(McpClient client, string tool, params (string Name, object Value)[] arguments)
    {
        CallToolResult result = await Call(client, tool, arguments);
        Assert.False(result.IsError ?? false, Describe(result));

        return Describe(result);
    }

    private static string Describe(CallToolResult result) => string.Join('\n', result.Content.OfType<TextContentBlock>().Select(block => block.Text));

    private static async Task WaitFor(Func<bool> condition, int seconds = 5)
    {
        var time = Stopwatch.StartNew();
        while (!condition())
        {
            Assert.True(time.Elapsed.TotalSeconds < seconds, "It did not happen in time.");
            await Task.Delay(10);
        }
    }

    private static int FindFreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();

        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    /// <summary>One thread that does everything in turn, as the user interface does.</summary>
    private sealed class TestWindow : SynchronizationContext, IMachineHost, IDisposable
    {
        private readonly BlockingCollection<(SendOrPostCallback Callback, object? State)> _queue = new();
        private readonly Thread _thread;

        public TestWindow()
        {
            _thread = new Thread(() =>
            {
                SetSynchronizationContext(this);
                foreach ((SendOrPostCallback callback, object? state) in _queue.GetConsumingEnumerable())
                {
                    callback(state);
                }
            }) { IsBackground = true };
            _thread.Start();
        }

        public string Description => "test window";
        public string? ChangedFile { get; set; }
        public int Changes { get; private set; }
        public int RestoredJoysticks { get; private set; }

        public override void Post(SendOrPostCallback callback, object? state)
        {
            if (!_queue.IsAddingCompleted)
            {
                _queue.Add((callback, state));
            }
        }

        public Task Do(Action action) => InvokeAsync(() =>
        {
            action();
            return Task.FromResult(true);
        });

        public Task<T> InvokeAsync<T>(Func<Task<T>> action)
        {
            var result = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            Post(async _ =>
            {
                try
                {
                    result.SetResult(await action());
                }
                catch (Exception ex)
                {
                    result.SetException(ex);
                }
            }, null);

            return result.Task;
        }

        public void OnMachineChanged(bool hasMoved)
        {
            Assert.Same(_thread, Thread.CurrentThread);
            Changes++;
        }

        public void CheckCanWrite(string file)
        {
            if (Path.GetFileName(file) == ChangedFile)
            {
                throw new InvalidOperationException($"The user has unsaved changes in {ChangedFile}.");
            }
        }

        public void OnFileWritten(string file)
        {
        }

        public void RestoreJoysticks() => RestoredJoysticks++;

        public void Dispose() => _queue.CompleteAdding();
    }
}
