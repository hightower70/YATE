using System;
using System.IO;

namespace YATE.AvaloniaHost.LanguageModel;

/// <param name="IsEnabled">Listen for language models. Off unless the user switches it on.</param>
/// <param name="Token">What a client must know to be let in; empty if there is none yet.</param>
/// <param name="Folder">The only folder whose files a model can use.</param>
/// <param name="AllowCommands">A project that a model builds may run its own commands.</param>
internal sealed record LanguageModelSettings(bool IsEnabled, int Port, string Token, string Folder, bool AllowCommands)
{
    public const int DefaultPort = 8765;

    public static LanguageModelSettings Default { get; } = new(
        false,
        DefaultPort,
        string.Empty,
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "YATE"),
        false);
}
