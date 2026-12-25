using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using YATE.AvaloniaExpansion;

namespace YATE.Expansion.HBS;

public sealed class HbsInformationPage : AvaloniaSetupPageBase
{
    public HbsInformationPage()
    {
        Content = HbsPageContent.Create(
            "Serial Interface Card",
            "An RS232 serial interface with an 8251A. BASIC uses it as #6, for example LIST #6, SAVE #6 and LOAD #6.\n\n" +
            "The cable can go to YATE itself, which sends text and files and shows or captures what the TVC sends, to another YATE or program over TCP, or to a serial port of this computer. Windows > Expansions > HBS shows the line.\n\n" +
            "In mouse port mode a Microsoft or Logitech mouse is at the card instead, moved by the mouse over the TVC's picture.");
    }
}

public sealed class HbsAboutPage : AvaloniaSetupPageBase
{
    public HbsAboutPage()
    {
        Content = HbsPageContent.Create(
            "About",
            "HBS Serial Interface Card\nCopyright (c) 2018-2026 Laszlo Arvai");
    }
}

internal static class HbsPageContent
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
