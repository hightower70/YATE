# YATE.Tests

Automated tests of `YATE.Core`, `YATE.Automation` and the sjasmplus plug-in, without a window.

```powershell
dotnet test YATE.Tests -c Release --filter "Category!=Slow"
```

The quick tests take a few seconds. Without the filter the Z80 exercisers run too (under a minute in Release, longer in Debug).

| File | Checks |
|---|---|
| `BootTests` | Every ROM boots to BASIC; a typed command runs |
| `RegressionTests` | Exact fingerprints of memory, picture, sound and time; two identical runs match |
| `HardwareTests` | Interrupt mode 2, readable 6845 registers, ports with several addresses, the sound interrupt |
| `ProgramFileTests` | A BASIC program through a CAS file and back |
| `Z80ExerciserTests` | ZEXDOC and ZEXALL, 67 instruction groups each |
| `SteppingTests` | Stepping and running give identical memory, picture, sound and time |
| `PeekTests` | Peeking at memory shows what the CPU reads and changes nothing |
| `FastBootTests` | Every ROM reaches the prompt without a key; cartridges get control, unless they let BASIC start |
| `DebuggerTests` | Every breakpoint type, trace breakpoints, conditions and ignore counts changed later, stepping, limits, trace and the registers each instruction changed (an interrupt's own changes left out); memory heat; debugging changes nothing in the machine |
| `PortLogTests` | The log of INs and OUTs and its filter; the beam's place in the picture, checked against a lit picture; the marks of a frame's ports and interrupts; whether the cursor, the sound or a card requested an interrupt |
| `DebugInfoTests` | Banked addresses, expressions, symbols, disassembly |
| `MemoryViewTests` | Banks and card pages, disassembly listings, the call stack, editing memory |
| `ProgramDebuggerTests` | Stepping by source line, breakpoints on source lines through edits and builds |
| `ListingFileTests` | Reading LST files and comparing them with the memory |
| `SessionTests` | The emulation thread: pace, sound device, typed keys, stopping |
| `SoundTests` | Pitch, loudness and silence, and that the TVC and the sound chips make no false tones |
| `StateTests` | Saved states continue exactly like the original machine, damaged and foreign files are refused, going back in time |
| `KeyboardTests` | Key maps by character, by position and of the user; held keys (and joystick switches) that make a fourth one appear; the picture of the keyboard and the host keys it tells |
| `ShortcutTests` | Shortcuts of the window: default ones, changed ones, keys that a command cannot have |
| `SavedGameTests` | Named saves of each game, any name as a file name, the volume |
| `CardStateTests` | The same for every expansion card, with its files, disks, mice and joysticks |
| `CardHardwareTests` | Cards as a program sees the real ones: disk sectors, gamepads, YM3812, SID, long names on the NanoSD, flash memory |
| `HbuTests` | The parallel interface card after its manual: directions, inverted lines, the handshake, open inputs, each pin in the pane |
| `Mux8Tests` | The 8 line multiplexer: which lines get and give characters, DSR of several lines, BASIC, a second TVC over TCP, a serial port (a stand-in) that follows the TVC's speed and RTS |
| `CardFileTests` | File names that lead out of a card's folder, and damaged data |
| `Tvc256kTests` | The TVC256k++ card as in its firmware v0.25: files, drawing, calculations, registers, the overlay line by line, resets |
| `SDDualTests` | The SD Dual cartridge with card images and with folders, and the folder as a FAT16 card; new empty card images and cards saved as images |
| `MultiCartImageTests` | New MultiCart images: the built-in firmware, the directory, the block map and chains, refusals, the firmware's menu listing them; a 1 MB file holding both flash chips |
| `SidCardTests` | The registers and the sound of the SID card; the pitch on a 6581 and an 8580 at several clocks; the 6581's click on a volume change and its fading; the 8580's filter; the data bus fading sooner on a 6581; a state needs the same chip and clock |
| `TwoDfxTests` | The 2dfx card: place and colours of its picture, commands, sprites, 3D, packed data, raster interrupts |
| `ProfilerTests` | The profiler: calls and totals of machine code, C lines and BASIC lines |
| `TimingTests` | The waits for the video memory, by bus cycle, and the profiler |
| `CassetteTests` | LOAD and SAVE with the host's files, parts of programs, full speed while a tape moves, the printer's ready signal |
| `TapeTests` | The ROM loads from and saves to the tape signal; CAS, TTP and WAV files |
| `TapeDecoderTests` | The tape container's decoder (TVCTape's): programs found in recordings with every filter, a quiet, noisy and slower tape, damaged and cut-short data, accented names, stereo WAV at 48 kHz; CAS and TTP files written and read back, TTP files without checksums |
| `MachineTests` | The machine behind `yate`: typing, starting programs, sound recording, screenshots, joystick |
| `CaptureTests` | PNG and WAV files, note recognition on generated tones |
| `BuildTests` | Build steps, permissions, folders a model may use, the sjasmplus plug-in |
| `McpTests` | The MCP server through a real client, with a complete write, debug and check session |
| `CompilerDebugInfoTests` | Source lines and symbols from real SDCC (.noi, .cdb, .map) and z88dk (.map) output; stepping a program by its C lines in the monitor |
| `TvPictureTests` | The PAL TV and black and white TV signal path on the processor: a plain colour comes through, colour smears wider than brightness, a black and white set's dots, no colour with the switch on black and white, the delay line against a hue error, port 59h |
| `WinTvcSnapshotTests` | WinTVC's .tvs snapshots, made from FreeTVC's description of the layout: one of a BASIC program running, which another machine continues from the same registers, RAM, video memory, ports and 6845; both video banks on a 64k+; wrong sizes and missing sections refused without touching the machine |
| `Z80SingleStepTests` | The CPU against 97 files of SingleStepTests/z80, 97 000 single instructions from random states: every register (WZ, R and Q too), memory, the ports written and the T-states. One known difference: YATE keeps PC on a HALT |
| `VideoRecordingTests` | MP4 recording with Windows' encoders and with ffmpeg (when YATE_FFMPEG or the PATH has one): the tracks, size, frame rate and length read from the file; the picture's lines and video colours; a slow encoder does not slow down a machine in real time |
| `FrameBlendingTests` | Blending the two frames around each refresh: even steps at 60, 75 and 144 Hz with late frames, no blending at 50 and 100 Hz, sharpness, a stopped machine, mixing in light |
| `SerialLineTests` | The serial card's 8251A on the bus clock (timing, flow control, overrun, state) and its cable: `LIST #6`, `SAVE #6` to `LOAD #6` on a second TVC, unplugged, a TCP client, a server that comes and goes, clients of other computers, a serial port (a stand-in) |
| `SettingsFileOptionTests` | The window's `--config` option: names, paths, the copy of the usual settings, a missing name |
| `RemoteDebugTests` | The text monitor, the GDB stub and the DeZog server: stepping, breakpoints, watchpoints, traces, conditions and ignore counts changed later, pausing, files, states, connections |
| `LiveMcpTests` | The MCP server over HTTP and a person at one running machine: token, pause, stop, cancelled calls, unsaved files |

