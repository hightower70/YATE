namespace YATE.AvaloniaHost.ViewModels;

public sealed class ExecutionHistoryLineViewModel : ViewModelBase
{
    private string _address = string.Empty;
    private string _bytes = string.Empty;
    private string _mnemonic = string.Empty;
    private string _operand1 = string.Empty;
    private string _operand2 = string.Empty;
    private string _tStates = string.Empty;
    private bool _isCurrent;

    public string Address { get => _address; set => SetProperty(ref _address, value); }
    public string Bytes { get => _bytes; set => SetProperty(ref _bytes, value); }
    public string Mnemonic { get => _mnemonic; set => SetProperty(ref _mnemonic, value); }
    public string Operand1 { get => _operand1; set => SetProperty(ref _operand1, value); }
    public string Operand2 { get => _operand2; set => SetProperty(ref _operand2, value); }
    public string TStates { get => _tStates; set => SetProperty(ref _tStates, value); }
    public bool IsCurrent { get => _isCurrent; set => SetProperty(ref _isCurrent, value); }
}
