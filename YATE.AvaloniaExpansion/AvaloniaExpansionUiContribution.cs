using Avalonia.Controls;

namespace YATE.AvaloniaExpansion;

/// <summary>
/// Describes a dockable UI contribution provided by an expansion plugin.
/// The host surfaces these contributions under Windows -> Expansions.
/// </summary>
public sealed class AvaloniaExpansionToolWindowInfo
{
    /// <summary>
    /// Plugin-local identifier. It must be unique within the plugin.
    /// </summary>
    public required string Id { get; init; }

    /// <summary>
    /// Tool window title displayed by the docking host.
    /// </summary>
    public required string Title { get; init; }

    /// <summary>
    /// Menu caption shown under Windows -> Expansions.
    /// If not specified, <see cref="Title"/> is used.
    /// </summary>
    public string? MenuText { get; init; }

    /// <summary>
    /// Whether the tool should be shown by default when first registered.
    /// </summary>
    public bool IsVisibleByDefault { get; init; }

    /// <summary>
    /// Factory that creates the pane content control.
    /// </summary>
    public required Func<Control> CreateContent { get; init; }
}
