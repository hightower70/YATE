using YATE.AvaloniaExpansion;

namespace YATE.AvaloniaHost.Setup.Pages;

public partial class PlaceholderSetupPage : AvaloniaSetupPageBase
{
    public PlaceholderSetupPage()
    {
        InitializeComponent();
    }

    public string Title
    {
        get => TitleText.Text ?? string.Empty;
        set => TitleText.Text = value;
    }

    public string Body
    {
        get => BodyText.Text ?? string.Empty;
        set => BodyText.Text = value;
    }
}
