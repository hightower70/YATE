using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using YATE.AvaloniaExpansion;

namespace YATE.Expansion.HBF;

public sealed class HbfInformationPage : AvaloniaSetupPageBase
{
    public HbfInformationPage()
    {
        Content = HbfPageContent.Create(
            "Floppy Interface Card",
            "Ports the HBF floppy controller card runtime with ROM paging, card RAM, and disk-image backed drives.");
    }
}

public sealed class HbfAboutPage : AvaloniaSetupPageBase
{
    public HbfAboutPage()
    {
        Content = HbfPageContent.Create(
            "About",
            "Floppy Interface Card (HBF)\nCopyright (c) 2019-2026 Laszlo Arvai");
    }
}

internal static class HbfPageContent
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
