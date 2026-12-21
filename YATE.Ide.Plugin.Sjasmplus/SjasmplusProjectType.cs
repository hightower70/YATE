using YATE.Ide.Contracts;

namespace YATE.Ide.Plugin.Sjasmplus;

/// <summary>A "TVC assembly (sjasmplus)" project type, with the CPU and card-memory build targets.</summary>
internal sealed class SjasmplusProjectType : IProjectType
{
    public SjasmplusProjectType(IToolchain toolchain) => Toolchain = toolchain;

    public const string CpuTargetId = "tvc-cpu";

    public string Id => "sjasmplus-tvc";

    public string DisplayName => "TVC assembly program (sjasmplus)";

    public IToolchain Toolchain { get; }

    public IReadOnlyList<BuildTarget> Targets { get; } = new[]
    {
        new BuildTarget(CpuTargetId, "TVC (CPU memory)"),
        new BuildTarget("tvc256k-card", "TVC256k++ card RAM"),
    };

    public string PrimaryLanguageId => "z80-sjasmplus";

    public string DefaultMainFileName => "main.asm";
}
