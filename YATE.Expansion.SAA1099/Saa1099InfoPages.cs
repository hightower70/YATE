using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using YATE.AvaloniaExpansion;

namespace YATE.Expansion.SAA1099;

public sealed class Saa1099InformationPage : AvaloniaSetupPageBase
{
    public Saa1099InformationPage()
    {
        Content = Saa1099PageContent.Create(
            "SAA1099 Sound Generator",
            "Adds the SAA1099 sound generator on ports FEh and FFh.");
    }
}

public sealed class Saa1099AboutPage : AvaloniaSetupPageBase
{
    public Saa1099AboutPage()
    {
        Content = Saa1099PageContent.Create(
            "About",
            "SAA1099 Sound Generator\nCopyright (c) 2013-2026 Laszlo Arvai");
    }
}

internal static class Saa1099PageContent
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
