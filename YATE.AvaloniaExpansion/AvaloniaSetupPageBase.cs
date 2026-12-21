using Avalonia.Controls;

namespace YATE.AvaloniaExpansion;

public class AvaloniaSetupPageBase : UserControl, IAvaloniaSetupPage
{
    public virtual void OnSetupPageActivating(AvaloniaSetupPageContext context)
    {
    }

    public virtual void OnSetupPageDeactivating(AvaloniaSetupPageContext context)
    {
    }
}
