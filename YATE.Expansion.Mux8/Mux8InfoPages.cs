using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using YATE.AvaloniaExpansion;

namespace YATE.Expansion.Mux8;

public sealed class Mux8InformationPage : AvaloniaSetupPageBase
{
    public Mux8InformationPage()
    {
        Content = Mux8PageContent.Create(
            "8-Line Multiplexer Card",
            "Videoton's card that joins a TVC to eight others: a serial card whose receiver listens to one of eight lines and whose transmitter goes to any of them.\n\n" +
            "With X = the slot's number + 1:\n" +
            "X0h, X1h - the 8251A, as on the serial card\n" +
            "OUT X4h - the line to receive from, 0-7\n" +
            "OUT X8h - a 1 bit keeps a line from getting what is sent; bit 0 is line 0\n\n" +
            "After power on line 0 is received, and all lines are sent to. DSR (bit 7 of X1h) is on only while every line that is sent to can take data, so turn off the unplugged ones first: with line 0 alone in slot 0, OUT 24,254.\n\n" +
            "Before you change lines, wait until bit 2 of X1h is 1: a character on its way is lost.\n\n" +
            "BASIC uses the card as #6. Windows > Expansions > Multiplexer shows the lines.");
    }
}

public sealed class Mux8AboutPage : AvaloniaSetupPageBase
{
    public Mux8AboutPage()
    {
        Content = Mux8PageContent.Create(
            "About",
            "8-Line Multiplexer Card\nCopyright (c) 2026 Laszlo Arvai");
    }
}

internal static class Mux8PageContent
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
