# YATE Debugger and LLM Access Plan

Written 2026-12-21, from a review of YATE's active Avalonia code, [FreeTVC](https://github.com/LaM3rzLG/FreeTVC/) and [Klive IDE](https://github.com/Dotneteer/kliveide).

Goal: a full debugger, plus an interface through which any LLM can compile code, run it, debug it, see the screen and analyse the sound.

## 1. Main decision

Build **one debug engine in `YATE.Core`** and put thin front ends on it: the Avalonia debugger, a command line and an MCP server. MCP is the common protocol for giving LLM tools access to a program. The command line covers models and scripts that do not support it.

The headless and LLM part comes **before** the debugger windows. It needs the same engine, and it gives an automatic way to test everything that follows.

## 2. Where YATE stands

### Already usable

| Piece | State |
|---|---|
| `YATE.Core` | No UI dependency. Boots BASIC 2.2 with no window, at about 520-620 frames/s (Debug-built core), some 10x real time |
| Determinism | Two identical runs (boot, typing, audio, memory) gave the same hash |
| Screen | A 640 x 576 frame from `RunFrame()`. The text screen is also readable as characters at U0:0100h, 64 x 24 (checked on BASIC 2.2) |
| Audio | PCM per frame. A programmed 439.9 Hz tone measured 441 Hz in a 1 s capture |
| Disassembler | `Z80Disassembler` is already compiled into `YATE.Core` |
| Compiling | The sjasmplus plug-in returns diagnostics, segments, symbols and an address-to-line map |
| IDE and panes | Project manager, editor, error list; register, flags, M6845, memory-map, audio and history panes |

### To fix first

| # | Problem | Evidence | Effect |
|---|---|---|---|
| 1 | Single-stepping does not move the raster | 30,000 `StepInstruction()` calls used 3.45 frames of CPU time; the video advanced 0 frames | The screen and cursor interrupt freeze while stepping, so stepped code behaves differently from running code |
| 2 | A step can stop inside an instruction | `LD IX,1234h` took two steps, stopping after the `DDh` prefix | Wrong PC and disassembly for all DD/FD/CB/ED instructions |
| 3 | Reading memory can change the machine | `KiloCartExpansion.ReadCartridge` switches page on read; `SDCartExpansion.ReadCartridge` reads from its coprocessor | A memory window or disassembler would disturb the program |
| 4 | The run loop lives in `MainWindow.axaml.cs` | `RunEmulationLoop`, `_coreLock`, `InjectKey` with wall-clock delays | Cannot run without the window; typing is not repeatable |
| 5 | Build results never reach the emulator (solved for `yate` in phase 3; the window follows in phase 4) | `IEmulatorMemory` has no implementation; `CompileResult.DebugInfo` is not used by the host | No "build and run", no source-level debugging |
| 6 | No automated tests (solved in phase 0) | No test project in the solution | Engine changes are risky |

Also relevant: there are no breakpoints or save states, and history is two instructions deep.

**Safety:** the Avalonia port was not in git when this was written; phase 0 committed it.

## 3. What to borrow

**Licences.** YATE is GPL-3, and FreeTVC is GPL-3.0-or-later, so its code and data may be reused with attribution. It is C++, so in practice this means porting designs and reusing data files. Klive's own code is MIT, also compatible, but its `dev/research/tvc-software` folder has no usable licence and must not be copied.

### From FreeTVC, the closest match

FreeTVC already has nearly everything requested here, which makes it the best reference.

| Feature | Priority |
|---|---|
| One debugger shared by all front ends, with one paused/running state | Must |
| Breakpoints: execute, memory read/write, port in/out, interrupt, raster line; conditions, hit counts, log-only | Must |
| Bank-aware addresses such as `U2:1000` or `SYS:0405`, needed because of TVC paging | Must |
| Every run has a limit and reports why it stopped, so an LLM call cannot hang | Must |
| MCP tool set (run, step, memory, screenshot, screen text, type text...) | Must |
| TVC-aware disassembly and stepping: `RST 30h` is followed by a function byte, `RST 18h` by BASIC operations | Must |
| ROM symbols (about 340 names for BASIC 2.2) | Should |
| Save states, 60 s rewind, profiler, I/O log | Should |
| Video RAM clock stretching. I found none in YATE's core, so timing-critical code runs slightly fast | Should |
| Real tape signal (WAV/TTP) | Later |
| DeZog and GDB servers, for debugging from VS Code | Optional |

