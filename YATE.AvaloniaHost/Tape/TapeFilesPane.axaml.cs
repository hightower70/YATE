using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using YATE.AvaloniaHost.Debugging;

namespace YATE.AvaloniaHost.Tape;

public partial class TapeFilesPane : DebugPaneView
{
    private static readonly FilePickerFileType TapeFiles = new("Tapes (WAV, CAS, TTP)") { Patterns = ["*.wav", "*.cas", "*.ttp"] };
    private static readonly FilePickerFileType WavFiles = new("WAV files") { Patterns = ["*.wav"] };
    private static readonly FilePickerFileType TtpFiles = new("TTP files") { Patterns = ["*.ttp"] };

    public TapeFilesPane()
    {
        InitializeComponent();
        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        AddHandler(DragDrop.DropEvent, OnDrop);
    }

    private TapeFilesPaneViewModel? ViewModel => DataContext as TapeFilesPaneViewModel;
    private IStorageProvider? Storage => TopLevel.GetTopLevel(this)?.StorageProvider;

    /// <summary>The selected programs, or all of them, in the list's order.</summary>
    private IReadOnlyList<TapeProgramItem> Chosen =>
        ViewModel is not { } viewModel ? []
        : List.SelectedItems?.Count > 0 ? [.. viewModel.Programs.Where(List.SelectedItems.Contains)]
        : [.. viewModel.Programs];

    private string SuggestedName => Chosen is [var only] ? only.Program.FileName : "tape";

    private async void OnOpenClick(object? sender, RoutedEventArgs e)
    {
        if (Storage is not { } storage || ViewModel is not { } viewModel)
        {
            return;
        }

        IReadOnlyList<IStorageFile> files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Read Tapes",
            AllowMultiple = true,
            FileTypeFilter = [TapeFiles, FilePickerFileTypes.All]
        });
        await viewModel.OpenAsync([.. files.Select(file => file.TryGetLocalPath()).OfType<string>()]);
    }

    private async void OnTapeDeckClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is { } viewModel)
        {
            await viewModel.ReadTapeDeckAsync();
        }
    }

    private void OnInputsOpened(object? sender, System.EventArgs e) => ViewModel?.RefreshInputs();

    private void OnRecordClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } viewModel)
        {
            return;
        }

        if (viewModel.IsRecording)
        {
            viewModel.StopRecording();
        }
        else
        {
            viewModel.StartRecording();
        }

        RecordButton.IsChecked = viewModel.IsRecording;
    }

    private async void OnSaveCasClick(object? sender, RoutedEventArgs e)
    {
        IReadOnlyList<TapeProgramItem> chosen = Chosen;
        if (Storage is not { } storage || ViewModel is not { } viewModel || chosen.Count == 0)
        {
            return;
        }

        IReadOnlyList<IStorageFolder> folders = await storage.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = chosen.Count == 1 ? $"Folder for {chosen[0].Name}" : $"Folder for {chosen.Count} CAS files"
        });
        if (folders.FirstOrDefault()?.TryGetLocalPath() is { } folder)
        {
            viewModel.SaveCasFiles(chosen, folder);
        }
    }

    private async void OnSaveWavClick(object? sender, RoutedEventArgs e)
    {
        IReadOnlyList<TapeProgramItem> chosen = Chosen;
        if (await PickFileToSaveAsync("Export WAV", WavFiles, ".wav") is { } file)
        {
            ViewModel?.SaveWav(chosen, file);
        }
    }

    private async void OnSaveTtpClick(object? sender, RoutedEventArgs e)
    {
        IReadOnlyList<TapeProgramItem> chosen = Chosen;
        if (await PickFileToSaveAsync("Export TTP", TtpFiles, ".ttp") is { } file)
        {
            ViewModel?.SaveTtp(chosen, file);
        }
    }

    private async Task<string?> PickFileToSaveAsync(string title, FilePickerFileType type, string extension)
    {
        if (Storage is not { } storage || ViewModel is not { HasPrograms: true })
        {
            return null;
        }

        IStorageFile? file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = title,
            SuggestedFileName = SuggestedName + extension,
            DefaultExtension = extension,
            FileTypeChoices = [type],
            ShowOverwritePrompt = true
        });

        return file?.TryGetLocalPath();
    }

    private void OnInsertClick(object? sender, RoutedEventArgs e)
    {
        if (Chosen is { Count: > 0 } chosen)
        {
            ViewModel?.InsertInTapeDeck(chosen);
        }
    }

    private void OnUpClick(object? sender, RoutedEventArgs e) => Move(-1);
    private void OnDownClick(object? sender, RoutedEventArgs e) => Move(1);

    private void Move(int by)
    {
        if (List.SelectedItem is TapeProgramItem item)
        {
            ViewModel?.Move(item, by);
            List.SelectedItem = item;
        }
    }

    private void OnRemoveClick(object? sender, RoutedEventArgs e)
    {
        // Only the selected ones: removing all at once should not be one click away
        if (ViewModel is { } viewModel && List.SelectedItems?.Count > 0)
        {
            viewModel.Remove([.. List.SelectedItems.OfType<TapeProgramItem>()]);
        }
    }

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        e.DragEffects = ViewModel is { IsBusy: false } && e.DataTransfer.Contains(DataFormat.File) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private async void OnDrop(object? sender, DragEventArgs e)
    {
        e.Handled = true; // before the first await, or the main window would start the file
        string[] files = e.DataTransfer.TryGetFiles()?
            .Select(file => file.TryGetLocalPath())
            .Where(file => file is not null && File.Exists(file))
            .Select(file => file!)
            .ToArray() ?? [];
        if (ViewModel is { IsBusy: false } viewModel && files.Length > 0)
        {
            await viewModel.OpenAsync(files);
        }
    }
}
