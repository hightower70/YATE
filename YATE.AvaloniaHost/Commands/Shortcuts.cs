using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;

namespace YATE.AvaloniaHost.Commands;

/// <summary>
/// The shortcuts in use. Menu entries and buttons with <see cref="CommandProperty"/> show the keys of that command and
/// follow every change.
/// </summary>
public static class Shortcuts
{
    public static readonly AttachedProperty<string?> CommandProperty =
        AvaloniaProperty.RegisterAttached<Control, string?>("Command", typeof(Shortcuts));

    /// <summary>A tool tip that ends with the keys of the command, which has to be set before.</summary>
    public static readonly AttachedProperty<string?> TipProperty =
        AvaloniaProperty.RegisterAttached<Control, string?>("Tip", typeof(Shortcuts));

    static Shortcuts()
    {
        CommandProperty.Changed.AddClassHandler<MenuItem>((item, _) =>
            item.Bind(MenuItem.InputGestureProperty, item.GetResourceObservable(GetResource(GetCommand(item)!), value => value as KeyGesture)));
        TipProperty.Changed.AddClassHandler<Control>((control, _) =>
            control.Bind(ToolTip.TipProperty, control.GetResourceObservable(GetResource(GetCommand(control)!), key => AddKey(GetTip(control)!, key as KeyGesture))));
    }

    public static ShortcutMap Current { get; private set; } = new();

    public static string? GetCommand(Control control) => control.GetValue(CommandProperty);
    public static void SetCommand(Control control, string? value) => control.SetValue(CommandProperty, value);
    public static string? GetTip(Control control) => control.GetValue(TipProperty);
    public static void SetTip(Control control, string? value) => control.SetValue(TipProperty, value);

    public static void Use(ShortcutMap map)
    {
        foreach (string id in Current.Ids.Union(map.Ids).ToArray())
        {
            Application.Current!.Resources[GetResource(id)] = map.GetKeys(id).FirstOrDefault();
        }

        Current = map;
    }

    public static string Format(KeyGesture key) => key.ToString("p", null).Replace("Return", "Enter"); // both are names of one key

    public static string AddKey(string text, string id) => AddKey(text, Current.GetKeys(id).FirstOrDefault());

    private static string AddKey(string text, KeyGesture? key) => key is null ? text : $"{text} ({Format(key)})";

    private static string GetResource(string id) => "Shortcut." + id;
}
