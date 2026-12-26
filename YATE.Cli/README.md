# yate

The emulator without a window: for scripts, and for language models through the Model Context Protocol (MCP).

```powershell
dotnet build YATE.Cli -c Release
```

Assembling needs [sjasmplus](https://github.com/z00m128/sjasmplus) (tested with 1.24.1). Give its path with `--sjasmplus`, in the environment variable `YATE_SJASMPLUS`, or have it on the PATH.

## Commands

```powershell
yate build game.asm
yate run game.asm --frames 500 --screenshot game.png --wav game.wav --notes
yate run game.asm --until gameover --frames 3000
yate run game.wav --save-state game.tvcstate
yate run game.tvcstate --frames 500 --profile
yate run game.asm --frames 500 --profile-by line --profile-order total
yate run game.tvs --frames 500 --screenshot game.png
yate mcp --folder D:\Projects\MyGame
yate debug game.asm --gdb --dezog --monitor
```

`yate --help` lists all options. Exit codes: 0 done, 1 build failed, 2 wrong usage, 3 cannot load or run, 4 `--until` not reached, so `run` can be used as a test in scripts.

A program finds its other parts beside its file, also inside the same ZIP file or disk image. With `--cassette <folder>` LOAD and SAVE use the CAS files of that folder.

The emulator runs as fast as it can, and the same input always gives the same result.

## Where the time goes

`--profile` prints the routines that took the most time, after a run. The time begins with the first instruction of an assembled program, or with RUN.

| Option | |
|---|---|
| `--profile-by routine\|line\|basic\|instruction` | What to add up. `line` needs the debug information of the program (its own build, or `--debug-info` for C); `basic` needs `--rom 1.2` |
| `--profile-order self\|total` | Sort by the time of the place itself, or with everything it has called |
| `--profile-calls <routine>` | Who calls a routine and what it calls |
| `--profile-csv <file>` | Save everything as a table |

```text
   Self  Total  Self T-states      Calls  T per call (longest)  Where
  45.3%  45.3%       6246080      20960           298 (298)          multiply  (U0:1A48)
  37.3% 100.0%       5147584          0                              main  (U0:1A00)
   9.8%  55.1%       1355850        655         11606 (11606)        draw  (U0:1A39)
```

Interrupts are counted for themselves. A routine that calls itself counts once in its total. A BASIC line's total has the time of its GOSUBs. After more than 20 000 different ways through the calls new ones are not followed; the report says so, and the totals are then too small.

## Videos

`yate run game.cas --frames 1500 --video game.mp4` records the run as an MP4 file (H.264 and AAC) that plays in browsers, players and on video sites. It is in the machine's time, so its speed is right however fast `yate` runs. The picture is the machine's pixels at the TV's 4:3 aspect, 1536 × 1152 (every line four times), without the window's picture styles. In the window it is View > Record Video (Ctrl+F12), into the Videos folder; for a language model the `video` tool.

YATE encodes with ffmpeg when it finds one: `--ffmpeg <file>`, the `YATE_FFMPEG` variable, `ffmpeg` beside YATE or in its `ffmpeg` folder, then the PATH. Otherwise, on Windows, it uses Windows' own encoders, which need nothing installed but make larger files (16 Mbit/s). On Linux and macOS install ffmpeg (`apt install ffmpeg`, `brew install ffmpeg`). `--encoder ffmpeg|windows` chooses one. If ffmpeg fails, its messages stay in `game.mp4.ffmpeg.log`.

## With a language model

`yate mcp` is started by the MCP client and talks to it over standard input and output. For Claude Code:

```powershell
claude mcp add yate -- C:\path\to\yate.exe mcp --folder D:\Projects\MyGame --sjasmplus C:\path\to\sjasmplus.exe
```

Other clients take the same program and arguments in their own configuration.

To watch a model work, or to use the machine together, let it use the emulator with the window instead: Windows > Debugger > Language Model. There everything runs in real time.

| Tool | Purpose |
|---|---|
| `build`, `load_program` | Assemble a source or project; load and start it, or a CAS, BASIC, binary or cartridge file |
| `run`, `step`, `breakpoints`, `trace` | Debug by address, symbol or source line |
| `registers`, `memory`, `disassemble`, `symbols`, `io_state` | Look inside, and change registers and RAM |
| `screenshot`, `screen_text`, `audio` | What a person would see and hear; notes and a spectrogram for models that cannot listen |
| `go_back`, `state` | Undo instructions or time, find the last write to an address; save and load the whole machine, load WinTVC's snapshots |
| `profile` | Where the time goes, by routine, source line, BASIC line or instruction; who calls whom |
| `memory_picture` | Memory as graphics: hidden video pages, sprites, character sets |
| `port_log` | Every IN and OUT with its time, raster position and meaning |
| `video` | Record the picture and sound into an MP4 file for people to watch |
| `tape` | The tape recorder with the real signal, from CAS, TTP and WAV files |
| `type_text`, `press_keys`, `joystick` | Input, timed in emulated frames |
| `machine`, `guide` | Power, ROM, model; the programming guide `TVCskill.md` |

## With a debugger

`yate debug` runs the machine in real time, without a window, and waits for debuggers on 127.0.0.1. The same servers are in the window, under Windows > Debugger > Remote Debugging.

| Option | Server | Port | Clients |
|---|---|---|---|
| `--monitor` | Text monitor with VICE's commands (`help` lists them) | 6580 | telnet, netcat, PuTTY (raw) |
| `--gdb` | GDB remote serial protocol | 6583 | gdb built for z80, DeZog's `gdb` remote, Ghidra, IDA |
| `--dezog` | DZRP 2.2 | 6582 | DeZog's `dzrp` remote (DeZog 3.8 or later) |

- `--monitor-port`, `--gdb-port`, `--dezog-port` choose other ports; 0 takes a free one. `--commands <file>` runs monitor commands first; `--console` reads them from the keyboard. `quit [code]` in the monitor ends the program.
- A program (`.asm`, `.yateproj`, `.bin`) waits at its first instruction; anything else runs.
- A command of the monitor stops the machine, as in VICE. Numbers are hex; `#10` is decimal; `BANK:offset` reads a bank wherever it is (`m VID0:0000`).
- `trace` (`tr`) adds a breakpoint that reports without stopping: each hit comes as a `Trace` line while the machine runs, for example `Trace #1 out 00 = 12, from C446, clock 39119022`. `cond n [if] expression` changes a breakpoint's condition (none clears it); `ignore n [count]` lets it pass over its next hits.
- gdb: `target remote 127.0.0.1:6583`. Addresses from 10000h up are banks: `(bank + 1) << 16 | offset`, with the banks in this order: SYS, EXT, CART, U0-U3, VID0-VID3, CARD0-CARD3. gdb itself cuts addresses to 16 bits, so use `monitor m U2:1000` there. `monitor <command>` runs a monitor command.
- DeZog: `"remoteType": "dzrp", "dzrp": { "hostname": "127.0.0.1", "port": 6582 }`. DeZog accepts only ZX Spectrum memory models, so the TVC is a ZX48K seen flat: 0000h-3FFFh and 4000h-FFFFh with whatever is paged in. Use `DEVICE ZXSPECTRUM48` in sjasmplus sources.
- The servers need no password: any program on this computer can connect, and through the monitor read and write your files. They take no connections from other computers, and they close a connection that starts like a web request.
- One gdb or DeZog client at a time. When it disconnects, its breakpoints go and the machine runs on.

### Programs written in C

`--debug-info <file>` takes the source lines and symbols of a program built elsewhere, with `yate run` and `yate debug`:

| Compiler | File | Made with |
|---|---|---|
| SDCC | `.noi`, `.cdb` or `.map` | `--debug` |
| z88dk | `.map` | `-debug -m` (zcc or z80asm) |
| sjasmplus | listing | `--lst` |

```
yate debug game.bin --address 6000 --debug-info game.noi --monitor
```

The monitor's `lstep` and `lnext` step by C lines, `ll "file"` loads a debug file later, and every stop shows the source line. MCP's `load_program` takes the file as `debug_info`; in the window it is Debug > Load Debug Information. Names of files in a debug file are taken from its folder. Locals and variables in registers are not read.

### Safety

- Tools read and write only in the folders given with `--folder` (default: the current folder).
- Build commands of a project, its own assembler path and arguments, and assembler directives that start programs or write files are refused. On Windows the assembler also runs in a job object that cannot start other programs. `--allow-commands` lifts all of this.
- This is not a sandbox: a source can still make the assembler read any file with `INCLUDE` or `INCBIN`. Use a separate user account or a container for models or sources you do not trust.

### Not yet

Not tried with a real gdb for the Z80, DeZog, Ghidra or IDA; only with test clients that speak the protocols.

Expansion cards and disk images.
