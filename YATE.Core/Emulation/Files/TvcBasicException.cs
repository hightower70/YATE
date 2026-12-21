namespace YATE.Core.Emulation.Files;

/// <summary>
/// Raised when a TVC BASIC program cannot be tokenized (invalid line, unsupported character, etc.).
/// </summary>
public sealed class TvcBasicException : Exception
{
    public TvcBasicException(string message) : base(message)
    {
    }
}
