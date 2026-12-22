using System;
using System.Collections.Generic;

namespace YATE.Core.Emulation.Expansions;

/// <summary>
/// Optional expansion capability for exposing live runtime configuration to the host.
/// <para>
/// The host renders <see cref="GetMenuItems"/> as a per-card group under the Config menu, so the
/// user can change the running card's behaviour immediately (no cold restart). Any values the card
/// returns from <see cref="GetPersistentSettings"/> are written back into the expansion's stored
/// configuration <c>Properties</c> — remembered across restarts without appearing on the Setup
/// screen. The card raises <see cref="ConfigurationChanged"/> whenever the menu state or the
/// persistent values change so the host can refresh the menu and re-persist.
/// </para>
/// Expansions implement this interface only when they need live, menu-driven configuration.
/// </summary>
public interface IPortableTvcConfigurableExpansion
{
    /// <summary>
    /// The menu tree the host appends under Config -&gt; (card name). Return an empty list for no menu.
    /// The items are re-read after every <see cref="ConfigurationChanged"/>, so checked/enabled state
    /// can change over time.
    /// </summary>
    IReadOnlyList<PortableTvcExpansionMenuItem> GetMenuItems();

    /// <summary>
    /// Key/value pairs the host merges into this expansion's persisted configuration
    /// <c>Properties</c>. Return an empty dictionary when nothing needs to be remembered.
    /// </summary>
    IReadOnlyDictionary<string, string> GetPersistentSettings();

    /// <summary>
    /// Raised by the card when its menu state and/or persistent settings have changed. May be raised
    /// on the emulation thread; the host marshals handling onto the UI thread.
    /// </summary>
    event EventHandler? ConfigurationChanged;
}

/// <summary>
/// One item in an expansion's Config menu. A leaf carries an <see cref="Invoke"/> action; a submenu
/// carries child <see cref="Items"/>. <see cref="IsChecked"/> renders as a radio/checkbox marker.
/// </summary>
public sealed class PortableTvcExpansionMenuItem
{
    /// <summary>Menu caption.</summary>
    public required string Text { get; init; }

    /// <summary>When true the host shows a checked/selected marker (e.g. the active USB mode).</summary>
    public bool IsChecked { get; init; }

    /// <summary>When false the item is shown greyed out and cannot be invoked.</summary>
    public bool IsEnabled { get; init; } = true;

    /// <summary>Action invoked when the user selects this leaf item. Null for submenu parents.</summary>
    public Action? Invoke { get; init; }

    /// <summary>For an item that needs a file or a folder: the host asks the user for it first.</summary>
    public Action<string>? InvokeWithPath { get; init; }

    /// <summary>The host asks where to save a new file, of the first of <see cref="FilePatterns"/>, instead.</summary>
    public bool SavesFile { get; init; }

    /// <summary>The files to choose from, for example "*.dsk", or null for a folder.</summary>
    public IReadOnlyList<string>? FilePatterns { get; init; }

    /// <summary>Child items for a submenu. Null or empty for a leaf command.</summary>
    public IReadOnlyList<PortableTvcExpansionMenuItem>? Items { get; init; }
}
