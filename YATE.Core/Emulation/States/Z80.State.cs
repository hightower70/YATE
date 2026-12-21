using YATE.Core.Emulation.States;

namespace YATE.Emulator.Z80CPU;

public sealed partial class Z80 : IPortableTvcState
{
    /// <summary>True while an instruction runs or an interrupt is accepted. <see cref="TotalTState"/> then is when it started.</summary>
    internal bool IsExecuting => m_doing_opcode;

    internal bool IsAcceptingInterrupt => m_int_vector_req != 0;

    /// <summary>CB, DD, ED, FD or 0.</summary>
    internal byte Prefix => m_prefix;

    public void SyncState(StateArchive archive)
    {
        archive.Sync(ref m_registers.AF);
        archive.Sync(ref m_registers.BC);
        archive.Sync(ref m_registers.DE);
        archive.Sync(ref m_registers.HL);
        archive.Sync(ref m_registers._AF_);
        archive.Sync(ref m_registers._BC_);
        archive.Sync(ref m_registers._DE_);
        archive.Sync(ref m_registers._HL_);
        archive.Sync(ref m_registers.IX);
        archive.Sync(ref m_registers.IY);
        archive.Sync(ref m_registers.PC);
        archive.Sync(ref m_registers.SP);
        archive.Sync(ref m_registers.WZ);
        archive.Sync(ref m_registers.TA);
        archive.Sync(ref m_registers.TD);
        archive.Sync(ref m_registers.I);
        archive.Sync(ref m_registers.Rstat);
        archive.Sync(ref m_registers.Rcnt);
        archive.Sync(ref IFF1);
        archive.Sync(ref IFF2);
        archive.Sync(ref Halted);
        archive.Sync(ref IM);
        archive.Sync(ref TotalTState);
        archive.Sync(ref m_T_state);
        archive.Sync(ref m_noint_once);
        archive.Sync(ref m_reset_PV_on_int);
        archive.Sync(ref m_doing_opcode);
        archive.Sync(ref m_int_vector_req);
        archive.Sync(ref m_prefix);
        archive.Sync(ref m_tmpbyte);
        archive.Sync(ref m_tmpbyte_s);
        if (archive.Format >= 5)
        {
            archive.Sync(ref Q);
        }
    }
}
