using Avalonia.Controls;
using Avalonia.Media;
using YATE.AvaloniaExpansion;

namespace YATE.Expansion.TVC256k;

public sealed class Tvc256kInformationPage : AvaloniaSetupPageBase
{
    public Tvc256kInformationPage()
    {
        Content = Tvc256kPageContent.Create(
            "TVC256k++ Card",
            "Multifunction expansion card. This milestone implements the memory expansion: "
            + "256 KB fast RAM (16 pages) and 8 MB PSRAM (512 pages) banked into the U2 "
            + "($8000-$BFFF) and U3 ($C000-$FFFF) areas via the card registers. Graphics, "
            + "sprites, file system, mouse and SID sound are planned in later milestones.");
    }
}

public sealed class Tvc256kAboutPage : AvaloniaSetupPageBase
{
    public Tvc256kAboutPage()
    {
        Content = Tvc256kPageContent.Create(
            "About",
            "TVC256k++ Card\nHardware & firmware by Vass Sandor\nEmulation (c) 2026 Laszlo Arvai");
    }
}

internal static class Tvc256kPageContent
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
