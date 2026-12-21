using YATE.Ide.Contracts;

namespace YATE.AvaloniaHost.Ide;

/// <summary>
/// The concrete <see cref="IYateIdeHostServices"/> the host hands to a plug-in on activation: the Error and
/// Output sinks (the IDE windows) and, when available, direct emulator-memory access. The counterpart to the
/// emulator expansions' host-services object.
/// </summary>
public sealed class YateIdeHostServices : IYateIdeHostServices
{
    public YateIdeHostServices(IErrorSink errors, IOutputSink output, IEmulatorMemory? emulator = null)
    {
        Errors = errors;
        Output = output;
        Emulator = emulator;
    }

    public IErrorSink Errors { get; }

    public IOutputSink Output { get; }

    public IEmulatorMemory? Emulator { get; }
}
