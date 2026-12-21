using System;
using System.Collections.Generic;
using System.Linq;
using YATE.AvaloniaHost.ViewModels;
using YATE.Core.Emulation;
using YATE.Core.Emulation.Debugging;

namespace YATE.AvaloniaHost.Debugging;

public sealed record MemoryChoice(string Name, TvcBank? Bank);

/// <summary>Chooses the memory a debugger window shows: what the CPU sees, a bank, or a page of a cartridge or card.</summary>
public sealed class MemorySelectorViewModel : ViewModelBase
{
    private const string VisiblePage = "Current page";

    private static readonly MemoryChoice[] Choices =
    [
        new("CPU", null),
        .. Enum.GetValues<TvcBank>().Select(bank => new MemoryChoice(bank.ToString().ToUpperInvariant(), bank))
    ];

    private readonly PortableTvcMemory _memory;
    private MemoryChoice _selected = Choices[0];
    private IReadOnlyList<string> _pages = [];
    private int _pageIndex;

    public MemorySelectorViewModel(PortableTvcMemory memory)
    {
        _memory = memory;
        View = new MemoryView(memory);
    }

    /// <summary>Another memory or page was chosen.</summary>
    public event Action? Changed;

    public IReadOnlyList<MemoryChoice> Memories => Choices;
    public MemoryView View { get; private set; }

    public MemoryChoice Selected
    {
        get => _selected;
        set
        {
            if (value is not null && value != _selected) // the list sets null while its view goes away
            {
                Select(value.Bank, null);
            }
        }
    }

    public IReadOnlyList<string> Pages => _pages;
    public bool HasPages => _pages.Count > 0;

    /// <summary>0 is the page the CPU sees; the others follow.</summary>
    public int PageIndex
    {
        get => _pageIndex;
        set
        {
            if (value >= 0 && value != _pageIndex && value < _pages.Count)
            {
                Select(_selected.Bank, value == 0 ? null : value - 1);
            }
        }
    }

    public void Select(TvcBank? bank, int? page)
    {
        _selected = Choices.First(choice => choice.Bank == bank);
        UpdatePages();
        _pageIndex = page is { } index && index + 1 < _pages.Count ? index + 1 : 0;
        View = new MemoryView(_memory, bank, _pageIndex == 0 ? null : _pageIndex - 1);
        OnPropertyChanged(nameof(Selected));
        OnPropertyChanged(nameof(PageIndex));
        Changed?.Invoke();
    }

    /// <summary>Another card may have been inserted.</summary>
    public void UpdatePages()
    {
        IPortableTvcPagedMemory? pages = _selected.Bank is { } bank ? _memory.GetPages(bank) : null;
        string[] names = pages is null
            ? []
            : [VisiblePage, .. Enumerable.Range(0, pages.PageCount).Select(pages.GetPageName)];
        if (names.SequenceEqual(_pages))
        {
            return;
        }

        _pages = names;
        if (_pageIndex >= names.Length)
        {
            _pageIndex = 0;
            View = new MemoryView(_memory, _selected.Bank);
        }

        int selected = _pageIndex;
        OnPropertyChanged(nameof(Pages)); // the list loses its selection here
        _pageIndex = selected;
        OnPropertyChanged(nameof(HasPages));
        OnPropertyChanged(nameof(PageIndex));
    }
}
