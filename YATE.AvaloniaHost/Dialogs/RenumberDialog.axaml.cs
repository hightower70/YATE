using Avalonia.Controls;
using Avalonia.Interactivity;

namespace YATE.AvaloniaHost.Dialogs;

public partial class RenumberDialog : Window
{
    public RenumberDialog()
    {
        InitializeComponent();
    }

    public RenumberDialog(int start, int step) : this()
    {
        StartBox.Value = start;
        StepBox.Value = step;
    }

    public int StartValue { get; private set; } = 10;
    public int StepValue { get; private set; } = 10;

    private void OnOkClick(object? sender, RoutedEventArgs e)
    {
        StartValue = (int)(StartBox.Value ?? 10);
        StepValue = (int)(StepBox.Value ?? 10);
        if (StepValue < 1)
        {
            StepValue = 1;
        }

        Close(true);
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e)
    {
        Close(false);
    }
}
