using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using YATE.AvaloniaExpansion;

namespace YATE.Expansion.SDCart;

public sealed class SDCartInformationPage : AvaloniaSetupPageBase
{
    public SDCartInformationPage()
    {
        Content = SDCartPageContent.Create(
            "SD Cart Extender",
            "Emulates the SDCart cartridge. A host folder is presented to the TVC as an SD "
            + "card: cassette style OPEN/CREATE/READ/WRITE commands are served from that folder, "
            + "and opening the special \"+\" file returns a BASIC directory listing.");
    }
}

public sealed class SDCartAboutPage : AvaloniaSetupPageBase
{
    public SDCartAboutPage()
    {
        Content = SDCartPageContent.Create(
            "About",
            "SD Cart ROM Expansion\nCopyright (c) 2020-2026 Laszlo Arvai");
    }
}

internal static class SDCartPageContent
{
    public static Control Create(string title, string body)
    {
        return new Border
        {
            Padding = new Avalonia.Thickness(18),
            Background = Brushes.Transparent,
            Child = new StackPanel
            {
                Spacing = 8,
                Children =
                {
                    new TextBlock
                    {
                        Text = title,
                        FontSize = 18,
                        FontWeight = FontWeight.SemiBold
                    },
                    new TextBlock
                    {
                        Text = body,
                        TextWrapping = TextWrapping.Wrap
                    }
                }
            }
        };
    }
}
