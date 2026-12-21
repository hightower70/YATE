namespace YATE.AvaloniaExpansion;

public interface IAvaloniaSetupPage
{
    void OnSetupPageActivating(AvaloniaSetupPageContext context);
    void OnSetupPageDeactivating(AvaloniaSetupPageContext context);
}
