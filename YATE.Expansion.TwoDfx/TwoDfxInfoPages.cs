using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using YATE.AvaloniaExpansion;

namespace YATE.Expansion.TwoDfx;

public sealed class TwoDfxInformationPage : AvaloniaSetupPageBase
{
    public TwoDfxInformationPage()
    {
        Content = TwoDfxPageContent.Create("2dfx Graphics Card", """
            Károly Vaczkó's graphics card with 8 MB of memory: 64 sprites, two lists of drawing commands, texts, bitmaps, tile maps and 3D meshes. Its picture covers that of the TVC, but not the border.

            Ports: F8h for commands and the status, F9h for data. The card can interrupt the program at up to four lines of the screen.

            Commands C0h to DFh, the built-in demos of the real card, do nothing here, and the firmware information page (8Eh) only shows the logo. The 2dfx takes the ports F8h and F9h from the SID card, so programs cannot set the volume of the SID while both are in use.
            """);
    }
}

public sealed class TwoDfxAboutPage : AvaloniaSetupPageBase
{
    public TwoDfxAboutPage()
    {
        Content = TwoDfxPageContent.Create("About", """
            The emulation is a C# version of Károly Vaczkó's own portable 2dfx emulator 1.1.0, © 2026, MIT licence. The logo comes from there too.
            """);
    }
}

internal static class TwoDfxPageContent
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
