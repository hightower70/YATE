using System.Collections.ObjectModel;
using YATE.Core.Emulation.Debug;
using YATE.Emulator.Z80CPU;

namespace YATE.AvaloniaHost.ViewModels;

public sealed class ExecutionHistoryPaneViewModel : ViewModelBase
{
    private const int LineCount = 5;

    public ExecutionHistoryPaneViewModel()
    {
        Lines = new ObservableCollection<ExecutionHistoryLineViewModel>();
        for (int i = 0; i < LineCount; i++)
        {
            Lines.Add(new ExecutionHistoryLineViewModel { IsCurrent = i == 2 });
        }
    }

    public ObservableCollection<ExecutionHistoryLineViewModel> Lines { get; }

    public void Update(ExecutionHistorySnapshot snapshot)
    {
        UpdateHistoryLine(Lines[0], snapshot.PreviousInstruction2);
        UpdateHistoryLine(Lines[1], snapshot.PreviousInstruction1);

        ushort address = snapshot.CurrentPC;
        for (int i = 2; i < LineCount; i++)
        {
            Z80DisassemblerInstruction instruction = Disassemble(address, snapshot.ReadCurrentMemoryByte);
            UpdateLine(Lines[i], instruction);
            address += instruction.Length;
        }
    }

    private static void UpdateHistoryLine(ExecutionHistoryLineViewModel line, ExecutionHistoryEntrySnapshot? history)
    {
        if (history is null || history.TStates == 0)
        {
            ClearLine(line);
            return;
        }

        Z80DisassemblerInstruction instruction = Disassemble(history.PC, history.ReadByte);
        instruction.TStates = history.TStates;
        instruction.TStates2 = 0;
        UpdateLine(line, instruction);
    }

    private static Z80DisassemblerInstruction Disassemble(ushort address, Z80Disassembler.ReadByteDelegate readByte)
    {
        var disassembler = new Z80Disassembler
        {
            ReadByte = readByte
        };

        return disassembler.Disassemble(address);
    }

    private static void UpdateLine(ExecutionHistoryLineViewModel line, Z80DisassemblerInstruction instruction)
    {
        line.Address = instruction.Address.ToString("X4");
        line.Bytes = instruction.Bytes ?? string.Empty;
        line.Mnemonic = instruction.Mnemonic;
        line.Operand1 = instruction.Operand1;
        line.Operand2 = instruction.Operand2;
        line.TStates = instruction.TstatesString;
    }

    private static void ClearLine(ExecutionHistoryLineViewModel line)
    {
        line.Address = string.Empty;
        line.Bytes = string.Empty;
        line.Mnemonic = string.Empty;
        line.Operand1 = string.Empty;
        line.Operand2 = string.Empty;
        line.TStates = string.Empty;
    }
}
