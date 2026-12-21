namespace YATE.Ide.Contracts;

/// <summary>How a plug-in setting is edited, so the host can render an appropriate control.</summary>
public enum PluginSettingKind
{
    Text,
    FilePath,
    Directory,
    Boolean,
    Number,
}

/// <summary>
/// One configurable, persisted plug-in setting. The plug-in declares these (UI-agnostic); the host
/// renders a form and stores the values, then passes them back to the toolchain at build time (via
/// <see cref="CompileRequest.Settings"/>). Keeps the ABI free of any UI framework.
/// </summary>
/// <param name="Key">Stable settings key (e.g. "sjasmplus.path").</param>
/// <param name="DisplayName">Label shown in the config form.</param>
/// <param name="Kind">Editor kind (text, file path, …).</param>
/// <param name="DefaultValue">Value used when unset.</param>
/// <param name="Description">Optional help text.</param>
public sealed record PluginSetting(
    string Key,
    string DisplayName,
    PluginSettingKind Kind = PluginSettingKind.Text,
    string DefaultValue = "",
    string? Description = null);
