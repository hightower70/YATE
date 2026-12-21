using YATE.Automation.Mcp;
using YATE.AvaloniaHost.ViewModels;

namespace YATE.AvaloniaHost.LanguageModel;

/// <summary>A row in the list of calls.</summary>
public sealed class ToolCallItem : ViewModelBase
{
    private ToolCall _call;

    public ToolCallItem(ToolCall call)
    {
        _call = call;
    }

    public ToolCall Call
    {
        get => _call;
        set
        {
            _call = value;
            OnPropertyChanged(nameof(Result));
            OnPropertyChanged(nameof(HasFailed));
            OnPropertyChanged(nameof(Details));
        }
    }

    public string Time => _call.Time.ToString("HH:mm:ss");
    public string Tool => _call.Tool;
    public string Arguments => ToOneLine(_call.Arguments);

    public string Result => _call.State == ToolCallState.Running
        ? "…"
        : $"{ToOneLine(_call.Result.Split('\n', 2)[0])}  ({_call.Duration.TotalSeconds:0.0} s)";

    public bool HasFailed => _call.State is ToolCallState.Failed or ToolCallState.Refused;

    /// <summary>The whole call.</summary>
    public string Details => $"{_call.Tool}  {_call.Arguments}\n\n{_call.Result}\n\n{_call.Client}";

    private static string ToOneLine(string text) => text.ReplaceLineEndings(" ");
}
