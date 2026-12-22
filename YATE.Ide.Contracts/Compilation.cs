namespace YATE.Ide.Contracts;

/// <summary>
/// A toolchain (assembler/compiler) that turns project source into a loadable image plus diagnostics
/// and — when available — symbolic debug information. A toolchain may embed an assembler in-process or
/// shell out to an external tool (e.g. sjasmplus); callers do not care which.
/// </summary>
public interface IToolchain
{
    /// <summary>Stable id (e.g. "sjasmplus").</summary>
    string Id { get; }

    /// <summary>Human-readable name.</summary>
    string DisplayName { get; }

    /// <summary>Builds the project. Runs off the UI thread (may spawn an external process).</summary>
    Task<CompileResult> CompileAsync(CompileRequest request, CancellationToken cancellationToken = default);
}

/// <summary>Inputs for a build.</summary>
public sealed class CompileRequest
{
    /// <summary>Absolute path of the project root directory.</summary>
    public required string ProjectDirectory { get; init; }

    /// <summary>Absolute path of the main/entry source file.</summary>
    public required string MainFile { get; init; }

    /// <summary>The selected build target (address space).</summary>
    public required BuildTarget Target { get; init; }

    /// <summary>Additional include search directories (absolute paths).</summary>
    public IReadOnlyList<string> IncludeDirectories { get; init; } = [];

    /// <summary>Toolchain-specific settings (e.g. output format, extra flags), keyed by name.</summary>
    public IReadOnlyDictionary<string, string> Settings { get; init; } =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    /// <summary>When false, the toolchain must not let the source start programs on this computer.</summary>
    public bool AllowCommands { get; init; } = true;
}

/// <summary>Result of a build.</summary>
public sealed class CompileResult
{
    /// <summary><c>true</c> when the build produced output with no errors.</summary>
    public bool Success { get; init; }

    /// <summary>Errors, warnings and info messages (for the error window; carry file/line when known).</summary>
    public IReadOnlyList<Diagnostic> Diagnostics { get; init; } = [];

    /// <summary>The compiled image(s), each with its load address. Empty on failure.</summary>
    public IReadOnlyList<LoadSegment> Segments { get; init; } = [];

    /// <summary>Symbolic debug information, when the toolchain emitted it (else <c>null</c>).</summary>
    public IDebugInfo? DebugInfo { get; init; }
}

/// <summary>A contiguous block of assembled bytes and the address they load at (within the target space).</summary>
/// <param name="LoadAddress">Load address in the build target's address space.</param>
/// <param name="Data">The assembled bytes.</param>
/// <param name="Name">Optional segment/section name.</param>
public sealed record LoadSegment(int LoadAddress, byte[] Data, string? Name = null);

/// <summary>Severity of a build diagnostic.</summary>
public enum DiagnosticSeverity
{
    Info,
    Warning,
    Error
}

/// <summary>A single build message. <paramref name="Line"/>/<paramref name="Column"/> are 1-based; 0 = unknown.</summary>
/// <param name="Severity">Message severity.</param>
/// <param name="Message">The message text.</param>
/// <param name="File">Absolute source file path, or <c>null</c> if not tied to a file.</param>
/// <param name="Line">1-based line, or 0 if unknown.</param>
/// <param name="Column">1-based column, or 0 if unknown.</param>
public sealed record Diagnostic(
    DiagnosticSeverity Severity,
    string Message,
    string? File = null,
    int Line = 0,
    int Column = 0);

/// <summary>
/// Symbolic debug information: the "symbolic-ready" bridge between any toolchain and YATE's
/// disassembler-based debugger. Maps machine addresses to source locations and exposes the symbol
/// table. Kept deliberately small; it grows from what real listing/SLD output provides.
/// </summary>
public interface IDebugInfo
{
    /// <summary>Maps an address to its source file + 1-based line, if known.</summary>
    bool TryGetLocation(int address, out string file, out int line);

    /// <summary>Maps a source file + 1-based line to its address, if known (for setting breakpoints).</summary>
    bool TryGetAddress(string file, int line, out int address);

    /// <summary>The symbol table: name → value/address.</summary>
    IReadOnlyDictionary<string, int> Symbols { get; }

    /// <summary>True for a label, false for a constant whose value need not be an address.</summary>
    bool IsLabel(string symbol) => true;

    /// <summary>What a symbol is, for the Symbols pane, for example "BASIC number variable"; empty if nothing to say.</summary>
    string DescribeSymbol(string symbol) => string.Empty;
}