### From Klive IDE

Klive emulates the TVC 64K and 64K+ too. A file-name search found no MCP server, but its headless command line is a good model.

| Feature | Priority |
|---|---|
| `klive run`: stop conditions, typed keys, memory/register/screenshot output, JSON, distinct exit codes | Must |
| Running machine code by placing it in RAM and typing `C=USR(address)`, so `RET` returns to BASIC | Must |
| Source-level stepping, watches, call stack | Should |
| Unit tests for Z80 code, with coverage | Later |
| Reverse debugging: snapshots plus a replayed input log | Later |

### Keep as YATE's own strengths

GameBase browser, UPM and FAT12 disk editors, BASIC editor with live sync, SoundMagic, SoundQuartet, SDCart and the plug-in system. FreeTVC lists SoundQuartet and YATE's SDCart as not planned.

## 4. Target structure

```
Avalonia windows    yate CLI    MCP (stdio / local HTTP)
        \              |              /
         YATE.Automation: EmulatorSession, build, capture
                       |
         YATE.Core: machine + debugger engine
```

| Project | Content |
|---|---|
| `YATE.Core` (extended) | Resumable run loop, side-effect-free reads, `Debugger`, breakpoints, trace, symbols |
| `YATE.Automation` (new) | Uses `EmulatorSession` from `YATE.Core` (owns the machine and its thread), build service moved out of `IdeController`, keyboard typing by frame, screen and audio capture, MCP tools |
| `YATE.Cli` (new) | `yate run`, `yate build`, `yate mcp` |
| `YATE.Tests` (new) | Automated tests |

Rules: only the session thread touches the machine; `YATE.Core` uses no clock, threads or UI; nothing listens on the network unless switched on.

## 5. LLM interface

A typical session: `build` -> `load_program` -> `breakpoints` -> `run` -> `screenshot` / `registers` / `audio` -> edit source -> repeat.

| Tool | Purpose |
|---|---|
| `machine` | Info, model and ROM selection, pause, resume, reset, power cycle |
| `build` | Compile a project or source file; errors with file and line, symbols |
| `load_program` | CAS, binary at an address, cartridge, disk; optional start |
| `run` | For N frames or T-states, or until an address; returns the stop reason |
| `step` | Into, over, out; by instruction or source line |
| `breakpoints` | Add, list, remove, enable |
| `registers`, `memory`, `disassemble` | Read, write, search; bank-aware |
| `screenshot` | PNG, plus video mode, palette and what changed since the last one |
| `screen_text` | The 64 x 24 text screen as characters |
| `video` | Records picture and sound into an MP4 file, in the machine's time |
| `type_text`, `press_keys`, `joystick` | Input timed by emulated frames |
| `audio` | See below |
| `trace`, `io_state`, `symbols` | Recent instructions, chip state, names |
| `snapshot` | Save and restore (phase 6) |

**Screen.** The displayed frame has doubled, dimmed scanlines. The LLM should get a clean 640 x 288 image instead: smaller and easier to read.

**Audio.** Many models cannot listen to sound, so a WAV alone is not enough. `audio` returns:
1. a WAV file, and MCP audio content for models that accept it;
2. a text analysis: silence or sound, loudness, and a note list with time, pitch and length;
3. a spectrogram PNG for models with vision;
4. the log of sound-register writes, which is the most exact view for debugging a player.

**Connection.** The headless program uses stdio, which any MCP client can start. The GUI offers local HTTP on 127.0.0.1 with a token, off by default, so you can watch the LLM work in the visible emulator. The official .NET package is `ModelContextProtocol` (2.5.0 on NuGet).

**Safety.** File access is limited to folders you allow. Building runs a project's pre/post-build shell commands, so these stay disabled for LLM calls unless you allow them.

