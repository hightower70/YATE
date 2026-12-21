namespace YATE.Expansion.SDCart;

/// <summary>
/// Emulates the SDCart co-processor that bridges the TVC and the host file system.
/// </summary>
internal sealed class CoProcessor
{
    public delegate byte CoProcessorReadHandler();
    public delegate void CoProcessorWriteHandler(byte data);

    public CoProcessorReadHandler? CoProcessorRead { get; set; }
    public CoProcessorWriteHandler? CoProcessorWrite { get; set; }

    public byte Status { get; set; }

    public SDCartExpansion Cart { get; }

    private readonly IFunctionGroup?[] _functionGroups;
    private bool _functionCodeExpected;

    public CoProcessor(SDCartExpansion parent)
    {
        Cart = parent;

        _functionGroups = new IFunctionGroup?[CoProcessorConstants.FunctionGroupCount];
        _functionGroups[0] = new Cassette(this);

        CoProcessorRead = null;
        CoProcessorWrite = null;
        Status = CoProcessorConstants.ERR_OK;
    }

    /// <summary>
    /// Handles a co-processor read operation.
    /// </summary>
    public byte CoProcRead()
    {
        return CoProcessorRead is null ? Status : CoProcessorRead();
    }

    /// <summary>
    /// Handles a co-processor write operation.
    /// </summary>
    public void CoProcWrite(byte data)
    {
        IFunctionGroup? functionGroup = _functionGroups[data >> 4];

        if (_functionCodeExpected)
        {
            _functionCodeExpected = false;
            if (functionGroup is not null)
            {
                CoProcessorRead = functionGroup.CoProcessorRead;
                CoProcessorWrite = functionGroup.CoProcessorWrite;
            }
        }

        CoProcessorWrite?.Invoke(data);
    }

    /// <summary>
    /// Handles a co-processor register read operation (initializes communication with the co-processor).
    /// </summary>
    public void CoProcInt()
    {
        _functionCodeExpected = true;
        CoProcessorRead = null;
        CoProcessorWrite = null;
    }
}
