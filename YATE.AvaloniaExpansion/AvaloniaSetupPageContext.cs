using Avalonia.Controls;

namespace YATE.AvaloniaExpansion;

public sealed class AvaloniaSetupPageContext
{
    public AvaloniaSetupPageContext(
        Window owner,
        Control? oldPage,
        Control? newPage,
        object? module,
        bool commitChanges,
        bool restartRequired,
        IDictionary<string, string>? moduleSettings = null,
        IExpansionHostServices? hostServices = null)
    {
        Owner = owner;
        OldPage = oldPage;
        NewPage = newPage;
        Module = module;
        CommitChanges = commitChanges;
        RestartRequired = restartRequired;
        ModuleSettings = moduleSettings ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        HostServices = hostServices;
    }

    public Window Owner { get; }
    public Control? OldPage { get; }
    public Control? NewPage { get; }
    public object? Module { get; }
    public bool CommitChanges { get; }
    public bool RestartRequired { get; set; }
    public IDictionary<string, string> ModuleSettings { get; }
    public IExpansionHostServices? HostServices { get; }
}