**Knowledge.** `TVCskill.md` is offered to the model through MCP, extended with ROM calls and the memory map.

## 6. Phases

Each phase ends with a working emulator and a check that proves it.

### Phase 0: Safety net (done 2026-12-21)
- Commit the current port. Add `YATE.Tests`.
- Tests: boot of all ROM versions, typing, frame and audio hashes, and a Z80 instruction test (ZEXDOC).
- **Done when:** the tests pass on the unchanged emulator.
- Result: branch `avalonia-port`, project `YATE.Tests`. The Z80 passes ZEXDOC and ZEXALL completely. Problems 1 and 2 have skipped tests, which phase 1 switches on.

### Phase 1: Engine foundation (done 2026-12-21)
- Make the frame loop resumable at any instruction; stepping and running share it (fixes 1).
- Whole-instruction steps (fixes 2). Side-effect-free `Peek` for memory and cards (fixes 3).
- Move the run loop into `EmulatorSession`; the main window uses it (fixes 4).
- **Done when:** a program that is stepped and one that is run reach identical memory, frame and audio, and the GUI behaves as before.
- Result: problems 1 to 4 are fixed. `EmulatorSession` is in `YATE.Core`, not in `YATE.Automation`, because the main window uses it too. Added on request: fast boot (`PortableTvcFastBoot`), which takes a cold machine to the BASIC prompt in about 0.1 s without a key.

### Phase 2: Debugger engine (done 2026-12-21)
- All breakpoint types, conditions, bank-aware addresses, step over/out, run to address, trace, symbols, TVC-aware disassembly.
- **Done when:** each breakpoint type is tested, and speed without breakpoints drops by less than 5 %.
- Result: `YATE.Core/Emulation/Debugging`, reached through `EmulatorSession.Debugger`. Speed without breakpoints is unchanged (median +1 %, within the noise). ROM symbols and system call names come from FreeTVC; SYS 2.1 gets names only for the parts it shares with 2.2, and the Russian 1.2 only for an extension ROM that is recognised.
- Rules worth knowing: breakpoints do not apply while a fast boot skips the logo; a run always leaves the breakpoint it stands on; memory and port breakpoints stop after the instruction that made the access; a banked breakpoint works wherever its bank is paged in. The debugger windows are phase 4, so breakpoints cannot be set in the GUI yet.

### Phase 3: Command line and MCP (first LLM milestone) (done 2026-12-21)
- `yate run/build/mcp`, all section 5 tools except snapshots; the build service without UI (fixes 5).
- **Done when:** an LLM, using only the tools, writes a program, fixes a compile error, finds a planted bug with a breakpoint, and confirms the picture and a melody.
- **Result:** done with a model that had only the tools and the guide; `YATE.Tests/McpTests.cs` repeats such a session with the real assembler, including the compile error. Use and setup: `YATE.Cli/README.md`.
- **Fixed on the way:** sound of a whole frame was lost when the last instruction of the frame reached into the next; ports 04h-07h kept their last value under the wrong key; many errors in `TVCskill.md` (key matrix, paging, system calls, examples). Its chapters 6 to 22 were not checked completely.
- **Left open:** expansion cards in `yate`; tones are up to 0.8 % sharp, because the sound counter wraps at 4095 instead of 4096; `Resources/DefaultKeyMapping.txt` maps Tab (fire) to the same bit as joystick down.

### Phase 4: Debugger windows (done 2026-12-21)
- Windows > Debugger: two disassemblies, three memory views, breakpoints, call stack, watches, symbols, and an LST listing (as in the WPF version, now for sjasmplus and sjasm). They share a dock below the display, can float, and keep their state.
- Disassembly, listing and memory show what the CPU sees, any bank, or any page of a cartridge or card, paged in or not. A breakpoint can belong to one page.
- Editor: breakpoints in the margin that move with the text, and the line that is executed next.
- Keys: F5 continue (or build and run), Ctrl+F5 build and run, Shift+F5 stop, F9 breakpoint, F10 over, F11 into, Shift+F11 out, Ctrl+F10 run to the caret; Config > Keyboard Shortcuts changes them. Steps go by source line, or by instruction while the disassembly or listing has the focus.
- **Done when:** an assembly project can be debugged at source level entirely in the GUI.
- **Fixed on the way:** keys typed in a tool window went to the TVC while the display was in front; a key held while another window came up stayed pressed in the TVC; closing the main window did not end the program while a window floated.
- **Left open:** the call stack is a guess from return addresses on the stack; breakpoints are not saved with the project; source level needs sjasmplus (other compilers have the LST view).

