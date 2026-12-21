#nullable enable

namespace YATE.Core.Emulation;

/// <summary>
/// A cartridge or card with more memory than the CPU sees at once. Debuggers use it to show and to tell apart its pages.
/// </summary>
public interface IPortableTvcPagedMemory
{
    int PageCount { get; }

    /// <summary>The page the CPU sees now.</summary>
    int PageIndex { get; }

    /// <summary>Reads a byte of any page without side effects.</summary>
    byte PeekPage(int page, ushort pageAddress);

    string GetPageName(int page) => $"Page {page}";
}
