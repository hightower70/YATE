namespace YATE.AvaloniaExpansion;

public interface IAvaloniaSetupPageProvider
{
    IEnumerable<AvaloniaSetupModuleInfo> GetSetupModules();
}
