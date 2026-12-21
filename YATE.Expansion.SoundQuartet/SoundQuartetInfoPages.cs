using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using YATE.AvaloniaExpansion;

namespace YATE.Expansion.SoundQuartet;

public sealed class SoundQuartetInformationPage : AvaloniaSetupPageBase
{
    public SoundQuartetInformationPage()
    {
        Content = SoundQuartetPageContent.Create(
            "SoundQuartet Four Channel Sound card",
            "Adds the SoundQuartet four-channel sound card through a TVC expansion slot.");
    }
}

public sealed class SoundQuartetAboutPage : AvaloniaSetupPageBase
{
    public SoundQuartetAboutPage()
    {
        Content = SoundQuartetPageContent.Create(
            "About",
            "SoundQuartet Four Channel Sound card\nCopyright (c) 2019-2026 Laszlo Arvai");
    }
}

internal static class SoundQuartetPageContent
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
