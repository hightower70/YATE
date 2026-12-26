# YATE – Yet Another TVC Emulator

YATE turns your PC into a **Videoton TV Computer (TVC)**, the Hungarian home computer of the eighties: a Z80 machine with 32 or 64 KB of memory, colour graphics and BASIC built in. It loads programs from tape, disk, cartridge and SD card files, emulates many expansion cards, and has tools for people who write programs for the TVC: editors, a debugger, and a profiler that shows which part of a program is slow.

![YATE's window with a BASIC program that draws coloured lines](docs/images/main-window.png)

This is the user's manual.

- [Installing](#installing)
- [First steps](#first-steps)
- [Loading programs](#loading-programs)
- [Keyboard and joystick](#keyboard-and-joystick)
- [Saving your game](#saving-your-game)
- [Picture and sound](#picture-and-sound)
- [Choosing the computer](#choosing-the-computer)
- [Cartridges and expansion cards](#cartridges-and-expansion-cards)
- [Disks and SD cards](#disks-and-sd-cards)
- [Real tapes](#real-tapes)
- [Connecting TVCs together](#connecting-tvcs-together)
- [Writing programs](#writing-programs)
- [Finding errors: the debugger](#finding-errors-the-debugger)
  - [Finding what is slow: the profiler](#finding-what-is-slow-the-profiler)
- [Shortcut keys](#shortcut-keys)
- [Where YATE keeps its files](#where-yate-keeps-its-files)
- [If something does not work](#if-something-does-not-work)

## Installing

There is no ready-made download of this version yet. The one on the Releases page (v0.1) is from 2022 and does not have most of what is described here. To make the program from its source:

1. Install the [.NET 10 SDK](https://dotnet.microsoft.com/download) and [Git](https://git-scm.com/downloads).
2. Open a terminal and type:

   ```
   git clone https://github.com/hightower70/YATE.git
   cd YATE
   dotnet run --project YATE.AvaloniaHost -c Release
   ```

The first start takes longer, because the program is built and its parts are downloaded. After that you can start the program directly: `YATE.AvaloniaHost.exe` in the folder `YATE.AvaloniaHost\bin\Release\net10.0`.

YATE is made and tested on Windows. It uses only parts that exist for Linux and macOS as well, but it has had little or no testing there.

The TVC's ROMs are built in. You do not have to find any.

## First steps

The TVC starts as soon as the window opens. After a moment it says `ok` and waits for you. Click on the picture and type:

```
PRINT "HELLO"
```

Press Enter, and the TVC answers.

A BASIC program has line numbers. This is the one in the picture above; type it in, then type `RUN`:

```
10 GRAPHICS 16
20 SET BORDER 0:SET PAPER 0:CLS
30 C=0
40 FOR I=0 TO 48
50 C=C+1:IF C=16 THEN C=1
60 SET INK C
70 PLOT 512,620;I*21,60
80 PLOT 512,620;I*21,940
90 NEXT I
100 SET INK 15
110 PRINT AT 11,5:"VIDEOTON"
120 PRINT AT 13,3:"TV COMPUTER"
130 GOTO 130
```

It draws until you stop it with **Ctrl+Esc** or **Pause**, the TVC's way to break a program. If Windows opens its Start menu instead, use Pause, or turn on *Enable Ctrl-ESC Capture* in Config > TVC Setup > Emulator > Input.

- **Emulation > Reset** switches the TVC off and on.
- **Emulation > Start / Stop** freezes it and lets it go on.
- **View > Full Screen** (Alt+Enter) fills the screen. The same keys bring the window back.
- **View > Toolbars** has buttons for the commands you use most.
- The windows on the right, such as Timing, can be closed, moved, or made to float. The **Windows** menu brings them back.

## Loading programs

The easiest way: **drag the file onto YATE's window.** The TVC is switched on fresh, and the program loads and starts.

| File | What it is |
|---|---|
| `.cas` | A program, as most TVC collections have them |
| `.zip` | A ZIP file with a program in it |
| `.dsk`, `.img` | A disk image; its program is started |
| `.bas`, `.txt` | A BASIC program as text |
| `.wav`, `.ttp` | A tape. It is played as on the real machine |
| `.crt`, `.rom`, `.bin` | A cartridge |
| `.tvcstate` | A state saved by YATE; the TVC goes on where it was |
| `.tvs` | A snapshot of the WinTVC emulator |

The last ten files are in **File > Recent Programs**.

### LOAD and SAVE

If you want `LOAD` and `SAVE` to work as on a real TVC, there are two ways:

- **A folder instead of the tape:** Emulation > Tape > *Use a Folder for LOAD and SAVE*. `SAVE "GAME"` then writes a CAS file into that folder, and `LOAD "GAME"` reads it, at once. It works while no tape is inserted.
- **A tape:** Emulation > Tape > *Insert* takes a CAS, TTP or WAV file. Then type `LOAD`; the tape starts by itself. To save, choose *Record on an Empty Tape*, type `SAVE "GAME"`, then choose *Save Recording* to keep it.

A tape takes as long as it did in 1986. With *Full Speed While Loading* in the same menu, YATE runs as fast as it can until the program is in.

### GameBase

If you have a TVC GameBase collection, set its folder and its MDB file in Config > TVC Setup > Emulator > Gamebase. File > Load from GameBase then lists the games.

## Keyboard and joystick

The TVC has a Hungarian keyboard, and YATE has two ways to use yours. Switch between them with **Shift+F7**:

- **By character, for typing:** you press the key for the character you want, wherever it is on your keyboard.
- **By position, for games:** each key is where it was on the TVC, and any keys can be held together.

**Emulation > Keyboard > Show Keyboard** opens a picture of the TVC's keyboard with your own keys in blue:

![The TVC's keyboard, each key marked with the PC key that presses it](docs/images/keyboard.png)

The keys that are hard to guess:

| TVC | PC |
|---|---|
| DEL | Backspace |
| INS | Insert |
| LOCK | Caps Lock |
| ESC | Esc or Home |
| Break (CTRL+ESC) | Pause, Ctrl+Esc or Ctrl+Home |
| Joystick | Arrow keys |
| Joystick fire | Tab; in the layout for games also the right Ctrl |

**Game controllers** are set in Config > TVC Setup > Emulator > Input, where each of the TVC's two joysticks gets a controller and the axis or button for each direction.

To make a layout of your own, choose Emulation > Keyboard > *Own Layouts: Open the Folder*. Change one of the text files there, and it appears in the *Layout* menu.

## Saving your game

You can save at any moment, whether the game knows how to save or not:

- **F6** saves, and asks for a name.
- **Shift+F6** loads the newest save of the program that is running.
- **Emulation > Saved Games** lists them all.
- **Ctrl+F9** goes back 5 seconds. Press it again to go further back, up to a minute.

*Save State* and *Load State* do the same with a file that you choose. Files on disks and SD cards are not part of a save: they stay as they are now.

## Picture and sound

**View > Picture** chooses how the picture looks. **Shift+F12** goes through the styles:

- **Sharp:** clean pixels.
- **Scan Lines:** with the dark lines of a TV.
- **CRT TV:** a colour picture tube.
- **PAL TV:** a colour TV on the aerial socket, with its soft colours.
- **Black and White TV:** what many people really had.

![The same picture sharp on the left and as on a picture tube on the right](docs/images/picture-styles.png)

*Adjust* in the same menu changes the details of each style.

- **F12** saves a screenshot into the `YATE` folder of your Pictures.
- **Ctrl+F12** starts recording a video with sound, and the same keys stop it. It is an MP4 file. Windows needs nothing else for it; on Linux and macOS install ffmpeg.
- **F7** and **F8** make the sound quieter and louder, and **Shift+F8** turns it off.
- **View > Theme** makes the window dark or light.

The small arrow at the left edge of the picture shows where the TVC's interrupt comes. It is for programmers; *Windows > Interrupt marker > Off* hides it.

## Choosing the computer

**Config > TVC Setup** has the settings of the machine, and of each card on the left.

![The setup window: the model, the ROM version, and the cards on the left](docs/images/setup.png)

- **Computer Model:** the TV Computer, the 64k, the 64k+, a 64k with the paging modification, or the Russian 64k. Each brings its own BASIC. *Custom* lets you choose the hardware and the ROM version separately.
- **Custom ROMs:** your own system ROM files instead of the built-in ones.
- **Fast boot:** skips the logo at the start.
- **Clock stretching:** the processor waits for the video memory, as in the real machine. Turn it on if a program runs too fast.
- **Colour switch:** the switch at the back of the TVC. Off gives a TV picture without colour.

## Cartridges and expansion cards

A plain cartridge needs no setting up: choose **File > Cartridge Load**, or drop the file on the window. *Cartridge Remove* takes it out.

Cards are added in Config > TVC Setup: press **Add...**, choose a card, set it up on its Configuration page, and press OK. *Remove* takes it out. The TVC has four card slots.

**Storage**

| Card | What it does |
|---|---|
| Floppy Interface Card | Videoton's disk controller, with up to four drives |
| SD Cart Extender | A folder of your PC as an SD card, used like a tape |
| SD Dual | A cartridge with two SD cards |
| Nano SD Card | A folder of your PC as an SD card |

**Memory and cartridges**

| Card | What it does |
|---|---|
| 32k RAM Expansion | More memory for the 32k machine |
| KiloCart, MegaCart | Cartridges of 64 KB and 1 MB |
| MultiCart | A cartridge with a menu for many programs. *New Image...* on its page makes one from your CAS files and cartridges |

**Sound and games**

| Card | What it does |
|---|---|
| SoundMagic | Three sound chips: SN76489, SAA1099 and YM3812 (OPL2) |
| SoundQuartet | Four more voices |
| SID Sound Card | The Commodore 64's sound chip, 6581 or 8580 |
| SAA1099 Sound Generator | Philips' sound chip |
| Game Card | A sound chip and two more joysticks |
| TVC256k++ | Fast memory, sprites, SID sound, mouse and USB drive |
| 2dfx Graphics Card | Tiles and sprites |

**Connections and tools**

| Card | What it does |
|---|---|
| Serial Interface Card | RS232, or a mouse |
| 8-Line Multiplexer Card | One TVC connected to up to eight others |
| Parallel Interface Card | Videoton's parallel port. Nothing can be connected; its window shows the pins |
| EPROM Programmer Card | Videoton's EPROM programmer |

Some cards have a window of their own in **Windows > Expansions**.

## Disks and SD cards

With the Floppy Interface Card in the machine, the **Config** menu has an entry for each drive:

- **Insert Disk Image** takes a DSK or IMG file.
- **Insert Folder as VT-DOS Disk** or **UPM Disk** shows a folder of your PC as a disk.
- **Write-Protected** keeps the disk from being changed.
- **Eject** takes it out.

The two sockets of SD Dual are in the same menu. They take a card image or a folder, and *New Empty Card Image* makes a new card.

The drives are as slow as real ones: the head moves from track to track, and the TVC waits until the sector comes round. If you do not want to wait, tick **Fast speed** on the card's Config page in Config > TVC Setup.

To put files into a disk image, or get them out, use the editors in **Windows > Tools**: *FAT12* for VT-DOS disks and *CP/M* for UPM disks.

## Real tapes

**Windows > Tools > Tape Files** rescues programs from old cassettes. Connect a cassette player to the PC's audio input, choose the input, press *Record* and start the tape. The programs appear in the list as they are found. WAV recordings can be opened, too.

A program that was read with errors is shown in red. Try it again with the player's volume changed, or with another filter.

The programs in the list can be saved as CAS files, exported as a WAV or TTP file, or put into YATE's own tape deck.

## Connecting TVCs together

Two or more YATEs can exchange programs through their serial cards, on one computer or over a network.

**1. Start a second YATE with its own settings**, so that it can have other cards:

```
YATE.AvaloniaHost.exe --config station1
```

The first time, it copies your usual settings. The title of the window shows which one it is. Between two computers you do not need this.

**2. Set up the cable.** Both ends need a serial card or a multiplexer.

- At one end choose *TCP: wait for a client*.
- At the other end choose *TCP: connect to server*, with the name or IP address of the first computer (`127.0.0.1` if it is the same one) and the same port number.
- Between two computers, also tick *Other computers can connect* at the end that waits, and let YATE through if the firewall asks.

You can start them in any order. The one that connects goes on trying.

**3. Send a program.** Type `LOAD #6` on the TVC that receives, then `SAVE #6` on the other.

With the multiplexer, first turn off the lines that nobody is connected to, or the TVC waits for them. With the card in slot 0, `OUT 24,254` leaves only line 0 on.

> **Note:** there is no password, and nothing is encrypted. Let other computers connect only on a network that you trust.

A line can also go to a real serial port of your PC, for a cable to a real TVC. This has not been tried with real hardware yet.

## Writing programs

**In BASIC:** Windows > Tools > BASIC Editor is easier than the TVC's own line editor. It reads the program from the TVC and sends it back, renumbers it, and opens and saves text files. It can also compile a program, which makes it run faster. File > *Load BASIC Program* and *Save BASIC Program As* work with the same text files.

**In assembly:** Windows > Tools > Assembly IDE has an editor, projects and an error list. It needs the [sjasmplus](https://github.com/z00m128/sjasmplus) assembler; set where it is in Config > Plug-in Configuration. **Ctrl+F5** builds the program and starts it.

**In C:** programs made with SDCC or z88dk can be followed line by line with Debug > *Load Debug Information*.

**Is it too slow?** The [profiler](#finding-what-is-slow-the-profiler) shows which routines and lines take the time, in all three languages.

There is also `yate`, a program without a window for scripts and AI assistants. [Its own manual](YATE.Cli/README.md) describes it.

## Finding errors: the debugger

**Shift+F5** stops the TVC, and **F5** lets it go on. The windows are in **Windows > Debugger**:

![The debugger: the program stopped, with the next instruction marked](docs/images/debugger.png)

- **Disassembly** and **Memory** show what is in the machine.
- **Breakpoints** stop the program at an address, or when it uses a memory address or a port.
- **Watches**, **Call Stack**, **Symbols** and **BASIC Variables** show what the program is doing.
- **Port Log** and **Video Memory** show what goes to the hardware and to the screen.
- **Profiler** shows [where the time goes](#finding-what-is-slow-the-profiler).

**F11** runs one instruction, **F10** steps over a call, and **Ctrl+F11** goes one step *back*.

### Finding what is slow: the profiler

The profiler measures how long each part of a program takes, so you know where making it faster is worth the work. It is for programs in assembly, C and BASIC.

![The profiler: the time of each routine, and of each line in the editor](docs/images/profiler.png)

1. Open **Windows > Debugger > Profiler** and tick **Measure**.
2. Start the program: **Ctrl+F5** in assembly, the button that compiles and runs in the BASIC editor, or drop a program file on the window. Measuring begins from zero with it. If you type `RUN` yourself, press **Clear** first.
3. Choose what to add up: **Routines** (also C functions), **Source lines**, **BASIC lines** or **Instructions**.

In the picture, `draw` takes only 9.8 % of the time itself, but 55.1 % with what it calls. The list at the bottom shows why: it calls `multiply` 21,576 times, and that takes 45.3 %. So `multiply` is the routine to make faster.

- **Itself** is the time of the place alone. **With calls** also has the time of everything it called. A routine with a small first and a large second number is slow because of what it calls.
- Click a routine to see how much of each picture (1/50 s) it takes, who calls it and what it calls. Double-click shows its code.
- The editors show the same percentages beside the lines; the stronger the colour, the slower. **In the editors** switches this off.
- Interrupts are counted for themselves, not for the routine they interrupted.
- For C, load the program's debug file first (Debug > *Load Debug Information*).
- For BASIC, it works with BASIC 1.2 and with compiled programs. The time of a GOSUB counts for the line that called it.
- **Save...** writes everything into a CSV file for a spreadsheet.

`yate run --profile` does the same [without the window](YATE.Cli/README.md#where-the-time-goes).

### Other programs

*Remote Debugging* and *Language Model* in the same menu let other programs control YATE: debuggers such as gdb, and AI assistants. Both are off until you turn them on.

## Shortcut keys

| Key | What it does |
|---|---|
| Alt+Enter | Full screen |
| F6 / Shift+F6 | Save the game / load the newest save |
| Ctrl+F9 | Go back 5 seconds |
| F7 / F8 / Shift+F8 | Quieter / louder / sound off |
| Shift+F7 | Keyboard for typing or for games |
| F12 / Ctrl+F12 | Screenshot / record a video |
| Shift+F12 | Next picture style |
| F5 / Shift+F5 | Go on / stop |
| Ctrl+F5 | Build and run |
| F9 | Set or remove a breakpoint |
| F10 / F11 / Shift+F11 | Step over / into / out |
| Ctrl+F11 / Ctrl+Shift+F10 | Step back / back over |

All of them can be changed in **Config > Keyboard Shortcuts**.

## Where YATE keeps its files

| What | Where |
|---|---|
| Settings, key layouts, saved games | `%APPDATA%\YATE` on Windows, `~/.config/YATE` on Linux and macOS |
| Screenshots | The `YATE` folder in your Pictures |
| Videos | Your Videos folder; View > *Open the Videos Folder* shows it |

`--config` starts YATE with another settings file. A name such as `station1` is in the settings folder, where the key layouts and saved games are shared. You can also give a whole path.

## If something does not work

- **A program does not start:** it may need another model or a card. Try the TV Computer 64k without cards first. A card or cartridge that starts something of its own has to be removed before other programs can be loaded.
- **The wrong characters appear:** press Shift+F7 to change to the layout for typing, and look at Emulation > Keyboard > Show Keyboard.
- **A game does not react to the keys:** click on the picture. Then try the layout for games (Shift+F7), and the arrow keys with Tab.
- **There is no sound:** press F8, and look at the output device in Config > TVC Setup > Emulator > Audio.
- **`SAVE #6` or `LIST #6` never ends:** nothing is connected to the serial card. Ctrl+Esc stops it.

If you find an error, please [report it](https://github.com/hightower70/YATE/issues). Tell which file you loaded and which cards were in the machine.

## About

YATE is written by László Árvai and is free software under the [GNU General Public License, version 3](LICENSE). Parts of the emulation follow [FreeTVC](https://github.com/LaM3rzLG/FreeTVC), which has the same licence. The cards' own firmware belongs to its authors; each card's About page names them.
