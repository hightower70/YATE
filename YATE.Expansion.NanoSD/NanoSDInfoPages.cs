using Avalonia.Controls;
using Avalonia.Media;
using YATE.AvaloniaExpansion;

namespace YATE.Expansion.NanoSD;

public sealed class NanoSDInformationPage : AvaloniaSetupPageBase
{
    public NanoSDInformationPage()
    {
        Content = NanoSDPageContent.Create(
            "Nano SD Card",
            "Emulates the NanoSD card and its onboard Arduino co-processor. A host folder is "
            + "presented to the TVC as an SD card, supporting file open/read/create/write plus "
            + "directory listing, change directory, mkdir, rmdir and delete. The 16 KB card ROM "
            + "is bank switched into the card memory window.");
    }
}

public sealed class NanoSDAboutPage : AvaloniaSetupPageBase
{
    public NanoSDAboutPage()
    {
        Content = NanoSDPageContent.Create(
            "About",
            "Nano SD Card\nCopyright (c) 2019-2026 Laszlo Arvai");
    }
}

internal static class NanoSDPageContent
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
