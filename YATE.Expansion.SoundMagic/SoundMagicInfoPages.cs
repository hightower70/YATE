using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using YATE.AvaloniaExpansion;

namespace YATE.Expansion.SoundMagic;

public sealed class SoundMagicInformationPage : AvaloniaSetupPageBase
{
    public SoundMagicInformationPage()
    {
        Content = SoundMagicPageContent.Create(
            "SoundMagic Multi Chip Sound Card",
            "SoundMagic is a multi-chip sound card that provides three different sound chips on a single expansion card:\n\n" +
            "• SN76489 - Texas Instruments programmable sound generator\n" +
            "• SAA1099 - Philips sound generator with stereo capabilities\n" +
            "• YM3812 (OPL2) - Yamaha FM synthesis chip\n\n" +
            "Port mapping:\n" +
            "• 00h-01h: SN76489 data register\n" +
            "• 02h: SAA1099 control register\n" +
            "• 03h: SAA1099 address register\n" +
            "• 04h: YM3812 control register\n" +
            "• 05h: YM3812 data register\n" +
            "• 06h-07h: ROM page selection (0-3)\n\n" +
            "ROM: 32KB (4 pages × 8KB), mapped at E000h-FFFFh");
    }
}

public sealed class SoundMagicAboutPage : AvaloniaSetupPageBase
{
    public SoundMagicAboutPage()
    {
        Content = SoundMagicPageContent.Create(
            "About",
            "SoundMagic Multi Chip Sound Card\n" +
            "Copyright (c) 2013-2026 Laszlo Arvai\n\n" +
            "Ported to Avalonia for YATE 2026");
    }
}

internal static class SoundMagicPageContent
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
                    new TextBlock { Text = title, FontSize = 18, FontWeight = FontWeight.SemiBold },
                    new TextBlock { Text = body, TextWrapping = TextWrapping.Wrap }
                }
            }
        };
    }
}
