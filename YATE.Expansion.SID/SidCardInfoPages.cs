using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using YATE.AvaloniaExpansion;

namespace YATE.Expansion.SID;

public sealed class SidCardInformationPage : AvaloniaSetupPageBase
{
    public SidCardInformationPage()
    {
        Content = SidCardPageContent.Create("SID Sound Card", """
            The sound chip of the Commodore 64 (MOS 6581) at the ports E0h-F8h, one for each register. Reading FBh and FCh gives the wave and the volume of the third voice.

            It needs no slot and no ROM.
            """);
    }
}

public sealed class SidCardAboutPage : AvaloniaSetupPageBase
{
    public SidCardAboutPage()
    {
        Content = SidCardPageContent.Create("About", "SID Sound Card\nCopyright (c) 2026 Laszlo Arvai\n\nThe ports come from FreeTVC (GPL-3).");
    }
}

internal static class SidCardPageContent
{
    public static Control Create(string title, string body) => new Border
    {
        Padding = new Thickness(18),
        Child = new StackPanel
        {
            Spacing = 8,
            Children =
            {
                new TextBlock { Text = title, FontSize = 18, FontWeight = FontWeight.SemiBold },
                new TextBlock { Text = body, TextWrapping = TextWrapping.Wrap }
            }
        }
    };
}
