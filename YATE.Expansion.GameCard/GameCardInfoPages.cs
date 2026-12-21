using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using YATE.AvaloniaExpansion;

namespace YATE.Expansion.GameCard;

public sealed class GameCardInformationPage : AvaloniaSetupPageBase
{
    public GameCardInformationPage()
    {
        Content = GameCardPageContent.CreateInfo();
    }
}

public sealed class GameCardAboutPage : AvaloniaSetupPageBase
{
    public GameCardAboutPage()
    {
        Content = GameCardPageContent.CreateAbout();
    }
}

internal static class GameCardPageContent
{
    public static Control CreateInfo()
    {
        return new Border
        {
            Padding = new Avalonia.Thickness(18),
            Background = Brushes.Transparent,
            Child = new StackPanel
            {
                Spacing = 12,
                Children =
                {
                    new TextBlock { Text = "Game Card", FontSize = 18, FontWeight = FontWeight.SemiBold },
                    new TextBlock 
                    { 
                        Text = "The Game Card is an expansion cartridge for the Videoton TVC that provides:\n\n" +
                               "• 64 KB ROM organized in 8 pages of 8 KB each\n" +
                               "• SN76489 Sound Chip for enhanced audio\n" +
                               "• Two additional joystick ports (Joystick 3 and 4)\n\n" +
                               "ROM pages are banked at address $E000-$FFFF. The page is selected by writing to port $xF (bits 0-2).\n\n" +
                               "The SN76489 sound chip is mapped to port $x0 and enabled via bit 3 of the page register.\n\n" +
                               "Joystick 3 is mapped to port $x2, Joystick 4 to port $x3.",
                        TextWrapping = TextWrapping.Wrap 
                    }
                }
            }
        };
    }

    public static Control CreateAbout()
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
                    new TextBlock { Text = "About Game Card", FontSize = 18, FontWeight = FontWeight.SemiBold },
                    new TextBlock 
                    { 
                        Text = "Game Card Expansion\n\n" +
                               "Original WPF implementation:\n" +
                               "Copyright (c) 2019-2021 Laszlo Arvai\n\n" +
                               "Avalonia port:\n" +
                               "Ported to Avalonia for cross-platform compatibility.\n" +
                               "Updated to use portable SDL2 joystick input.\n\n" +
                               "License: GNU Lesser General Public License v2.1",
                        TextWrapping = TextWrapping.Wrap 
                    }
                }
            }
        };
    }
}
