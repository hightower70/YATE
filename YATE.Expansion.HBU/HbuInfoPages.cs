using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using YATE.AvaloniaExpansion;

namespace YATE.Expansion.HBU;

public sealed class HbuInformationPage : AvaloniaSetupPageBase
{
    public HbuInformationPage()
    {
        Content = HbuPageContent.Create(
            "Parallel Interface Card",
            "Videoton's general purpose parallel interface: 8 output and 8 input lines with handshake on an 8255A, 8 more input lines, and the ready signals of two devices.\n\n" +
            "With X = the slot's number + 1:\n" +
            "OUT X0h - port A\n" +
            "IN X1h - port B\n" +
            "IN X2h - port C, the handshake\n" +
            "OUT X3h - command: 8Ah sets the mode the card is wired for\n" +
            "IN X4h - the 8 bit input port\n" +
            "IN X8h - bit 0 output device, bit 1 input device; 0 is ready\n\n" +
            "Nothing can be plugged in. Windows > Expansions > HBU shows the pins of the connector.");
    }
}

public sealed class HbuAboutPage : AvaloniaSetupPageBase
{
    public HbuAboutPage()
    {
        Content = HbuPageContent.Create(
            "About",
            "Parallel Interface Card (HBU)\nCopyright (c) 2026 Laszlo Arvai");
    }
}

internal static class HbuPageContent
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
