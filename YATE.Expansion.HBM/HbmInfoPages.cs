using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using YATE.AvaloniaExpansion;

namespace YATE.Expansion.HBM;

public sealed class HbmInformationPage : AvaloniaSetupPageBase
{
    public HbmInformationPage()
    {
        Content = CreateContent(
            "32k RAM Expansion",
            "Adds 32 KB RAM behind the TVC U2 and U3 memory areas.");
    }

    private static Control CreateContent(string title, string body)
    {
        return HbmPageContent.Create(title, body);
    }
}

public sealed class HbmAboutPage : AvaloniaSetupPageBase
{
    public HbmAboutPage()
    {
        Content = HbmPageContent.Create(
            "About",
            "32k RAM Expansion Card (HBM)\nCopyright (c) 2020 Laszlo Arvai");
    }
}

internal static class HbmPageContent
{
    public static Control Create(string title, string body)
    {
        return new Border
        {
            Padding = new Avalonia.Thickness(18),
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
