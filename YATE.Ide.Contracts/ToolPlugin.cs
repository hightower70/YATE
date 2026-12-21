namespace YATE.Ide.Contracts;

/// <summary>
/// The kind(s) of service a plug-in provides. Used by the plug-in manager for grouping in the
/// configuration UI and for service location (e.g. the Project Manager asks for a <see cref="Compiler"/>
/// plug-in at build time). A plug-in may combine several (sjasmplus = Compiler | Language).
/// </summary>
[Flags]
public enum PluginCategory
{
    None = 0,

    /// <summary>Contributes editor languages (syntax highlighting) only.</summary>
    Language = 1,

    /// <summary>Provides an assembler/compiler service (an <see cref="IToolchain"/> via a project type).</summary>
    Compiler = 2,

    /// <summary>Provides a debugger service.</summary>
    Debugger = 4,

    /// <summary>A general tool (menus/panes) that does not fit the other categories.</summary>
    Tool = 8,
}

/// <summary>
/// A YATE IDE tool plug-in: the counterpart to the emulator-expansion plug-ins, but expanding the
/// <em>development environment</em> rather than the emulated machine. A plug-in is discovered from a
/// DLL, and contributes editor languages, project types and a toolchain (assembler). Later revisions
/// add debug transports (e.g. the TVCDevTool socket) and configuration pages.
/// <para>
/// This is the stable plug-in ABI: it is intentionally UI-agnostic (no Avalonia/AvaloniaEdit types) so
/// both the YATE host and a future standalone dev tool can consume the same plug-ins.
/// </para>
/// </summary>
public interface IYateToolPlugin
{
    /// <summary>Stable unique id (e.g. "sjasmplus").</summary>
    string Id { get; }

    /// <summary>Human-readable name shown in the UI.</summary>
    string DisplayName { get; }

    /// <summary>Plug-in version string.</summary>
    string Version { get; }

    /// <summary>The service categories this plug-in provides (drives config-page grouping + service location).</summary>
    PluginCategory Categories => PluginCategory.Tool;

    /// <summary>
    /// Called when the plug-in is loaded and connected to the host (menus, panes, emulator, service
    /// registry). The default is a no-op for plug-ins that only contribute languages/project types.
    /// </summary>
    void Activate(IYateIdeHostServices host)
    {
    }

    /// <summary>Called when the plug-in is removed: disconnect from the UI and emulator, release resources.</summary>
    void Deactivate()
    {
    }

    /// <summary>Editor languages this plug-in contributes (syntax highlighting per file type).</summary>
    IReadOnlyList<ILanguage> Languages { get; }

    /// <summary>Project types this plug-in offers in "New Project" (each bundles a toolchain + targets).</summary>
    IReadOnlyList<IProjectType> ProjectTypes { get; }

    /// <summary>
    /// Configurable settings this plug-in exposes. The host renders a config form from these and
    /// persists the values, then merges them into <see cref="CompileRequest.Settings"/> at build time.
    /// Return an empty list for a plug-in with no configuration.
    /// </summary>
    IReadOnlyList<PluginSetting> ConfigurationSchema { get; }
}

/// <summary>
/// An editor language contribution: which file extensions it owns and the AvaloniaEdit highlighting
/// definition to use for them. The highlighting is provided as raw <c>.xshd</c> XML content so the
/// contract stays free of the editor library — the host loads it into AvaloniaEdit.
/// </summary>
public interface ILanguage
{
    /// <summary>Stable language id (e.g. "z80-sjasmplus").</summary>
    string Id { get; }

    /// <summary>Human-readable name (e.g. "Z80 assembly (sjasmplus)").</summary>
    string DisplayName { get; }

    /// <summary>File extensions this language owns, each including the dot (e.g. ".asm", ".inc").</summary>
    IReadOnlyList<string> FileExtensions { get; }

    /// <summary>The AvaloniaEdit <c>.xshd</c> highlighting definition, as raw XML.</summary>
    string GetHighlightingXshd();
}

/// <summary>
/// A project type contributed by a plug-in — the bundle behind a "New Project" entry: the toolchain
/// that builds it, the targets it can build for, and the default language/main file.
/// </summary>
public interface IProjectType
{
    /// <summary>Stable id (e.g. "sjasmplus-tvc").</summary>
    string Id { get; }

    /// <summary>Human-readable name (e.g. "TVC assembly program (sjasmplus)").</summary>
    string DisplayName { get; }

    /// <summary>The toolchain that compiles this project type.</summary>
    IToolchain Toolchain { get; }

    /// <summary>The build targets (address spaces) this project type supports.</summary>
    IReadOnlyList<BuildTarget> Targets { get; }

    /// <summary>The <see cref="ILanguage.Id"/> used for the project's source files.</summary>
    string PrimaryLanguageId { get; }

    /// <summary>Default main source file name created for a new project (e.g. "main.asm").</summary>
    string DefaultMainFileName { get; }
}

/// <summary>
/// A build target = the memory space a program is assembled for. Beyond the TVC CPU space (paged
/// 4x16K) this also lets a plug-in expose an expansion card's own memory as a target, so card firmware
/// can be developed in the same IDE. The debugger's handling of paged/expansion memory is a later
/// concern; for building it is simply the selected target.
/// </summary>
/// <param name="Id">Stable target id (e.g. "tvc-cpu", "tvc256k-card").</param>
/// <param name="DisplayName">Human-readable name (e.g. "TVC (CPU memory)").</param>
public sealed record BuildTarget(string Id, string DisplayName);
