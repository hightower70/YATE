using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using YATE.AvaloniaExpansion;

namespace YATE.Expansion.HBE;

public sealed class HbeInformationPage : AvaloniaSetupPageBase
{
    public HbeInformationPage()
    {
        Content = HbePageContent.Create(
            "EPROM Programmer Card",
            "Ports the HBE EPROM programmer card runtime with two 8255 PPI devices.");
    }
}

public sealed class HbeAboutPage : AvaloniaSetupPageBase
{
    public HbeAboutPage()
    {
        Content = HbePageContent.Create(
            "About",
            "EPROM Programmer Card (HBE)\nCopyright (c) 2013-2026 Laszlo Arvai");
    }
}

internal static class HbePageContent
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
