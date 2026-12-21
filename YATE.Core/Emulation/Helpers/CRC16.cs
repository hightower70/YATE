using YATE.Core.Emulation.States;

namespace YATE.Core.Emulation.Helpers;

public class CRC16 : IPortableTvcState
{
    private readonly ushort[] _table = new ushort[256];
    private readonly ushort _initialValue;
    private ushort _crc;

    public CRC16(ushort polynomial, ushort initialValue)
    {
        _initialValue = initialValue;

        for (int i = 0; i < _table.Length; i++)
        {
            ushort temp = 0;
            ushort value = (ushort)(i << 8);
            for (int j = 0; j < 8; j++)
            {
                if (((temp ^ value) & 0x8000) != 0)
                {
                    temp = (ushort)((temp << 1) ^ polynomial);
                }
                else
                {
                    temp <<= 1;
                }

                value <<= 1;
            }

            _table[i] = temp;
        }
    }

    public ushort CRC => _crc;
    public byte CRCLow => (byte)(_crc & 0xff);
    public byte CRCHigh => (byte)(_crc >> 8);

    public void Reset()
    {
        _crc = _initialValue;
    }

    public void SyncState(StateArchive archive) => archive.Sync(ref _crc);

    public void Add(byte value)
    {
        _crc = (ushort)((_crc << 8) ^ _table[(_crc >> 8) ^ (0xff & value)]);
    }

    public void Add(byte[] values)
    {
        Add(values, values.Length);
    }

    public void Add(byte[] values, int length)
    {
        for (int i = 0; i < length; ++i)
        {
            Add(values[i]);
        }
    }
}
