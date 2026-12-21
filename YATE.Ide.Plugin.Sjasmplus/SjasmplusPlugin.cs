using YATE.Ide.Contracts;

namespace YATE.Ide.Plugin.Sjasmplus;

/// <summary>
/// The sjasmplus IDE tool plug-in: contributes the Z80/sjasmplus editor language and a TVC assembly
/// project type backed by the external sjasmplus assembler. Discovered by the host from the Plugins
/// folder, exactly like the emulator-expansion plug-ins.
/// </summary>
public sealed class SjasmplusPlugin : IYateToolPlugin
{
    private readonly SjasmplusToolchain _toolchain = new();

    public SjasmplusPlugin()
    {
        Languages = new ILanguage[] { new Z80Language() };
        ProjectTypes = new IProjectType[] { new SjasmplusProjectType(_toolchain) };
    }

    /// <summary>Key of the setting with the path of the assembler.</summary>
    public const string ExecutablePathSetting = SjasmplusToolchain.ExecutablePathSetting;

    public string Id => "sjasmplus";

    public string DisplayName => "sjasmplus toolchain";

    public string Version => typeof(SjasmplusPlugin).Assembly.GetName().Version?.ToString() ?? "1.0.0.0";

    public IReadOnlyList<ILanguage> Languages { get; }

    public IReadOnlyList<IProjectType> ProjectTypes { get; }

    public IReadOnlyList<PluginSetting> ConfigurationSchema { get; } = new[]
    {
        new PluginSetting(
            SjasmplusToolchain.ExecutablePathSetting,
            "sjasmplus executable",
            PluginSettingKind.FilePath,
            "sjasmplus",
            "Path to sjasmplus.exe, or just 'sjasmplus' if it is on the system PATH."),
        new PluginSetting(
            SjasmplusToolchain.ExtraArgumentsSetting,
            "Default extra arguments",
            PluginSettingKind.Text,
            string.Empty,
            "Extra command-line arguments appended to every build."),
    };
}
