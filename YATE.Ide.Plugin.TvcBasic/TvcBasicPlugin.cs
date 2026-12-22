using YATE.Ide.Contracts;

namespace YATE.Ide.Plugin.TvcBasic;

/// <summary>
/// The TVC BASIC compiler as an IDE plug-in: BASIC highlighting for <c>.bas</c> files and a project type whose toolchain
/// compiles BASIC 1.2 programs to machine code in-process (BASIC_COMPILER_PLAN.md).
/// </summary>
public sealed class TvcBasicPlugin : IYateToolPlugin
{
    /// <summary>Setting: keep the line in run for error messages and STOP ("true" or "false").</summary>
    public const string TrackLinesSetting = "tvcbasic.trackLines";

    /// <summary>Setting: test CTRL+ESC at each line ("true" or "false").</summary>
    public const string StopKeySetting = "tvcbasic.stopKey";

    public TvcBasicPlugin()
    {
        Languages = [new TvcBasicLanguage()];
        ProjectTypes = [new TvcBasicProjectType(new TvcBasicToolchain())];
    }

    public string Id => "tvcbasic";

    public string DisplayName => "TVC BASIC compiler";

    public string Version => typeof(TvcBasicPlugin).Assembly.GetName().Version?.ToString() ?? "1.0.0.0";

    public PluginCategory Categories => PluginCategory.Compiler | PluginCategory.Language;

    public IReadOnlyList<ILanguage> Languages { get; }

    public IReadOnlyList<IProjectType> ProjectTypes { get; }

    public IReadOnlyList<PluginSetting> ConfigurationSchema { get; } =
    [
        new(TrackLinesSetting, "Show the BASIC line in error messages", PluginSettingKind.Boolean, "true",
            "Errors and CTRL+ESC show the line as the interpreter does. Costs 6 bytes and a copy of the text per line."),
        new(StopKeySetting, "CTRL+ESC stops the program", PluginSettingKind.Boolean, "true",
            "Tests CTRL+ESC at the start of each line (3 bytes per line)."),
    ];
}

internal sealed class TvcBasicLanguage : ILanguage
{
    public string Id => "tvc-basic";

    public string DisplayName => "TVC BASIC";

    public IReadOnlyList<string> FileExtensions { get; } = [".bas"];

    public string GetHighlightingXshd()
    {
        using Stream? stream = typeof(TvcBasicLanguage).Assembly.GetManifestResourceStream("YATE.Ide.Plugin.TvcBasic.TVCBasic.xshd");
        if (stream is null)
        {
            return string.Empty;
        }

        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}

/// <summary>"TVC BASIC program (compiled)": a <c>main.bas</c> compiled for the TVC's CPU memory.</summary>
public sealed class TvcBasicProjectType(IToolchain toolchain) : IProjectType
{
    public const string ProjectTypeId = "tvcbasic-tvc";

    public string Id => ProjectTypeId;

    public string DisplayName => "TVC BASIC program (compiled)";

    public IToolchain Toolchain { get; } = toolchain;

    public IReadOnlyList<BuildTarget> Targets { get; } = [new BuildTarget("tvc-cpu", "TVC (CPU memory)")];

    public string PrimaryLanguageId => "tvc-basic";

    public string DefaultMainFileName => "main.bas";
}
