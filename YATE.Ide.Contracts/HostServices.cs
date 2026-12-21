namespace YATE.Ide.Contracts;

/// <summary>
/// Services the IDE host offers to a tool plug-in — the counterpart to the emulator expansions'
/// <c>IExpansionHostServices</c>. A plug-in receives this to report diagnostics and (when an emulator
/// is present) upload compiled images. It stays UI-agnostic; richer editor/project access is added as
/// concrete needs appear.
/// </summary>
public interface IYateIdeHostServices
{
    /// <summary>Sink for structured build diagnostics (drives the Error window).</summary>
    IErrorSink Errors { get; }

    /// <summary>Sink for free-form build output text — pre/post-build tool output, tool command lines,
    /// assembler chatter (drives the Output window).</summary>
    IOutputSink Output { get; }

    /// <summary>
    /// Direct access to the emulator's memory for uploading a build, or <c>null</c> when the host has no
    /// emulator (e.g. a standalone dev tool that debugs a remote emulator over a socket).
    /// </summary>
    IEmulatorMemory? Emulator { get; }
}

/// <summary>Receives structured build diagnostics for display in the Error window.</summary>
public interface IErrorSink
{
    /// <summary>Replaces the current diagnostics with the given set (e.g. the latest build's).</summary>
    void Report(IReadOnlyList<Diagnostic> diagnostics);

    /// <summary>Clears all diagnostics.</summary>
    void Clear();
}

/// <summary>Receives free-form build output text for display in the Output window (append-only log).</summary>
public interface IOutputSink
{
    /// <summary>Appends a line of build output.</summary>
    void AppendLine(string text);

    /// <summary>Clears all output (e.g. at the start of a new build).</summary>
    void Clear();
}

/// <summary>
/// Minimal direct access to the emulated machine's memory for uploading a compiled program. The
/// address is interpreted in the build target's address space; how a paged/expansion target maps onto
/// physical memory is resolved by the host, not the plug-in.
/// </summary>
public interface IEmulatorMemory
{
    /// <summary>Writes bytes into the target address space at <paramref name="address"/>.</summary>
    void Write(int address, ReadOnlySpan<byte> data);

    /// <summary>Sets the CPU program counter (used to jump to a freshly uploaded program).</summary>
    void SetProgramCounter(int address);
}
