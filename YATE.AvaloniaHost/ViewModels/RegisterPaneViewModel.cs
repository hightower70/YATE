using System;
using YATE.Core.Emulation.Debug;

namespace YATE.AvaloniaHost.ViewModels;

public sealed class RegisterPaneViewModel : ViewModelBase
{
    private string _af = "0000";
    private string _afDecimal = "(0)";
    private string _bc = "0000";
    private string _bcDecimal = "(0)";
    private string _de = "0000";
    private string _deDecimal = "(0)";
    private string _hl = "0000";
    private string _hlDecimal = "(0)";
    private string _afAlt = "0000";
    private string _afAltDecimal = "(0)";
    private string _bcAlt = "0000";
    private string _bcAltDecimal = "(0)";
    private string _deAlt = "0000";
    private string _deAltDecimal = "(0)";
    private string _hlAlt = "0000";
    private string _hlAltDecimal = "(0)";
    private string _ix = "0000";
    private string _ixDecimal = "(0)";
    private string _iy = "0000";
    private string _iyDecimal = "(0)";
    private string _pc = "0000";
    private string _pcDecimal = "(0)";
    private string _sp = "0000";
    private string _spDecimal = "(0)";
    private string _ir = "0000";
    private string _irDecimal = "(0)";
    private string _wz = "0000";
    private string _wzDecimal = "(0)";
    private string _flagSign = "0";
    private string _flagZero = "0";
    private string _flag5 = "0";
    private string _flagHalfCarry = "0";
    private string _flag3 = "0";
    private string _flagParityOverflow = "0";
    private string _flagSubtract = "0";
    private string _flagCarry = "0";

    public string AF { get => _af; private set => SetProperty(ref _af, value); }
    public string AFDecimal { get => _afDecimal; private set => SetProperty(ref _afDecimal, value); }
    public string BC { get => _bc; private set => SetProperty(ref _bc, value); }
    public string BCDecimal { get => _bcDecimal; private set => SetProperty(ref _bcDecimal, value); }
    public string DE { get => _de; private set => SetProperty(ref _de, value); }
    public string DEDecimal { get => _deDecimal; private set => SetProperty(ref _deDecimal, value); }
    public string HL { get => _hl; private set => SetProperty(ref _hl, value); }
    public string HLDecimal { get => _hlDecimal; private set => SetProperty(ref _hlDecimal, value); }
    public string AFAlt { get => _afAlt; private set => SetProperty(ref _afAlt, value); }
    public string AFAltDecimal { get => _afAltDecimal; private set => SetProperty(ref _afAltDecimal, value); }
    public string BCAlt { get => _bcAlt; private set => SetProperty(ref _bcAlt, value); }
    public string BCAltDecimal { get => _bcAltDecimal; private set => SetProperty(ref _bcAltDecimal, value); }
    public string DEAlt { get => _deAlt; private set => SetProperty(ref _deAlt, value); }
    public string DEAltDecimal { get => _deAltDecimal; private set => SetProperty(ref _deAltDecimal, value); }
    public string HLAlt { get => _hlAlt; private set => SetProperty(ref _hlAlt, value); }
    public string HLAltDecimal { get => _hlAltDecimal; private set => SetProperty(ref _hlAltDecimal, value); }
    public string IX { get => _ix; private set => SetProperty(ref _ix, value); }
    public string IXDecimal { get => _ixDecimal; private set => SetProperty(ref _ixDecimal, value); }
    public string IY { get => _iy; private set => SetProperty(ref _iy, value); }
    public string IYDecimal { get => _iyDecimal; private set => SetProperty(ref _iyDecimal, value); }
    public string PC { get => _pc; private set => SetProperty(ref _pc, value); }
    public string PCDecimal { get => _pcDecimal; private set => SetProperty(ref _pcDecimal, value); }
    public string SP { get => _sp; private set => SetProperty(ref _sp, value); }
    public string SPDecimal { get => _spDecimal; private set => SetProperty(ref _spDecimal, value); }
    public string IR { get => _ir; private set => SetProperty(ref _ir, value); }
    public string IRDecimal { get => _irDecimal; private set => SetProperty(ref _irDecimal, value); }
    public string WZ { get => _wz; private set => SetProperty(ref _wz, value); }
    public string WZDecimal { get => _wzDecimal; private set => SetProperty(ref _wzDecimal, value); }
    public string FlagSign { get => _flagSign; private set => SetProperty(ref _flagSign, value); }
    public string FlagZero { get => _flagZero; private set => SetProperty(ref _flagZero, value); }
    public string Flag5 { get => _flag5; private set => SetProperty(ref _flag5, value); }
    public string FlagHalfCarry { get => _flagHalfCarry; private set => SetProperty(ref _flagHalfCarry, value); }
    public string Flag3 { get => _flag3; private set => SetProperty(ref _flag3, value); }
    public string FlagParityOverflow { get => _flagParityOverflow; private set => SetProperty(ref _flagParityOverflow, value); }
    public string FlagSubtract { get => _flagSubtract; private set => SetProperty(ref _flagSubtract, value); }
    public string FlagCarry { get => _flagCarry; private set => SetProperty(ref _flagCarry, value); }

