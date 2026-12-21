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
            "HBS provides an RS232 serial interface built around Intel 8251 UART logic, and can also act as a mouse-port adapter over the same UART path.\n\n" +
            "Current Avalonia status:\n" +
            "- Card plugin registered\n" +
            "- Slot-based card routing connected\n" +
            "- I8251 source migrated to YATE.Core\n" +
            "- Configuration exposes serial-port and mouse-port modes\n" +
            "- Full transport backend will be completed later.");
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
