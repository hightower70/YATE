using Avalonia.Controls;

namespace YATE.AvaloniaHost.Debugging;

public partial class DisassemblyPane : CodePaneView
{
    public DisassemblyPane()
    {
        InitializeComponent();
    }

    protected override CodeView CodeRows => Code;
    protected override TextBox GoToInput => GoToBox;
}