    private Z80RegisterSnapshot? _current;
    private Z80RegisterSnapshot? _stopped;
    private Z80RegisterSnapshot? _changedFrom;

    // Changed since the machine stopped before; nothing is marked while it runs.
    public bool AFChanged => IsChanged(s => s.AF);
    public bool BCChanged => IsChanged(s => s.BC);
    public bool DEChanged => IsChanged(s => s.DE);
    public bool HLChanged => IsChanged(s => s.HL);
    public bool AFAltChanged => IsChanged(s => s.AFAlt);
    public bool BCAltChanged => IsChanged(s => s.BCAlt);
    public bool DEAltChanged => IsChanged(s => s.DEAlt);
    public bool HLAltChanged => IsChanged(s => s.HLAlt);
    public bool IXChanged => IsChanged(s => s.IX);
    public bool IYChanged => IsChanged(s => s.IY);
    public bool SPChanged => IsChanged(s => s.SP);
    public bool IRChanged => IsChanged(s => s.IR >> 8); // I; R counts every instruction

    private bool IsChanged(Func<Z80RegisterSnapshot, int> register) =>
        _changedFrom is { } from && _current is { } now && register(from) != register(now);

    public void Update(Z80RegisterSnapshot snapshot, bool isRunning)
    {
        if (isRunning)
        {
            _changedFrom = null;
        }
        else if (snapshot != _stopped)
        {
            _changedFrom = _stopped;
            _stopped = snapshot;
        }

        _current = snapshot;
        Update(snapshot);
        OnPropertyChanged(nameof(AFChanged));
        OnPropertyChanged(nameof(BCChanged));
        OnPropertyChanged(nameof(DEChanged));
        OnPropertyChanged(nameof(HLChanged));
        OnPropertyChanged(nameof(AFAltChanged));
        OnPropertyChanged(nameof(BCAltChanged));
        OnPropertyChanged(nameof(DEAltChanged));
        OnPropertyChanged(nameof(HLAltChanged));
        OnPropertyChanged(nameof(IXChanged));
        OnPropertyChanged(nameof(IYChanged));
        OnPropertyChanged(nameof(SPChanged));
        OnPropertyChanged(nameof(IRChanged));
    }

    private void Update(Z80RegisterSnapshot snapshot)
    {
        AF = ToHex(snapshot.AF);
        AFDecimal = ToDecimal(snapshot.AF);
        BC = ToHex(snapshot.BC);
        BCDecimal = ToDecimal(snapshot.BC);
        DE = ToHex(snapshot.DE);
        DEDecimal = ToDecimal(snapshot.DE);
        HL = ToHex(snapshot.HL);
        HLDecimal = ToDecimal(snapshot.HL);
        AFAlt = ToHex(snapshot.AFAlt);
        AFAltDecimal = ToDecimal(snapshot.AFAlt);
        BCAlt = ToHex(snapshot.BCAlt);
        BCAltDecimal = ToDecimal(snapshot.BCAlt);
        DEAlt = ToHex(snapshot.DEAlt);
        DEAltDecimal = ToDecimal(snapshot.DEAlt);
        HLAlt = ToHex(snapshot.HLAlt);
        HLAltDecimal = ToDecimal(snapshot.HLAlt);
        PC = ToHex(snapshot.PC);
        PCDecimal = ToDecimal(snapshot.PC);
        IX = ToHex(snapshot.IX);
        IXDecimal = ToDecimal(snapshot.IX);
        SP = ToHex(snapshot.SP);
        SPDecimal = ToDecimal(snapshot.SP);
        IY = ToHex(snapshot.IY);
        IYDecimal = ToDecimal(snapshot.IY);
        IR = ToHex(snapshot.IR);
        IRDecimal = ToDecimal(snapshot.IR);
        WZ = ToHex(snapshot.WZ);
        WZDecimal = ToDecimal(snapshot.WZ);
        FlagSign = ToFlag(snapshot.Sign);
        FlagZero = ToFlag(snapshot.Zero);
        Flag5 = ToFlag(snapshot.Flag5);
        FlagHalfCarry = ToFlag(snapshot.HalfCarry);
        Flag3 = ToFlag(snapshot.Flag3);
        FlagParityOverflow = ToFlag(snapshot.ParityOverflow);
        FlagSubtract = ToFlag(snapshot.Subtract);
        FlagCarry = ToFlag(snapshot.Carry);
    }

    private static string ToHex(ushort value) => value.ToString("X4");

    private static string ToDecimal(ushort value) => $"({value})";

    private static string ToFlag(bool value) => value ? "1" : "0";
}
