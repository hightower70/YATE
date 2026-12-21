using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using YATE.AvaloniaExpansion;
using YATE.Core.Emulation.Chips;

namespace YATE.Expansion.SID;

/// <summary>The chip and its clock.</summary>
public sealed class SidCardConfigPage : AvaloniaSetupPageBase
{
    private readonly ComboBox _model = new()
    {
        ItemsSource = new[] { "MOS 6581 (as in WinTVC)", "MOS 8580" },
        MinWidth = 220
    };

    private readonly NumericUpDown _clock = new()
    {
        Minimum = Sid.MinimumClock,
        Maximum = Sid.MaximumClock,
        Increment = 1000,
        FormatString = "0",
        MinWidth = 220
    };

    public SidCardConfigPage()
    {
        var palButton = new Button { Content = "PAL C64", Classes = { "emulator-command" } };
        palButton.Click += (_, _) => _clock.Value = Sid.PalC64Clock;
        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("110,Auto,Auto"),
            RowDefinitions = new RowDefinitions("Auto,Auto"),
            RowSpacing = 8,
            ColumnSpacing = 8
        };
        AddRow(grid, 0, "Chip:", _model);
        AddRow(grid, 1, "Clock (Hz):", _clock);
        Grid.SetRow(palButton, 1);
        Grid.SetColumn(palButton, 2);
        grid.Children.Add(palButton);

        Content = new Border
        {
            Padding = new Thickness(18),
            Child = new StackPanel
            {
                Spacing = 12,
                Children =
                {
                    new TextBlock { Text = "SID Sound Card", FontSize = 18, FontWeight = FontWeight.SemiBold },
                    grid,
                    new TextBlock
                    {
                        TextWrapping = TextWrapping.Wrap,
                        Text = """
                            The 6581 is the first SID: its filter is uneven and its output has a DC level, so a change of the volume clicks, which some programs use to play samples. The 8580 has a smoother filter and almost no click.

                            985 248 Hz is a PAL Commodore 64's clock, 1 022 727 Hz an NTSC one's. Every pitch follows the clock. The TVC restarts when either changes.
                            """
                    }
                }
            }
        };
    }

    public override void OnSetupPageActivating(AvaloniaSetupPageContext context)
    {
        context.ModuleSettings.TryGetValue(SidCardExpansion.ModelSettingName, out string? model);
        context.ModuleSettings.TryGetValue(SidCardExpansion.ClockSettingName, out string? clock);
        _model.SelectedIndex = SidCardExpansion.ParseModel(model) == SidModel.Mos8580 ? 1 : 0;
        _clock.Value = SidCardExpansion.ParseClock(clock);
        Save(context.ModuleSettings); // with the default values, to see later what the user changes
    }

    public override void OnSetupPageDeactivating(AvaloniaSetupPageContext context)
    {
        SaveSettings(context, Save);
    }

    private void Save(IDictionary<string, string> settings)
    {
        settings[SidCardExpansion.ModelSettingName] = SidCardExpansion.FormatModel(_model.SelectedIndex == 1 ? SidModel.Mos8580 : SidModel.Mos6581);
        uint clock = (uint)Math.Clamp(_clock.Value ?? Sid.PalC64Clock, Sid.MinimumClock, Sid.MaximumClock);
        settings[SidCardExpansion.ClockSettingName] = clock.ToString(CultureInfo.InvariantCulture);
    }

    private static void AddRow(Grid grid, int row, string label, Control control)
    {
        var text = new TextBlock { Text = label, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center };
        Grid.SetRow(text, row);
        Grid.SetRow(control, row);
        Grid.SetColumn(control, 1);
        grid.Children.Add(text);
        grid.Children.Add(control);
    }
}

public sealed class SidCardInformationPage : AvaloniaSetupPageBase
{
    public SidCardInformationPage()
    {
        Content = SidCardPageContent.Create("SID Sound Card", """
            The sound chip of the Commodore 64 (a MOS 6581 or 8580, chosen under Config) at the ports E0h-F8h, one for each register. Reading FBh and FCh gives the wave and the volume of the third voice.

            It needs no slot and no ROM.
            """);
    }
}

public sealed class SidCardAboutPage : AvaloniaSetupPageBase
{
    public SidCardAboutPage()
    {
        Content = SidCardPageContent.Create("About", "SID Sound Card\nCopyright (c) 2026 Laszlo Arvai\n\nThe ports come from FreeTVC (GPL-3).");
    }
}

internal static class SidCardPageContent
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