### Phase 5: LLM in the visible emulator (done 2026-12-21)
- Windows > Debugger > Language Model has the switch (off by default), port, folder, token, permission for project commands, and the list of calls. Two buttons copy the setup for Claude Code and other clients. The emulator listens on 127.0.0.1 only, and every request needs the token.
- The same tools as in `yate mcp`, on the machine in the window, in real time with picture and sound. After a call the machine goes on if it was running before. The user's Stop ends a model's run.
- "Pause model", in the window and in the toolbar, ends the current call and refuses new ones until "Resume model".
- A model cannot replace a file that the user has open with unsaved changes, cannot choose the ROM or model of the machine, and gets no access while the setup dialog is open.
- **Done when:** you and an LLM can use the same running machine without conflicts.
- **Fixed on the way:** the clock rate shown after a reset was nonsense.
- **Left open:** a timed run takes real time, so long tests are quicker with `yate mcp`; the token is stored as plain text in the user's settings file; a build started by a model does not see unsaved text in the editor.

### Phase 6: Advanced features (done 2026-12-21)
- Save states first, then rewind and reverse stepping, profiler, video RAM clock stretching, real tape signal; optionally DeZog.
- Save states need every chip and card to store its state, so they start with the base machine and grow card by card.
- **States:** `.tvcstate` files hold the base machine and all cards: HBM, KiloCart, MegaCart, MultiCart, HBE, HBF, HBS, HBU, Mux8, NanoSD, SDCart, GameCard, SoundMagic, SoundQuartet, SAA1099 and TVC256k. A new card without state support is refused by name, and going back is not possible while it is in use. A state holds only a checksum of the ROMs, a cartridge's flash and the tape, not their content. A card has to be in the same slot.
- **Disks and SD cards in states:** disk images and the files in SD card, USB and flash folders are not in a state and are not checked, like a disk that stays in the drive. A state knows which files are open and where; they are looked up in the folder that is set now. If the files have changed, the program sees the new ones, although it may remember an old directory. The PSRAM drive and a mounted disk image of the TVC256k are in its memory, so they are in the state.
- **Input from the host:** everything a card gets from files, disks, mice and joysticks goes through `PortableTvcHostInput`, and the history records it. Going back never writes to a file or disk again and never undoes what was written. In the past a program gets the same data as before; when the machine runs on from there, it uses the files as they are now. A file that was being written is cut to the length it had when the program writes on.
- **Not in a state:** mouse movement and button changes that the program has not read yet, and the choice of the TVC256k's USB device. The serial line's bytes and its connection go through `PortableTvcHostInput`, so going back replays them without sending anything twice.
- **Going back:** a snapshot every half second and a log of the keys, for the last 60 seconds (about 17 MB, no measurable loss of speed; at most 256 MB, then the history gets shorter, for example with a large TVC256k memory or many file reads). Step back, run back to a breakpoint or watchpoint, and go back 5 seconds are in the window; the models have `go_back`.
- **Profiler:** time by routine (also C functions), source line, BASIC line (interpreted with BASIC 1.2, or compiled) or instruction, itself and with everything called, with the callers and callees of a routine; in the window and beside the lines of the editors, `yate run --profile` and the `profile` tool. It follows CALL, RST, returns and interrupts by the stack, so returns that skip data or drop a level are right.
- **Clock stretching:** a setting, off by default. The waits follow FreeTVC's and ep128emu's description; they are not compared with a real TVC yet.
- **Tape:** the ROM's own routines load CAS, TTP and WAV files and record to WAV, in emulated time. The sound generator's interrupt now comes at the exact instruction, not at the end of a scanline, because the ROM times the tape with it.
- **CAS files:** the assembler's CAS files had a wrong type byte, so a real TVC would have answered "Bad file". Fixed.
- **Port log:** every IN and OUT with its time, raster position, instruction and meaning, in the window and in the `port_log` tool.
- **Memory pictures:** any memory drawn in any graphics mode and width, for hidden video pages and sprites, in the Video Memory window and the `memory_picture` tool.
- **Cards from FreeTVC:** three that YATE did not have, all with states.
  - *SD Dual*: each socket takes a card image or a folder of the host, which the cartridge sees as a FAT16 card. New and changed files go back into the folder; nothing is ever deleted there. YATE carries the author's firmware of 2022.11.09 (`vtdos_cr.bin`, CRC-32 F758C797), like the other cards' ROMs; another ROM file can be chosen in Setup. The firmware states no licence and contains Videoton's VT-DOS (FreeTVC downloads it instead of keeping it).
  - *SID*: a 6581 or an 8580 at E0h-F8h, at any clock from 100 kHz to 4 MHz (a PAL Commodore 64's, 985 248 Hz, by default, as in WinTVC and FreeTVC), chosen on the card's Config page. As reSID 0.16 has them: the 6581's voice and mixer DC (a volume write clicks, and plays samples), the 8580's nearly straight filter curve, the chip's output stage (16 kHz low-pass, 16 Hz high-pass) with reSID's headroom, and the data bus fading after 1D00h chip clocks on a 6581 and A2000h on an 8580. A state needs the same chip and clock. Still not emulated: the combined waveforms of either chip (they are an AND here) and the 8580's one-clock write delay. The TVC256k++'s vSID is unchanged.
  - *2dfx*: a C# version of the author's own emulator (MIT), without the built-in demos (C0h-DFh); the firmware page (8Eh) shows only the logo. Not compared with a real card or, pixel by pixel, with the original emulator.
- **Fast start with a cartridge:** if the cartridge only sets itself up and lets BASIC start, the fast start goes on to the prompt.
- **Serial line (HBS):** the 8251A counts the sound generator's TXRXCLK, so characters take their real time at the ROM's baud rates; flow control by RTS, overrun and the state of a character on its way are emulated. The cable goes to nothing, to YATE (text and files sent in, a capture file, the last 64 KiB shown in the HBS pane), to a program over TCP, port 6585 (YATE waits for it, on 127.0.0.1 unless other computers are allowed, or connects to a computer by its name or address and goes on trying every second) or to a serial port of the computer (System.IO.Ports), which takes over the TVC's speed, format and RTS and gives DSR. Format 3 of the state keeps the timing. Left out: the line in `yate` and the monitor.
- **Parallel interface (HBU):** Videoton's card after its manual (210-07584-11): an 8255A at X0h-X3h, the 8 bit input port at X4h and the ready bits of two devices at X8h, with the inverters of the connector. Windows > Expansions > HBU shows the registers and the level and number of every signal pin; nothing can be plugged in and the inputs cannot be changed. Assumed, as the manual does not tell: open inputs are 1 (so the devices are not ready), port 5Ah gives 11 for the card, and the input port is not inverted. Left out: modes 1 and 2 of the 8255A, which the card's wiring does not support, and the pins LSO and OAO, whose drive the manual does not give.
- **8 line multiplexer (Mux8):** Videoton's card after its manual (210-07696-11): the serial card's 8251A, the line to receive from at X4h and the lines not to send to at X8h; DSR is on while every line that is sent to is ready. Each line goes to nothing, YATE, a TCP peer (port 6585 and up, as with the serial card) or a serial port of the computer (System.IO.Ports), which takes over the TVC's speed, format and RTS and gives CTS and DSR. Windows > Expansions > Multiplexer shows the lines. Assumed: an unplugged line is not ready, CTS is always on, a reset clears both registers, and a character is lost for a line that is switched while it is sent.
- **C programs (SDCC, z88dk):** their debug files give source lines and symbols, as FreeTVC reads them: SDCC's `.noi`, `.cdb` and `.map` (`C$file$line` C lines, `A$module$line` lines of the generated assembly, `G$`/`F…$` names) and z88dk's map (`__C_LINE_`, `__ASM_LINE_`, `addr`/`const` names). A line lasts until the next mark of its file, at most 256 bytes; C lines win over assembly. They load with `--debug-info` in `yate`, `debug_info` in `load_program`, `ll` in the monitor (which also gains `lstep`/`lnext`) and Debug > Load Debug Information. Left out: locals, types and the call frames of the CDB file.
- **TV pictures:** View > Picture > PAL TV and Black and White TV decode the TVC's TV signal as FreeTVC models it, on the graphics card, once per frame: Y, U and V on the 4.43 MHz subcarrier, a colour set's chroma low-pass, chroma trap and delay line (brightness and colour bandwidth, saturation, hue error in the Picture dialog), a black and white set's dots of the subcarrier; then the CRT's tube. The switch at the back of the TVC (Setup) takes the colour off the TV output and is read at port 59h bit 6. Without a graphics card the TVs show scan lines, grey for black and white. Screenshots stay the machine's pixels.
- **Debugger views, as FreeTVC has them:** a History window (the last 65 536 instructions while Record is on, with the registers each changed, interrupts marked, a filter; double-click shows the code), the registers changed since the last stop marked in the Registers window, Heat in the memory windows (the bytes executed red, read green, written magenta in the last 50 frames, by bank), and Debug > Mark Ports on the Picture (each OUT, IN and interrupt of the last frame where the beam was, an interrupt by the cursor yellow, by the sound orange, by a card magenta and named in the tip, the frame being drawn hollow, a tip on pointing). The MCP `trace` tool tells the changed registers too. Each of them makes the machine run instruction by instruction, so they are off until switched on.
- **WinTVC snapshots (.tvs):** opened like a state (File > Load State, a dropped file, recent files, `yate run`, the `state` tool), read as FreeTVC reads them: the machine is switched off and on with its own model, ROM and cards, then takes the Z80, the 64 KiB of RAM, the shown video bank (and the next on a 64k+; WinTVC does not save the other two), the last value written to each port, replayed in WinTVC's order, and the 6845's registers. Not taken: the beam's position, a pending interrupt, cards, disks. Checked only against files made from the layout, as there is no WinTVC snapshot here.
- **Video recording:** MP4 (H.264, AAC) of the machine's pixels at 4:3, 1536 × 1152, in the machine's time, as FreeTVC records: `yate run --video`, View > Record Video, the `video` tool. ffmpeg when it is found (FreeTVC's way), otherwise Windows' own encoders through Media Foundation, so Windows needs nothing installed; Linux and macOS need ffmpeg. Only the lines that changed are converted, in integers, so that a debug build keeps up as well; if an encoder is too slow, a machine in real time keeps its speed and the video repeats pictures.
- **Remote debugging:** the text monitor (VICE's commands), a GDB stub and a DZRP server for DeZog, as in FreeTVC, in the window (Windows > Debugger > Remote Debugging) and in `yate debug`. They share one hold state with the window and the language model; a command first stops the machine. Tried with test clients over TCP, not yet with a real gdb for the Z80, DeZog, Ghidra or IDA. Left out: DeZog's TVC banks, which need FreeTVC's patch of DeZog.
- **New card and cartridge images, as in FreeTVC:**
  - *SD Dual*: each socket's menu has New Empty Card Image... (64 MB, one FAT16 partition, put in at once) and Save Card as Image... (the card as the TVC sees it, a folder card too, with what has not reached the folder yet).
  - *MultiCart*: New Image... on the card's Config page builds a 1 MB image of both flash chips from CAS files and cartridges (in the order of their names), with the menu firmware 2.1.14 in English, Hungarian or Spanish, laid out as the author's ROM builder does, and makes it ROM1. A 1 MB file as ROM1 with no ROM2 now holds both chips, and changes go back into it. The firmware is built in (Sandor Vass, BSD-style licence, shown on the About page).
- **Tape Files, a container for tapes (TVCTape, by Laszlo Arvai, BSD licence):** Windows > Tools > Tape Files. Programs come from WAV recordings (1 to 32 bits, any rate, stereo mixed), from the audio input while a tape plays (SDL capture, with a level meter), from CAS and TTP files, or from what the TVC saved on the tape deck's empty tape. TVCTape's decoder is ported: a 1-3 kHz band-pass (Strong FIR for files, Fast IIR for the input), the level control that sees 64 samples ahead, and the demodulator that follows the tape's speed. A program whose checksums do not match is kept and shown in red; one cut short is filled with zeroes. The list shows name (which can be changed, with the TVC's accented letters), type, length, autostart, copy protection, checksum and where it begins. The selected programs, or all, are saved as CAS files into a folder (a damaged one gets a ! as TVCTape gives it), exported together as a WAV or TTP file, or put in the tape deck for LOAD. On TVCTape's own test recordings the data is the same, byte for byte, as TVCTape's; the CAS header is also TVCTape's, but the program header and copy protection are kept from the tape where TVCTape writes its own. YATE now also reads TVCTape's TTP files, which have zeroes for checksums.
- **Picture of the keyboard:** Emulation > Keyboard > Show Keyboard opens the TVC's keyboard with the PC keys that press each key in the layout in use, also in one of the user's own. Keys nothing presses are faint, pressed ones light up, and pointing at a key lists every way to press it. On Windows the PC keys have the names of the current keyboard language; elsewhere those of a US keyboard. Keys typed while the window has the focus go to the TVC. Its place and whether it is open are kept.
- **Keyboard ghosting with the joysticks:** the matrix has no diodes, and YATE already showed three held keys at the corners of a rectangle as four. Like FreeTVC, the joysticks on rows 8 and 9 now take part too: a direction joins its row and column the way a key does.
- **SingleStepTests/z80:** the CPU against the 97 files FreeTVC runs (97 000 single instructions: registers with WZ, R and Q, memory, ports, T-states), skipped without `YATE_SST_DIR`. They found what FreeTVC found in its own core, and it is fixed the same way: the Q register (SCF and CCF take bits 3 and 5 from `(Q ^ F) | A`; states now keep Q), and the flags of a block instruction that repeats (bits 3 and 5 from PC; INIR, INDR, OTIR and OTDR also H, P/V and WZ). One difference is kept: YATE leaves PC on a HALT, where the tests have the next address. ZEXDOC and ZEXALL still pass. The whole set (1 604 files, 1.37 GB) has not been run.
- **Trace breakpoints, `cond` and `ignore`, as in FreeTVC's monitor:** `trace [kind] start [end] [if condition]` (`tr`) adds a breakpoint that only writes each hit, what, where, from which instruction and when, and lets the machine run on; the monitor prints them as `Trace` lines while it runs and before a stop (32 at a time). `condition n [if] [expression]` (`cond`) gives a breakpoint another condition or none; `ignore n [count]` passes over its next hits, counted from now. The same in MCP's `breakpoints` (`trace`, the `condition` and `ignore` actions) and a Trace box in the Breakpoints window, whose log shows the lines.

## 7. Risks and open points

| Point | Handling |
|---|---|
| Expansion plug-ins mix emulation and Avalonia code in one DLL | KiloCart, MultiCart and SDCart work without a window in the tests. `yate` does not offer cards yet; that needs a way to choose and configure them |
| sjasmplus is not on this machine's PATH | `yate` takes it from `--sjasmplus` or the environment variable `YATE_SJASMPLUS` |
| sjasmplus may write line information only when the source uses `DEVICE`. The project template has none, and without that data the load address falls back to 0 | Confirmed with sjasmplus 1.24.1. Solved: the plug-in passes a `DEVICE` line before the source, and takes the load addresses from the assembler's HEX output |
| Clock stretching changes timing for all programs | Make it a setting, and compare with known-good results before making it the default |
| `MainWindow.axaml.cs` is 3,658 lines | Move code out only where a phase needs it |

## 8. Assumed choices

1. Avalonia only; no new work in the WPF version.
2. LLM access before the debugger windows.
3. sjasmplus is the first compiler; others come through the existing plug-in interface.
4. Windows and Linux both supported, as in `MIGRATION_ROADMAP.md`.
