using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using YATE.AvaloniaExpansion;

namespace YATE.Expansion.MultiCart;

public sealed class MultiCartInformationPage : AvaloniaSetupPageBase
{
    public MultiCartInformationPage()
    {
        Content = MultiCartPageContent.Create(
            "MultiCart ROM Extender",
            "Adds two SST39SF040 flash ROMs and banked RAM with optional flash autosave.");
    }
}

public sealed class MultiCartAboutPage : AvaloniaSetupPageBase
{
    public MultiCartAboutPage()
    {
        Content = MultiCartPageContent.Create(
            "About",
            "MultiCart ROM Extender\nCopyright (c) 2019-2026 Laszlo Arvai");
    }
}

internal static class MultiCartPageContent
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
