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
            "Adds two SST39SF040 flash ROMs and banked RAM with optional flash autosave.\n\n" +
            "The ROM files hold the two flash chips. A file of 1 MB as ROM1, with no ROM2, holds both. " +
            "New Image... on the Config page makes one from CAS files and cartridges, with the menu firmware 2.1.14 in English, Hungarian or Spanish.");
    }
}

public sealed class MultiCartAboutPage : AvaloniaSetupPageBase
{
    public MultiCartAboutPage()
    {
        Content = MultiCartPageContent.Create(
            "About",
            "MultiCart ROM Extender\nCopyright (c) 2019-2026 Laszlo Arvai\n\n" +
            "The layout of new images comes from FreeTVC (GPL-3).\n\n" + ReadFirmwareLicense());
    }

    private static string ReadFirmwareLicense()
    {
        using Stream? stream = typeof(MultiCartAboutPage).Assembly.GetManifestResourceStream(
            "YATE.Expansion.MultiCart.Resources.MultiCartFirmware-LICENSE.txt");

        // The file's lines are joined into paragraphs, which the page wraps
        return stream is null ? string.Empty
            : System.Text.RegularExpressions.Regex.Replace(new StreamReader(stream).ReadToEnd(), @"(?<=\S)\r?\n *(?=[^\s\d])", " ");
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
