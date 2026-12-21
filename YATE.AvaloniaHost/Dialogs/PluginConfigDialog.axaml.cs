using System.Collections.Generic;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using YATE.AvaloniaHost.Ide;
using YATE.Ide.Contracts;

namespace YATE.AvaloniaHost.Dialogs;

/// <summary>
/// Renders every discovered plug-in's declared <see cref="PluginSetting"/> schema as an editable form
/// and persists the values to <see cref="IdePluginSettings"/>. The host builds the UI from the schema,
/// so the contracts stay UI-agnostic.
/// </summary>
public partial class PluginConfigDialog : Window
{
    private readonly List<Editor> _editors = new();

    public PluginConfigDialog()
    {
        InitializeComponent();
        BuildForm();
    }

    private sealed record Editor(string PluginId, string Key, TextBox TextBox, CheckBox? CheckBox);

    private void BuildForm()
    {
        IdePluginSettings settings = IdePluginSettings.Instance;

        foreach (IYateToolPlugin plugin in IdePlugins.Instance.Plugins.Where(p => p.ConfigurationSchema.Count > 0))
        {
            SettingsPanel.Children.Add(new TextBlock
            {
                Text = plugin.DisplayName,
                FontWeight = FontWeight.SemiBold,
                Margin = new Avalonia.Thickness(0, 4, 0, 0),
            });

            foreach (PluginSetting setting in plugin.ConfigurationSchema)
            {
                string current = settings.Get(plugin.Id, setting.Key, setting.DefaultValue);
                SettingsPanel.Children.Add(BuildSettingRow(plugin.Id, setting, current));
            }
        }

        if (SettingsPanel.Children.Count == 0)
        {
            SettingsPanel.Children.Add(new TextBlock { Text = "No configurable plug-ins were found." });
        }
    }

    private Control BuildSettingRow(string pluginId, PluginSetting setting, string current)
    {
        var container = new StackPanel { Spacing = 3, Margin = new Avalonia.Thickness(8, 0, 0, 0) };
        container.Children.Add(new TextBlock { Text = setting.DisplayName });

        if (setting.Kind == PluginSettingKind.Boolean)
        {
            var check = new CheckBox { IsChecked = string.Equals(current, "true", System.StringComparison.OrdinalIgnoreCase) };
            _editors.Add(new Editor(pluginId, setting.Key, new TextBox(), check));
            container.Children.Add(check);
        }
        else
        {
            var textBox = new TextBox { Text = current };
            if (setting.Kind is PluginSettingKind.FilePath or PluginSettingKind.Directory)
            {
                var browse = new Button { Content = "…", Width = 34 };
                browse.Click += async (_, _) => await BrowseAsync(textBox, setting.Kind);
                var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
                Grid.SetColumn(textBox, 0);
                Grid.SetColumn(browse, 1);
                row.Children.Add(textBox);
                row.Children.Add(browse);
                container.Children.Add(row);
            }
            else
            {
                container.Children.Add(textBox);
            }

            _editors.Add(new Editor(pluginId, setting.Key, textBox, null));
        }

        if (!string.IsNullOrWhiteSpace(setting.Description))
        {
            container.Children.Add(new TextBlock
            {
                Text = setting.Description,
                FontSize = 11,
                Opacity = 0.7,
                TextWrapping = TextWrapping.Wrap,
            });
        }

        return container;
    }

    private async System.Threading.Tasks.Task BrowseAsync(TextBox target, PluginSettingKind kind)
    {
        if (kind == PluginSettingKind.Directory)
        {
            var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { AllowMultiple = false });
            if (folders.FirstOrDefault()?.TryGetLocalPath() is { Length: > 0 } folder)
            {
                target.Text = folder;
            }

            return;
        }

        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { AllowMultiple = false });
        if (files.FirstOrDefault()?.TryGetLocalPath() is { Length: > 0 } file)
        {
            target.Text = file;
        }
    }

    private void OnOkClick(object? sender, RoutedEventArgs e)
    {
        IdePluginSettings settings = IdePluginSettings.Instance;
        foreach (Editor editor in _editors)
        {
            string value = editor.CheckBox is { } check
                ? (check.IsChecked == true ? "true" : "false")
                : editor.TextBox.Text ?? string.Empty;
            settings.Set(editor.PluginId, editor.Key, value);
        }

        settings.Save();
        Close(true);
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close(false);
}
