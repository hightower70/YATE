using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using YATE.AvaloniaExpansion;

namespace YATE.Expansion.SDDual;

public sealed class SDDualInformationPage : AvaloniaSetupPageBase
{
    public SDDualInformationPage()
    {
        Content = SDDualPageContent.Create("SD Dual", """
            A cartridge with 64 KB of flash memory, 8 KB of RAM and sockets for a microSD and an SD card.

            It has the author's firmware of 2022.11.09; another ROM file can be chosen in Setup. LOAD and SAVE use the first card, EXT 2 starts the VT-DOS command line and EXT 3 the file manager.

            Each socket takes the image of a memory card or a folder of this computer. A folder looks like a card with a FAT16 file system. When the TVC has not used the card for a second, new and changed files are saved into the folder; when you change the folder, the TVC sees a new card. Files that the TVC deletes or renames stay in the folder.

            The cards can be exchanged in the Config menu while the TVC is running.
            """);
    }
}

public sealed class SDDualAboutPage : AvaloniaSetupPageBase
{
    public SDDualAboutPage()
    {
        Content = SDDualPageContent.Create("About", "SD Dual\nCopyright (c) 2026 Laszlo Arvai\n\nThe behaviour of the hardware and the SD card protocol come from FreeTVC (GPL-3).\n\nThe firmware (vtdos_cr.bin, 2022.11.09) is the card author's and contains Videoton's VT-DOS.");
    }
}

internal static class SDDualPageContent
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
