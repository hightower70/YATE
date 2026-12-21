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
yate mcp --folder D:\Projects\MyGame
```

`yate --help` lists all options. Exit codes: 0 done, 1 build failed, 2 wrong usage, 3 cannot load or run, 4 `--until` not reached, so `run` can be used as a test in scripts.

A program finds its other parts beside its file, also inside the same ZIP file or disk image. With `--cassette <folder>` LOAD and SAVE use the CAS files of that folder.

The emulator runs as fast as it can, and the same input always gives the same result.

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
| `go_back`, `state` | Undo instructions or time, find the last write to an address; save and load the whole machine |
| `profile` | Where the time goes, by routine, source line or instruction |
| `memory_picture` | Memory as graphics: hidden video pages, sprites, character sets |
| `port_log` | Every IN and OUT with its time, raster position and meaning |
| `tape` | The tape recorder with the real signal, from CAS, TTP and WAV files |
| `type_text`, `press_keys`, `joystick` | Input, timed in emulated frames |
| `machine`, `guide` | Power, ROM, model; the programming guide `TVCskill.md` |

### Safety

- Tools read and write only in the folders given with `--folder` (default: the current folder).
- Build commands of a project, its own assembler path and arguments, and assembler directives that start programs or write files are refused. On Windows the assembler also runs in a job object that cannot start other programs. `--allow-commands` lifts all of this.
- This is not a sandbox: a source can still make the assembler read any file with `INCLUDE` or `INCBIN`. Use a separate user account or a container for models or sources you do not trust.

### Not yet

Expansion cards and disk images.
