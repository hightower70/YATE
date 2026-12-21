using YATE.Automation.Remote;

namespace YATE.AvaloniaHost.RemoteDebugging;

/// <param name="IsEnabled">Listen for this debugger. Off unless the user switches it on.</param>
internal sealed record RemoteServerSettings(RemoteProtocol Protocol, bool IsEnabled, int Port)
{
    public static RemoteServerSettings Default(RemoteProtocol protocol) => new(protocol, false, RemoteDebugServer.DefaultPort(protocol));
}
