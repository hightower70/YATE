using YATE.Core.Emulation;
using YATE.Core.Emulation.Debugging;
using YATE.Emulator.Z80CPU;

namespace YATE.Automation.Remote;

/// <summary>
/// The machine as the remote debuggers share it: the text monitor, the GDB stub and the DeZog server. A command first
/// holds the machine, as in VICE's monitor, and runs on the thread of the user's commands, so it cannot come between them.
/// </summary>
public sealed class RemoteMachine : IDisposable
{
    private readonly IMachineHost? _host;
    private readonly SemaphoreSlim _lock = new(1);
    private int _stopCount;
    private DebugStop? _lastStop;

    /// <param name="host">The window whose machine this is, or null for a machine without a window.</param>
    public RemoteMachine(TvcMachine machine, IMachineHost? host)
    {
        Machine = machine;
        _host = host;
        Session.DebugStopped += OnDebugStopped;
    }

    public TvcMachine Machine { get; }
    public EmulatorSession Session => Machine.Session;
    public PortableTvcCore Core => Machine.Core;
    public TvcDebugger Debugger => Machine.Debugger;
    public Z80Registers Registers => Core.Cpu.Registers;
    public bool IsRunning => Session.IsRunning;

    /// <summary>Counts the stops of the debugger: breakpoints, steps, run-to targets.</summary>
    public int StopCount => Volatile.Read(ref _stopCount);

    /// <summary>The last stop of the debugger, see <see cref="StopCount"/>.</summary>
    public DebugStop? LastStop => Volatile.Read(ref _lastStop);

    /// <summary>A program that does not quit by itself, such as <c>yate debug</c>, ends when this is called.</summary>
    public event Action<int>? QuitRequested;

    public void Dispose() => Session.DebugStopped -= OnDebugStopped;

    /// <summary>
    /// Holds the machine if <paramref name="hold"/> is true, then calls <paramref name="action"/> holding
    /// <see cref="EmulatorSession.SyncRoot"/>, one command at a time. The action must not stop the session, which would
    /// wait for that lock.
    /// </summary>
    /// <exception cref="InvalidOperationException">The window does not allow it now, for example while its setup is open.</exception>
    public async Task<T> RunAsync<T>(Func<T> action, bool hold = true)
    {
        await _lock.WaitAsync().ConfigureAwait(false);
        try
        {
            return _host is null ? Run(action, hold) : await _host.InvokeAsync(() => Task.FromResult(Run(action, hold))).ConfigureAwait(false);
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>Lets the machine run on in real time. Call it from <see cref="RunAsync{T}"/>.</summary>
    public void Resume()
    {
        if (!Session.IsRunning)
        {
            Session.Start();
        }
    }

    /// <summary>Makes a step; the result is null if the machine goes on in real time until the step is done.</summary>
    /// <param name="getLine">With the program's source lines, the step goes on until the line changes.</param>
    public DebugStop? StartStep(StepKind kind, Func<ushort, object?>? getLine = null) => Session.StartStep(kind, getLine);

    public void Quit(int exitCode) => QuitRequested?.Invoke(exitCode);

    /// <exception cref="InvalidOperationException">The user has changes in this file in the window that would be lost.</exception>
    public void CheckCanWrite(string file) => _host?.CheckCanWrite(file);

    public void OnFileWritten(string file) => _host?.OnFileWritten(file);

    /// <summary>The window learns that a remote debugger has changed something.</summary>
    public void OnChanged(bool hasMoved) => _host?.OnMachineChanged(hasMoved);

    private T Run<T>(Func<T> action, bool hold)
    {
        bool wasRunning = Session.IsRunning;
        if (hold && wasRunning)
        {
            Session.Stop(); // the current instruction is completed
        }

        T result;
        lock (Session.SyncRoot)
        {
            result = action();
        }

        if (wasRunning != Session.IsRunning)
        {
            _host?.OnMachineChanged(hasMoved: true);
        }

        return result;
    }

    private void OnDebugStopped(DebugStop stop)
    {
        Volatile.Write(ref _lastStop, stop);
        Interlocked.Increment(ref _stopCount);
    }
}
