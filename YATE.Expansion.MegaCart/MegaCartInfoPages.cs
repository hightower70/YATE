using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using YATE.AvaloniaExpansion;

namespace YATE.Expansion.MegaCart;

public sealed class MegaCartInformationPage : AvaloniaSetupPageBase
{
    public MegaCartInformationPage()
    {
        Content = MegaCartPageContent.Create(
            "MegaCart 1Mb Cart",
            "Adds a 1 MB banked ROM cartridge. The active 16 KB page is selected through writes to the cartridge page register area.");
    }
}

public sealed class MegaCartAboutPage : AvaloniaSetupPageBase
{
    public MegaCartAboutPage()
    {
        Content = MegaCartPageContent.Create(
            "About",
            "MegaCart 1Mb Cart\nCopyright (c) 2013-2026 Laszlo Arvai");
    }
}

internal static class MegaCartPageContent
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
