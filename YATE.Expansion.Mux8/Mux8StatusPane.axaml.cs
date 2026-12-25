using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;

namespace YATE.Expansion.Mux8;

public partial class Mux8StatusPane : UserControl
{
    private readonly Mux8StatusPaneViewModel _viewModel = new();
    private readonly DispatcherTimer _refreshTimer = new() { Interval = TimeSpan.FromMilliseconds(200) };

    public Mux8StatusPane()
    {
        InitializeComponent();
        DataContext = _viewModel;
        _refreshTimer.Tick += (_, _) => Refresh();
        _viewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(Mux8StatusPaneViewModel.SelectedLine))
            {
                ShowSelectedLine();
            }
        };
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Refresh();
        _refreshTimer.Start();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _refreshTimer.Stop();
        base.OnDetachedFromVisualTree(e);
    }

    private void Refresh()
    {
        _viewModel.Refresh();
        ShowSelectedLine();
    }

    private void ShowSelectedLine()
    {
        Mux8LineRow? row = _viewModel.SelectedLine;
        LineTitle.Text = row?.Line is null ? string.Empty : $"Line {row.Name}";
        LineView.Show(row?.Line, row?.Error);
    }
}