Tests of the real assembler are skipped unless `YATE_SJASMPLUS` has the path of sjasmplus (tested with 1.24.1) or it is on the PATH.

`SerialLineTests.Other_computers_can_connect_only_if_they_may` is skipped unless `YATE_NETWORK_TESTS` is set: it opens a port to the network, so Windows' firewall may ask about `testhost`. Cancel is fine; the test connects from this computer.

`Z80SingleStepTests` is skipped unless `YATE_SST_DIR` names a folder with the `v1` JSON files of [SingleStepTests/z80](https://github.com/SingleStepTests/z80) (MIT, commit `ebe1875d48f374bcfd4b505d8eb8ee751568b5f7`). It needs only the 97 files it lists, the ones FreeTVC runs (about 77 MB):

```powershell
$names = Select-String -Path YATE.Tests\Z80SingleStepTests.cs -Pattern '"([0-9a-f]{2}( [0-9a-f_]{2}){0,3})"' -AllMatches |
    ForEach-Object { $_.Matches.Groups | Where-Object Name -eq 1 | ForEach-Object Value } | Sort-Object -Unique
$base = 'https://raw.githubusercontent.com/SingleStepTests/z80/ebe1875d48f374bcfd4b505d8eb8ee751568b5f7/v1'
foreach ($n in $names) { Invoke-WebRequest "$base/$([uri]::EscapeDataString($n)).json" -OutFile "$env:YATE_SST_DIR\$n.json" }
```

If a fingerprint changes, find out why first. Update the value only when the change was intended.

## Test data

`TestData/zexdoc` and `zexall` are Frank D. Cringle's Z80 instruction exerciser (GPL-2.0-or-later), from the TVC version in `cas/excerciser`, assembled with `zmac`. Two changes restore the memory layout its checksums were made for; both are marked `YATE.Tests` in the source:

- the load address, so that the work area is at 0103h;
- the two bytes after the work area.

The TVC version on tape lacks these, so it reports errors in some groups even on a correct Z80.
