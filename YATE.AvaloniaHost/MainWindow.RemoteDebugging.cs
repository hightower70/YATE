using System;
using System.Threading.Tasks;
using YATE.Automation;
using YATE.AvaloniaHost.RemoteDebugging;

namespace YATE.AvaloniaHost;

/// <summary>The part of the main window that shares its machine with debuggers outside the emulator.</summary>
public partial class MainWindow
{
    private readonly RemoteDebugPaneViewModel _remoteDebug;

    /// <summary>Like the language model's access, but the window says who has stopped the machine.</summary>
    private sealed class RemoteDebugHost(MainWindow window) : IMachineHost
    {
        private IMachineHost Window => window;

        public string Description => Window.Description;
        public Task<T> InvokeAsync<T>(Func<Task<T>> action) => Window.InvokeAsync(action);
        public void OnMachineChanged(bool hasMoved) => window.OnMachineChanged(hasMoved, "Used by a remote debugger");
        public void CheckCanWrite(string file) => Window.CheckCanWrite(file);
        public void OnFileWritten(string file) => Window.OnFileWritten(file);
        public void RestoreJoysticks() => Window.RestoreJoysticks();
    }
}
