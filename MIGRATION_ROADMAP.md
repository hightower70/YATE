# YATE Avalonia Migration Roadmap

This roadmap captures the agreed migration direction for moving YATE from WPF/.NET Framework toward an Avalonia-based, cross-platform emulator.

## Guiding Principles

- Avalonia owns presentation and docking.
- The emulator core owns emulated time.
- Host adapters translate keyboard, video, audio, dialogs, and settings between the UI platform and the emulator.
- Keep the application runnable at each major checkpoint.
- Target Windows and Linux first.

## Migration Steps

1. Extract and clean the emulator core.
   - Separate CPU, memory, video generation, sound generation, tape, cartridge, expansion logic, and timing from WPF-specific types.
   - Remove direct dependencies on `System.Windows`, WPF `Key`, `Window`, `UserControl`, `WriteableBitmap`, and WPF controls from core projects.

2. Add host abstraction layer.
   - Define neutral interfaces for keyboard input, video frames, audio output, file dialogs, settings storage, and host clock/timing.
   - Use project-owned key/modifier enums instead of WPF or Avalonia key enums in emulator code.

3. Create a minimal Avalonia emulator host.
   - Display emulator video.
   - Receive keyboard input.
   - Start, stop, pause, reset, and run the emulator.
   - Load the required ROM/settings/assets.
   - Keep the UI simple at this stage.

4. Improve emulator timing.
   - Keep scanline-based emulation, because one TVC scanline is naturally 200 CPU T-states at 3.125 MHz.
   - Replace audio-callback-driven speed control with an emulator runner that owns timing.
   - Use a single authoritative emulated timestamp for CPU, interrupts, wait states, video, sound, tape, and expansion events.
   - Feed audio through a ring buffer instead of letting the audio callback run emulator logic.

5. Create the Avalonia docking shell.
   - Add a Visual Studio-like workspace with dockable/hideable panes.
   - Make the emulator display the first central document/tool.
   - Introduce a tool/document model with IDs, titles, instance indices, visibility, default dock locations, and persisted layout.

6. Port debugger and tool windows.
   - Convert Hex Editor and Disassembly from standalone WPF windows into dockable tools.
   - Convert Registers, Flags, Timing, Execution History, Memory Status, M6845, and Debug pages into Avalonia dockable panes.

7. Port settings and expansion configuration UI.
   - Replace WPF setup dialogs and expansion setup `UserControl`s with Avalonia views.
   - Keep settings/data-provider logic shared where possible.

8. Replace platform drivers.
   - Keyboard: Avalonia input mapping to neutral emulator keys.
   - Video: Avalonia `WriteableBitmap` or custom render control.
   - Audio: SDL2 or OpenAL backend, with SDL2 preferred for emulator-style audio and possible future gamepad support.
   - Keep Windows-specific hooks or waveOut only as temporary legacy adapters if needed.

## First Practical Target

Start by extracting the emulator core and introducing neutral keyboard/video/audio abstractions while keeping the existing WPF app runnable. The first meaningful checkpoint is a minimal host that can run the emulator without WPF-specific emulator-core dependencies.

## Current Avalonia Port State

- Avalonia host is the active target; WPF is kept only as reference.
- `YATE.sln` now lists the active Avalonia projects and the new `YATE.Expansion.*` projects. The old `Expansions\...`, `YATE.csproj`, WPF skin, and WPF custom-control projects remain on disk as reference but are intentionally not part of the active solution build.
- Dockable Avalonia shell, persisted window/layout state, themed custom title area, timing/register/flags/M6845/audio/memory/execution-history panes are in progress.
- Portable keyboard, video, SDL2 audio, timing diagnostics, GameBase browser/load path, and core debug snapshot layers have been introduced.
- Expansion architecture supports Avalonia setup pages, runtime plugins, card slots, cartridge/hardware/card kinds, expansion audio mixing, and a host file-system wrapper.
- Ported expansion plugins include HBM, KiloCart, MegaCart, MultiCart, HBE, SAA1099, SoundQuartet, and HBF.
- Legacy expansion sources still not ported to `YATE.Expansion.*` are GameCard, HBS, NanoSD, SDCart, and SoundMagic.
- HBF currently supports ROM paging, card RAM, WD1793-style controller logic, and disk-image file backed drives. Folder-backed virtual UPM/VTDOS modes are still future work.

## Disk Image Editor Direction

- `temp\WpfCPMDiskView` is a WPF/.NET Framework reference for a CP/M/UPM disk-image browser/editor. Do not host it directly in Avalonia; reuse/port the CP/M filesystem model and rebuild the UI as an Avalonia tool window opened from `Tools / UPM Disk Image Editor`.
- `temp\VirtualFAT` contains early virtual folder-to-disk-image logic. The CP/M virtual disk builds an in-memory image from a host folder and lazily loads file blocks. Write-back is not implemented yet.
- Preferred direction is a shared disk-image service with one in-memory canonical image per opened disk path or virtual folder. HBF and the editor should attach to that shared image rather than opening competing file streams.
- Disk image editor UI should stay filesystem-neutral. The UPM editor now uses `IDiskImageFileSystem`; FAT12 should later be added as a second provider behind the same interface instead of copying the whole editor window.
- Physical file persistence should be explicit save plus optional debounced autosave/flush for dirty images. File watchers should be used for external changes and virtual-folder rebuilds, not as the primary synchronization mechanism between YATE components.
- Shared floppy-sector provider foundation has started in `YATE.Core\Emulation\Files`: `IFloppyDiskImageProvider`, `FileBackedFloppyDiskImageProvider`, and `FloppyDiskGeometryOptions`. HBF now consumes the shared provider instead of owning its own file-backed image class.
- Memory-backed floppy image support and a first read-only UPM disk image editor shell have been added. The editor is available from `Tools / UPM Disk Image Editor`, opens disk image files into `MemoryBackedFloppyDiskImageProvider`, and displays the parsed CP/M/UPM directory listing.
