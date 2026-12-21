using System;
using System.Collections.ObjectModel;
using YATE.Core.Emulation;
using YATE.Core.Emulation.Debug;

namespace YATE.AvaloniaHost.ViewModels;

public sealed class M6845PaneViewModel : ViewModelBase
{
    private string _registerAddress = "00";

    public M6845PaneViewModel()
    {
        Registers = new ObservableCollection<string>();
        for (int i = 0; i < PortableTvcVideo.MC6845RegisterCount; i++)
        {
            Registers.Add("00");
        }
    }

    public ObservableCollection<string> Registers { get; }

    public string RegisterAddress
    {
        get => _registerAddress;
        private set => SetProperty(ref _registerAddress, value);
    }

    public void Update(M6845RegisterSnapshot snapshot)
    {
        int count = Math.Min(Registers.Count, snapshot.Registers.Length);
        for (int i = 0; i < count; i++)
        {
            Registers[i] = snapshot.Registers[i].ToString("X2");
        }

        RegisterAddress = snapshot.RegisterAddress.ToString("X2");
    }
}
