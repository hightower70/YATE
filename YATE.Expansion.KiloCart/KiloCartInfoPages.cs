using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using YATE.AvaloniaExpansion;

namespace YATE.Expansion.KiloCart;

public sealed class KiloCartInformationPage : AvaloniaSetupPageBase
{
    public KiloCartInformationPage()
    {
        Content = KiloCartPageContent.Create(
            "KiloCart 64k Cart",
            "Adds a 64 KB banked ROM cartridge. The active 16 KB page is selected by reading the cartridge page register addresses.");
    }
}

public sealed class KiloCartAboutPage : AvaloniaSetupPageBase
{
    public KiloCartAboutPage()
    {
        Content = KiloCartPageContent.Create(
            "About",
            "KiloCart 64k Cart\nCopyright (c) 2013-2026 Laszlo Arvai");
    }
}

internal static class KiloCartPageContent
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
