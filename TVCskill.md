# Videoton TV Computer Assembly Programming Skill file

## 1. Overview

This skill file provides essential knowledge for programming a Videoton TV Computer a Z80-based computer system using the **sjasmplus** assembler.  
It is designed to help an AI model generate correct, efficient, and hardware‑aware Z80 assembly code.

The document includes:

- Z80 CPU architecture and instruction set  
- Execution timings for performance‑critical code  
- Undocumented Z80 instructions (clearly marked)  
- sjasmplus assembler syntax and directives  
- Memory map and machine‑specific hardware details of the Videoton TV Computer
- Example routines and optimization guidelines  

The goal is to enable the model to:

- write valid sjasmplus-compatible assembly code  
- understand the target machine’s memory layout and I/O  
- optimize routines for speed and size  
- use undocumented instructions only when explicitly requested  
- reason about cycle counts and timing‑critical code  

This skill file will later serve as the foundation for a full Z80 programming agent.

---

# 1.A Quick Start

Everything in this chapter was checked by running it in YATE.

## A program

```
    ORG 1A00h           ; 1A00h to BFFFh is free after power on
start:
    LD C,1              ; system call VMODE: 0, 1, 2 = GRAPHICS 2, 4, 16
    RST 30h
    DB 04h
    LD BC,0503h         ; BTEXT: column 5, row 3; both start at 1
    RST 30h
    DB 03h
    LD DE,text          ; VID_BKOUT: address, length
    LD BC,textend-text
    RST 30h
    DB 02h
    LD HL,1234          ; the result of USR
    RET                 ; back to BASIC
text: DB "Hello TVC"
textend:
```

- BASIC starts it with `PRINT USR(6656)`. SP is then near 1696h, the interrupts are on, and U0, U1, U2 and SYS are paged in.
- System calls are `RST 30h` with the function number in the next byte. The table is in "TVC System Calls (OS Entry Points)".
- `HALT` waits for the next interrupt, normally 50 per second.

## Video memory

It is not visible to the CPU until it is paged in at 8000h, in the place of U2. Code and stack must not be in U2 then.

```
    LD A,50h            ; video memory at 8000h
    LD (0003h),A        ; the interrupt handler restores paging from here
    OUT (02h),A
    ...
    LD A,70h            ; back to U2
    LD (0003h),A
    OUT (02h),A
```

- 240 lines of 64 bytes from the top: line y starts at `8000h + 64 * y`. The pixel formats are in "Pixel Encoding Diagrams".
- In a 640 x 288 screenshot of YATE, byte b of line y is at x = 62 + 8 * b in picture row 22 + y; the rest is border.

## Drawing with system calls

- `BABS` (06h) takes **DE = Y and BC = X**, from 0,0 at the bottom left to about 1023 x 959 in every mode.
- `BON` (08h) puts the pen down, `BABS` then draws a line to the new position, `BOFF` (09h) lifts it.

## Colours

- Palette ports 60h to 63h, and the four bytes that DE points to for `PAL` (0Ch), have the bits `0 I 0 G 0 R 0 B`: 00h black, 11h dark cyan, 15h grey, 55h white.
- The border port 00h has the same bits one place higher: `I 0 G 0 R 0 B 0`.

## Sound

- Frequency = 195312.5 / (4096 - pitch) Hz, pitch 0 to 4095. A4 (440 Hz) is pitch 0E44h.
- `TONE_SET` (33h): DE = pitch, C = volume 0 to 15, B = length in 1/50 s. It returns at once; the interrupt ends the tone.
- Directly: port 04h = low byte of the pitch, port 05h = high four bits, + 10h for tone on, port 06h bits 2 to 5 = volume. Bits 0 and 1 of port 06h are the video mode, so keep them; the system's copy of the port is at 0B13h.

## Keyboard

- `KBD_CHIN` (91h) waits for a key and returns its code in C.
- `KBD_STATUS` (93h) returns C = FFh if a key is waiting.
- Directly: write the row to bits 0 to 3 of port 03h (keep the other bits; the system's copy is at 0811h), then read port 58h. A bit is 0 while its key is pressed. The rows are in "5.5 Keyboard Matrix".

---

# 1.B Z80 and sjasmplus

## 2. Z80 CPU — Registers and Fundamentals

The Zilog Z80 is an 8‑bit microprocessor with a 16‑bit address space and a rich instruction set.  
It features multiple register pairs, shadow registers, index registers, and specialized interrupt handling.

### 2.1 General Purpose Registers

**8‑bit registers:**  
- A (Accumulator)  
- F (Flags)  
- B, C  
- D, E  
- H, L  

**16‑bit register pairs:**  
- AF  
- BC  
- DE  
- HL  

These pairs are used for arithmetic, memory access, and loop counters.

---

### 2.2 Shadow Registers

The Z80 contains an alternate set of registers:

- AF'  
- BC'  
- DE'  
- HL'  

These can be swapped with the main registers using:
EX AF, AF'
EXX


Shadow registers are useful for interrupt routines and fast context switching.

---

### 2.3 Index Registers

Two 16‑bit index registers:

- IX  
- IY  

Used for displacement-based addressing:
LD A, (IX+5)
LD (IY-3), B


These operations are slower than HL-based addressing and should be used only when necessary.

---

### 2.4 Special Registers

- **PC** — Program Counter  
- **SP** — Stack Pointer  
- **I** — Interrupt Vector Base (used in IM 2)  
- **R** — DRAM Refresh Counter  

---

### 2.5 Flags (F Register)

| Flag | Meaning |
|------|---------|
| S | Sign |
| Z | Zero |
| H | Half Carry |
| P/V | Parity / Overflow |
| N | Add/Subtract |
| C | Carry |

Flags are updated by arithmetic, logic, and some load operations.

---

### 2.6 Addressing Modes

The Z80 supports several addressing modes:

- **Immediate:** `LD A, 0x12`  
- **Register:** `LD A, B`  
- **Register pair:** `LD HL, 0x4000`  
- **Indirect:** `(HL)`, `(BC)`, `(DE)`  
- **Indexed:** `(IX+d)`, `(IY+d)`  
- **Extended:** `(nn)` — absolute 16‑bit address  

---

### 2.7 Stack Behavior

The stack grows downward in memory.

Key instructions:
PUSH rr
POP rr
CALL nn
RET


Stack operations are essential for subroutines and interrupt handling.

---

### 2.8 Interrupt Modes

The Z80 supports three interrupt modes:

- **IM 0** — external device supplies opcode  
- **IM 1** — fixed RST 38h  
- **IM 2** — vector table based on I register  

The Videoton TV Computer uses IM 1mode.

---

### 2.9 Timing Fundamentals

Z80 instructions execute in **T‑states** (clock cycles).  
Timing is critical for:

- raster effects  
- delay loops  
- optimized memory routines  
- cycle‑accurate hardware control  

Examples:

- `NOP` — 4T  
- `LD r, r'` — 4T  
- `LD (HL), r` — 7T  
- `JP nn` — 10T  
- `CALL nn` — 17T  


---

### 2.10 Undocumented Instructions (General Notes)

The Z80 contains several undocumented instructions.  
They are stable on NMOS Z80 CPUs but may differ on CMOS clones.

Rules for the agent:

- **Do not use undocumented instructions unless explicitly requested.**  
- When asked for maximum speed, consider:  
  - SLL  
  - IXH/IXL/IYH/IYL operations  
  - undocumented BIT/SET/RES  
  - undocumented NEG  
- Always warn the user about CMOS compatibility issues.

Full undocumented instruction details are included in Chapter 3.

## 3. Z80 Instruction Set Summary

The Zilog Z80 is an 8‑bit CPU with a 16‑bit address space and a rich instruction set.  
This section summarizes registers, addressing modes, instruction categories, execution timings, and undocumented instructions relevant for assembly programming and performance optimization.

---

### 3.1 Registers

**8‑bit registers:** A, F, B, C, D, E, H, L  
**16‑bit register pairs:** AF, BC, DE, HL  
**Index registers:** IX, IY  
**Special registers:** PC (Program Counter), SP (Stack Pointer), I (Interrupt Vector Base), R (Refresh Counter)

---

### 3.2 Flags (F register)

| Flag | Meaning |
|------|---------|
| S | Sign |
| Z | Zero |
| H | Half Carry |
| P/V | Parity / Overflow |
| N | Add/Subtract |
| C | Carry |

---

### 3.3 Addressing Modes

- Immediate: `LD A, 0x12`  
- Register: `LD A, B`  
- Register pair: `LD HL, 0x4000`  
- Indirect: `(HL)`, `(BC)`, `(DE)`  
- Indexed: `(IX+d)`, `(IY+d)` (signed 8‑bit displacement)  
- Extended: `(nn)` — 16‑bit absolute address  

---

## 3.4 Instruction Categories (with Timings)

### 3.4.1 Load / Store Instructions (LD) 

### Common timings
- `LD r, r'` — **4T**  
- `LD r, n` — **7T**  
- `LD (HL), r` — **7T**  
- `LD r, (HL)` — **7T**  
- `LD A, (BC)` / `LD A, (DE)` — **7T**  
- `LD HL, (nn)` / `LD (nn), HL` — **16T**  
- `LD SP, HL` — **6T**

### Indexed timings (IX/IY)
- `LD r, (IX+d)` — **19T**  
- `LD (IX+d), r` — **19T**  
- `LD (IX+d), n` — **19T**

---

### 3.4.2 Arithmetic and Logic Instructions

### ALU operations
- `ADD A, r` — **4T**  
- `ADC A, r` — **4T**  
- `SUB r` — **4T**  
- `SBC A, r` — **4T**  
- `AND r` — **4T**  
- `OR r` — **4T**  
- `XOR r` — **4T**  
- `CP r` — **4T**

### Memory-based ALU
- `ADD A, (HL)` — **7T**  
- `CP (HL)` — **7T**

### INC/DEC
- `INC r` — **4T**  
- `DEC r` — **4T**  
- `INC (HL)` — **11T**  
- `DEC (HL)` — **11T**

---

### 3.4.3 Control Flow Instructions

### Jumps
- `JP nn` — **10T**  
- `JP cc, nn` — **10T**  
- `JR n` — **12T**  
- `JR cc, n` — **7T (not taken)** / **12T (taken)**

### Calls
- `CALL nn` — **17T**  
- `CALL cc, nn` — **10T (not taken)** / **17T (taken)**

### Returns
- `RET` — **10T**  
- `RET cc` — **5T (not taken)** / **11T (taken)**

### Restart
- `RST xx` — **11T**

---

### 3.4.4 Bit Manipulation Instructions

### BIT/SET/RES
- `BIT b, r` — **8T**  
- `SET b, r` — **8T**  
- `RES b, r` — **8T**

### Memory-based bit ops
- `BIT b, (HL)` — **12T**  
- `SET b, (HL)` — **15T**  
- `RES b, (HL)` — **15T**

### Indexed bit ops
- `BIT b, (IX+d)` — **20T**  
- `SET b, (IX+d)` — **23T**  
- `RES b, (IX+d)` — **23T**

---

### 3.4.5 Shift / Rotate Instructions

### Register
- `RL r`, `RR r` — **8T**  
- `RLC r`, `RRC r` — **8T**  
- `SLA r`, `SRA r`, `SRL r` — **8T**

### Memory
- `(HL)` — **15T**  
- `(IX+d)` — **23T**

---

### 3.4.6 Block Transfer and Search Instructions

- `LDI` — **16T**  
- `LDIR` — **21T per iteration**, 16T for the last  
- `LDD` — **12T**  
- `LDDR` — **12T per iteration**  
- `CPI` — **12T**  
- `CPIR` — **12T per iteration**  
- `CPD` — **12T**  
- `CPDR` — **12T per iteration**

---

### 3.4.7 Exchange Instructions

- `EX DE, HL` — **4T**  
- `EX AF, AF'` — **4T**  
- `EXX` — **4T**  
- `EX (SP), HL` — **19T**

---

### 3.4.8 Input / Output Instructions

- `IN A, (n)` — **11T**  
- `IN r, (C)` — **12T**  
- `OUT (n), A` — **11T**  
- `OUT (C), r` — **12T**

---

## 3.4.9 Stack Instructions

- `PUSH rr` — **11T**  
- `POP rr` — **10T**  
- `CALL nn` — **17T**  
- `RET` — **10T**

---

### 3.4.10 Interrupt and CPU Control Instructions

- `DI` — **4T**  
- `EI` — **4T**  
- `IM 0/1/2` — **8T**  
- `HALT` — waits until interrupt  
- `NOP` — **4T**

---

## 3.5 Undocumented Z80 Instructions

The Z80 contains several undocumented instructions.  
They are stable on NMOS Z80 CPUs but not guaranteed on CMOS variants.  
Use them **only when explicitly requested**, typically for performance‑critical routines.

---

### 3.5.1 Undocumented 8‑bit Loads

- `LD A, I` — **9T**  
- `LD A, R` — **9T**  
- `LD I, A` — **9T**  
- `LD R, A` — **9T**

Flags:  
S, Z, P/V set normally; H, N reset; C preserved.

---

### 3.5.2 IX/IY High/Low Register Access (IXH, IXL, IYH, IYL)

- `LD IXH, r` — **8T**  
- `LD IXL, r` — **8T**  
- `LD r, IXH` — **8T**  
- `INC IXH` — **8T**  
- `DEC IXL` — **8T**

These behave like normal 8‑bit registers but are undocumented.

---

### 3.5.3 SLL (Shift Left Logical)

- `SLL r` — **8T**  
- `SLL (HL)` — **15T**  
- `SLL (IX+d)` — **23T**

Behavior:  
Shift left; bit 0 becomes **1** (unlike SLA which sets bit 0 to 0).

---

### 3.5.4 Undocumented BIT/SET/RES Variants

Examples:
- `BIT 3, IXH` — **8T**  
- `SET 5, IYL` — **8T**  
- `RES 2, IXH` — **8T**

---

### 3.5.5 Undocumented NEG Variants

All perform: `A = 0 - A`  
Timing: **8T**

---

### 3.5.6 Undocumented RETN/RETI Variants

- `RETN` — **14T**  
- `RETI` — **14T**

---

### 3.5.7 Undocumented IM 0/1/2 Variants

- `IM 0` — **8T**  
- `IM 1` — **8T**  
- `IM 2` — **8T**

---

### 3.5.8 Undocumented NOP Variants

Many ED‑prefixed opcodes behave as NOP:  
Timing: **8T**

Useful for cycle padding.

---

### 3.5.9 Notes for the Agent

- **Do not use undocumented instructions unless explicitly requested.**  
- When asked for maximum speed, consider:  
  - SLL  
  - IXH/IXL/IYH/IYL operations  
  - undocumented BIT/SET/RES  
  - undocumented NEG  
- Warn the user that undocumented instructions may behave differently on CMOS Z80 clones.

## 4. sjasmplus Assembler Syntax and Directives

sjasmplus is a modern Z80 assembler with powerful macro features, conditional assembly, structured data definitions, and support for multiple output formats.  
This section summarizes the syntax and directives required for generating valid sjasmplus-compatible assembly code.

---

### 4.1 Basic Syntax Rules

#### Labels
- Placed at the start of a line.
- May end with a colon (`:`) but it is optional.
- Example:
Loop:
DEC B
JR NZ, Loop

#### Comments
- Start with `;`
- Everything after `;` on the same line is ignored.

LD A, 0      ; clear accumulator


#### Case Sensitivity
- Instructions and directives are **case-insensitive**.
- Labels are **case-sensitive**.

---

### 4.2 Numeric Formats

- Decimal: `123`
- Hexadecimal: `0x1A`, `$1A`, `1Ah`
- Binary: `%10101010`
- Character: `'A'`

---

### 4.3 Core Directives

#### ORG — Set Origin Address
ORG 0x8000

#### INCLUDE — Include Another Source File
INCLUDE "graphics.asm"

#### INCBIN — Include Raw Binary Data
INCBIN "font.bin"


#### DB / DW / DD — Define Bytes, Words, Double Words
DB 1,2,3
DW 0x1234
DD 0x12345678


#### DS — Define Storage (reserve bytes)
DS 256     ; reserve 256 bytes

#### ALIGN — Align to Boundary
ALIGN 16   ; align to 16-byte boundary


---

### 4.4 Conditional Assembly

#### IF / ELSE / ENDIF
IF FLAG_ENABLED
LD A, 1
ELSE
LD A, 0
ENDIF


#### IFDEF / IFNDEF
IFDEF DEBUG
; debug code
ENDIF


---

### 4.5 Macros

Macros allow parameterized code generation.

#### MACRO / ENDM
MACRO ClearReg reg
LD reg, 0
ENDM

ClearReg A
ClearReg B


#### Local Labels Inside Macros
Use a `.` prefix; each use of the macro gets its own label:
MACRO Delay count
.loop:
DEC count
JR NZ, .loop
ENDM


---

### 4.6 Structures

sjasmplus supports C-like structures for data layout.
STRUCT Sprite
X   DB 0
Y   DB 0
Tile DB 0
ENDSTRUCT


Usage:
MySprite Sprite 10, 20, 5


---

### 4.7 Equates and Constants

#### EQU — Define Constant
SCREEN_ADDR EQU 0x8000


---

### 4.8 Expressions and Operators

sjasmplus supports:

- arithmetic: `+ - * /`
- bitwise: `& | ^`
- shifts: `<< >>`
- parentheses for grouping

Example:
LD HL, SCREEN_ADDR + (32 * 8)


---

### 4.9 Sections and Output Control

#### DEVICE — Target CPU
DEVICE NOSLOT64K


#### OUTPUT — Set Output File
OUTPUT "program.bin"


#### SAVEBIN — Save Binary Range
SAVEBIN "level.bin", LEVEL_START, LEVEL_END - LEVEL_START


---

### 4.10 Error Handling and Warnings

sjasmplus provides:

- syntax errors
- undefined symbol errors
- macro recursion errors
- alignment warnings

The assembler stops on fatal errors.

---

### 4.11 sjasmplus-Specific Features

#### ASSERT
ASSERT SCREEN_ADDR < 0xC000


#### REPT — Repeat Block
REPT 8
DB 0
ENDR


---

### 4.12 Example sjasmplus Program

```
    ORG 1A00h

SCREEN_ADDR EQU 8000h

    MACRO ClearScreen
    LD HL, SCREEN_ADDR
    LD DE, SCREEN_ADDR+1
    LD BC, 240*64-1
    LD (HL), 0
    LDIR
    ENDM

Start:
    LD A, 50h           ; video memory at 8000h
    LD (0003h), A
    OUT (02h), A
    ClearScreen
    LD A, 70h           ; RAM again
    LD (0003h), A
    OUT (02h), A
    RET
```

---

### 4.13 Notes for the Agent

- Always generate **sjasmplus-compatible syntax**.
- Use **HL-based addressing** when possible (faster than IX/IY).
- Only use **undocumented instructions** when explicitly requested.
- Prefer **LDIR/CPIR** for fast memory operations.
- Use **macros** for repeated patterns.
- Use **STRUCT** for clean data layout.

# 5. TVC Hardware Architecture

## 5.1 Overview

This chapter summarizes the Videoton TV‑Computer hardware architecture, including:

- memory map and paging  
- I/O port map  
- video system  
- CRT controller registers  
- keyboard matrix  
- interrupt system  
- device slots  
- cassette and serial hardware  
- OS RAM variable map  

It is designed for Z80 assembly programming using **sjasmplus**, and for use by an AI agent that must reason about TVC hardware behavior.

---

## 5.2 Memory Map

The Z80 sees a **64 KB logical address space**, divided into **four 16 KB pages**:

| CPU Page | Address Range | Mapped Physical Memory |
|---------|----------------|------------------------|
| PAGE0 | 0000h–3FFFh | SYS ROM or USER RAM (U0) |
| PAGE1 | 4000h–7FFFh | USER RAM (U1) |
| PAGE2 | 8000h–BFFFh | USER RAM (U2) or VIDEO RAM |
| PAGE3 | C000h–FFFFh | SYS ROM, EXT ROM, CART ROM, or USER RAM (U3) |

>The paging can be controlled by writing port 2

### 5.2.1 Physical Memory Blocks

| Block | Size | Description |
|-------|------|-------------|
| SYS | 16 KB | System ROM |
| EXT | 8 KB | Extended system ROM + I/O ROM |
| CART | up to 16 KB | Cartridge ROM |
| USER RAM U0–U3 | 2×16 KB (TVC 32k) or 4x16k (TVC 64k and TVC 64k+)| Main RAM |
| VIDEO | 16 KB (TVC 32/64k) or 64 KB (TVC 64k+) | Video RAM |
| IOMEM | 8 KB | Interface card ROM/RAM |

### 5.2.2 Memory Paging (PORT 02h)




|  Bit  |    Meaning   |
|-------|--------------|
| B7-B6 | PAGE3 select |
| B5    | PAGE2 select |
| B4-B3 | PAGE0 select |
| B2    | PAGE1 select |
| B1–B0 | not used     |

| 7 | 6 | 5 | 4 | 3 | 2 | 1 | 0 |
|---|---|---|---|---|---|---|---|
|Page3|Page3| Page2 |Page0| Page1 | Page1 | Not used | Not used |
| 0 CART | 0 CART | 0 VID | 0 SYS | 0 SYS  | 0 U1     |   -   |   -   |
| 0 SYS  | 1 SYS  | 1 U2  | 0 CART| 1 CART | 1 VID\*  |   -   |   -   |
| 1 U3   | 0 U3   |   -   | 1 U0  | 0 U0   |   -      |   -   |   -   |
| 1 EXT  | 1 EXT  |   -   | 1 U3**| 1 U3** |   -      |   -   |   -   |
 
\* 64k only

\** 32k (with memory expansion) and 64k+ only

Example mappings for different port 02h values:
| Page | Address Range | 00h | 04h | 08h | 10h | 18h | 20h | 40h | 80h | C0h |
|------|---------------|-----|-----|-----|-----|-----|-----|-----|-----|-----|
| 0    | 0000–3FFF     | SYS | VID | CART| U0  | U3  | —   | —   | —   | —   |
| 1    | 4000–7FFF     | U1  | VID | —   | —   | —   | —   | —   | —   | —   |
| 2    | 8000–BFFF     | VID | —   | —   | —   | —   | U2  | —   | —   | —   |
| 3    | C000–FFFF     | CART| —   | —   | —   | —   | —   | SYS | U3  | IOMEM |


---

## 5.3 I/O Port Map

### 5.3.1 Core System Ports

| Port | Function |
|------|----------|
| 00h | Border color |
| 01h | Printer data |
| 02h | Memory paging |
| 03h | EXT/IOMEM slot select |
| 04h | Sound pitch, low byte |
| 05h | Sound pitch, high 4 bits; bit 4 tone on; bit 5 sound interrupt enable |
| 06h | Bits 0-1 video mode, bits 2-5 volume |
| 07h | Cursor/sound interrupt acknowledge |
| 0Fh | Video page select (TVC 64k+) |
| 58h–5Bh | Write: interface interrupt enable/ack |
| 58h | Read: keyboard row selected by port 03h bits 0-3 |
| 59h | Interrupt source |
| 5Ah | Interface card ID |
| 60h–63h | Palette registers |
| 70h | CRT register select |
| 71h | CRT register data |

---

## 5.4 Video System

### 5.4.1 Video Modes

| Mode | Bits/Pixel | Resolution | Bytes/Scanline |
|------|------------|------------|----------------|
| GRAPHICS 2 | 1 | 512×240 | 64 |
| GRAPHICS 4 | 2 | 256×240 | 64 |
| GRAPHICS 16 | 4 | 128×240 | 64 |

### 5.4.2 Palette Registers (60h–63h)

Bits: **I G R B**  
- B6 = intensity  
- B4 = green  
- B2 = red  
- B0 = blue  

### 5.4.3 Border Register (00h)

Bits: **I G R B**  
- B7 = intensity  
- B5 = green  
- B3 = red  
- B1 = blue  

### 5.4.4 Video RAM Layout

Video RAM is **15 KB used + 1 KB unused**:

- Used: **0000h–3BFFh**  
- Unused: **3C00h–3FFFh**

Unused when the vertical resolution is the default, 240 row.

### 5.4.5 CRT Controller (6845) Registers

| Reg | Meaning | Default |
|------|---------|---------|
| R0 | Horizontal total | 99 |
| R1 | Horizontal displayed | 64 |
| R2 | HSYNC position | 76 |
| R3 | HSYNC width | 3 |
| R4 | Vertical total | 78 |
| R5 | Vertical adjust | 2 |
| R6 | Vertical displayed | 60 |
| R7 | VSYNC position | 67 |
| R8 | Interlace mode | 0 |
| R9 | Scanlines per row | 4 |
| R10 | Cursor start | 3 |
| R11 | Cursor end | 3 |
| R12 | Screen start (high) | 0 |
| R13 | Screen start (low) | 0 |
| R14 | Cursor pos (high) | 14 |
| R15 | Cursor pos (low) | 255 |
| R16–17 | Light pen position | read‑only |

---

## 5.5 Keyboard Matrix

The keyboard is a matrix of **9 rows × 8 bits**, scanned during the cursor interrupt.

### 5.5.1 Matrix Rows

| Row | Bit 7 | 6 | 5 | 4 | 3 | 2 | 1 | 0 |
|-----|---|---|---|---|---|---|---|---|
| 0 | 4 | 1 | Í | 6 | 0 | 2 | 3 | 5 |
| 1 | 7 | Ö | Ó | * | Ü | 9 | 8 | ^ |
| 2 | R | Q | @ | Z | ; | W | E | T |
| 3 | U | P | Ú | [ | Ő | O | I | ] |
| 4 | F | A | < | H | \ | S | D | G |
| 5 | J | É | Ű | RETURN | Á | L | K | DEL |
| 6 | V | Y | LOCK | N | SHIFT | X | C | B |
| 7 | M | - | SPACE | CTRL | ESC | . | , | ALT |
| 8 | | Left | Right | Acceleration | Fire | Down | Up | INS |

Row 8 also has joystick 1, row 9 has joystick 2 in the same bits.

---

## 5.6 Interrupt System

### 5.6.1 Interrupt Sources

| Source | Description |
|--------|-------------|
| Cursor interrupt | From 6845 |
| Sound interrupt | From divider |
| Interface cards | CSTL0–CSTL3 |

### 5.6.2 Interrupt Identification (PORT 59h)

| Bit | Meaning |
|------|---------|
| B4=0 | Cursor/Sound |
| B3–B0 | CSTL3..0 |

### 5.6.3 Interrupt Acknowledge

- Cursor/Sound: write any value to **PORT 07h**  
- Interface cards: write **B7=0** to **PORT 58h–5Bh**

---

## 5.7 Device Slots (CSTL0–CSTL3)

Slots are numbered **left → right**:

| Slot | Name |
|------|------|
| 3 | CSTL3 |
| 2 | CSTL2 |
| 1 | CSTL1 |
| 0 | CSTL0 |

### 5.7.1 Slot Selection (PORT 03h)

| Bit | Meaning |
|------|---------|
| B7 | CSTL1 |
| B6 | CSTL0 |
| B5–B0 | Other hardware |

### 5.7.2 Hardware ID (PORT 5Ah)

| ID | Meaning |
|-----|---------|
| 00 | RS232 |
| 10 | Floppy controller |
| 11 | Empty/unknown |

---

## 5.8 Cassette & Serial Hardware

### 5.8.1 Cassette Functions

- CAS CHIN  
- CAS CHOUT  
- CAS BKIN  
- CAS BKOUT  
- CAS OPEN  
- CAS CRTE  
- CAS CLOSE  
- CAS VERIFY  

### 5.8.2 Serial (8251A USART)

- SER CHOUT  
- SER CHIN  
- SER BKOUT  
- SER BKIN  
- RS232 SET  
- RS232 CLOSE  

---

## 5.9 OS RAM Variables (0800h–0BFFh)

| Address | Name | Meaning |
|---------|------|---------|
| 0811h | PORT03 mirror | Last written PORT03 |
| 0817h | ST_LIMIT | Stack lower limit |
| 0819h | HI_MEM | Highest usable RAM |
| 081Bh | P3RAM | U3 RAM test result |
| 0821h | WARM_FLAG | Warm reset indicator |
| 0822h | COLD_FLAG | Cold reset lock |
| 0B4Fh | BORDER | Border color shadow |
| 0B13h | PORT06 mirror | Video mode shadow |


# 5.A TVC Memory Paging Rules

The Videoton TV‑Computer uses a non‑standard paging system controlled by PORT 02h, PORT 03h, and (on 64k+) PORT 0Fh. Paging determines which physical 16 KB block appears in each logical Z80 page.

## 5.A.1 Logical Pages (LAP0–LAP3)

| LAP  | Address Range | Typical Contents                     |
|------|----------------|--------------------------------------|
| LAP0 | 0000h–3FFFh    | U0 or SYS                            |
| LAP1 | 4000h–7FFFh    | U1                                   |
| LAP2 | 8000h–BFFFh    | U2 or VIDEO                          |
| LAP3 | C000h–FFFFh    | SYS, EXT, CART, or U3                |

> “A lapozás kijelölése a 2-es output port írásával lehetséges.”

## 5.A.2 PORT 02h — Memory Paging Bits

| Bits | Meaning |
|------|---------|
| B7–B6 | LAP3 select |
| B5    | LAP2 select |
| B4–B3 | LAP0 select |
| B2    | LAP1 select |
| B1–B0 | not used |

The values are in chapter 5.2.2.

### 5.A.2.1 Safe Paging Rules

- Never remove U0 from LAP0 during interrupts.  
- Always write P_SAVE (address 0003h) before writing PORT 02h.  
- Interrupt handler restores paging from P_SAVE.

### 5.A.2.2 Common Paging Patterns

#### Access video RAM on LAP2
```
LD A, 50h
LD (0003h), A
OUT (02h), A
```

#### Access EXT/IOMEM on LAP3
```
LD A, 0F0h
LD (0003h), A
OUT (02h), A
```

#### Access cartridge ROM on LAP3
```
LD A, 30h
LD (0003h), A
OUT (02h), A
```

---

## 5.A.3 PORT 03h — EXT/IOMEM Slot Select

| Bits | Meaning                |
|------|-------------------------|
| B7..B6 | CSTL0–CSTL3 select    |
| B3..B0 | Keyboard row to read at port 58h |

Mirror register: **0811h**  
Always update the mirror before writing PORT 03h.

---

## 5.A.4 PORT 0Fh — Video Page Select (TVC 64k+)

| Bits | Meaning                     |
|------|------------------------------|
| B5..B4 | CRT display page           |
| B3..B2 | CPU page for LAP2          |
| B1..B0 | CPU page for LAP1          |

---

# 5.B TVC I/O Port Reference

## 5.B.1 Core Ports

| Port | Dir | Function                         |
|------|-----|----------------------------------|
| 00h  | OUT | Border color                     |
| 01h  | OUT | Printer data                     |
| 02h  | OUT | Memory paging                    |
| 03h  | OUT | EXT/IOMEM slot select (bits 6-7), keyboard row (bits 0-3) |
| 04h  | OUT | Sound pitch, low byte            |
| 05h  | OUT | Sound pitch, high 4 bits; bit 4 tone on; bit 5 sound interrupt enable |
| 06h  | OUT | Video mode (bits 0-1), volume (bits 2-5) |
| 07h  | OUT | Cursor/sound interrupt ACK       |
| 0Fh  | OUT | Video page select (64k+)         |

## 5.B.2 Palette Ports

| Port | Dir | Function |
|------|-----|----------|
| 60h  | OUT | PAL0     |
| 61h  | OUT | PAL1     |
| 62h  | OUT | PAL2     |
| 63h  | OUT | PAL3     |

## 5.B.3 CRT Controller Ports

| Port | Dir | Function                |
|------|-----|--------------------------|
| 70h  | OUT | CRT register select      |
| 71h  | IN/OUT | CRT register data     |

## 5.B.4 Interrupt Ports

| Port | Dir | Function                         |
|------|-----|----------------------------------|
| 58h–5Bh | OUT | Interface interrupt enable/ack |
| 58h  | IN  | Keyboard row                     |
| 59h  | IN  | Interrupt source                 |
| 5Ah  | IN  | Interface card ID                |

---

# 5.C TVC Video System Deep‑Dive

## 5.C.1 Video Modes

| Mode | Bits/Pixel | Resolution | Bytes/Line |
|------|------------|------------|------------|
| G2   | 1          | 512×240    | 64         |
| G4   | 2          | 256×240    | 64         |
| G16  | 4          | 128×240    | 64         |

## 5.C.2 Pixel Encoding

### GRAPHICS 2 (1‑bit)
- 8 pixels per byte  
- palette index = bit value (0 or 1)

### GRAPHICS 4 (2‑bit)
- 4 pixels per byte  
- palette index = 2‑bit value

### GRAPHICS 16 (4‑bit)
- 2 pixels per byte  
- the value is the colour itself (bits I, G, R, B); the palette is not used

## 5.C.3 Video RAM Layout

Video RAM uses 15 KB, last 1 KB unused.

> “Látható, hogy az utolsó használt cím 0BBFFH…”

| Range        | Meaning          |
|--------------|------------------|
| 0000h–3BFFh  | Active video RAM |
| 3C00h–3FFFh  | Unused           |

## 5.C.4 CRT Controller Registers (6845)

| Reg | Meaning               |
|------|------------------------|
| R0  | Horizontal total       |
| R1  | Horizontal displayed   |
| R2  | HSYNC position         |
| R3  | HSYNC width            |
| R4  | Vertical total         |
| R5  | Vertical adjust        |
| R6  | Vertical displayed     |
| R7  | VSYNC position         |
| R8  | Interlace              |
| R9  | Scanlines per row      |
| R10 | Cursor start           |
| R11 | Cursor end             |
| R12 | Screen start high      |
| R13 | Screen start low       |
| R14 | Cursor pos high        |
| R15 | Cursor pos low         |
| R16–17 | Light pen           |

---

# 5.D TVC Keyboard System

## 5.D.1 Keyboard Matrix

The table is in "5.5 Keyboard Matrix".

## 5.D.2 Row/Column Behavior

- CPU selects the row with bits 0–3 of PORT 03h  
- Reads the columns via PORT 58h  
- Bit = 0 means key pressed

## 5.D.3 Modifier Logic

- SHIFT, CTRL, ALT are independent bits  
- Multiple keys can be pressed simultaneously  
- OS performs debouncing in interrupt routine

---

# 5.E TVC Interrupt System

## 5.E.1 Interrupt Frequency

> “314 sor × 64 μs = 20.096 ms”

Cursor interrupt fires every **20.096 ms**.

## 5.E.2 Interrupt Sources

| Source | Description       |
|--------|-------------------|
| Cursor | From CRT          |
| Sound  | From divider      |
| CSTL0–3 | Interface cards  |

## 5.E.3 Interrupt Identification (PORT 59h)

| Bit | Meaning         |
|------|----------------|
| B4=0 | Cursor/Sound   |
| B3–B0 | CSTL3..0      |

## 5.E.4 Interrupt Acknowledge

- Cursor/Sound: write any value to PORT 07h  
- Interface: write B7=0 to PORT 58h–5Bh  

## 5.E.5 Custom Interrupt Handler Template

```
ORG 0038h
DI
PUSH AF
PUSH HL

; custom code here

POP HL
POP AF
EI
JP INT_EXIT   ; system routine at 0B41h
```

---

# 5.F Full OS RAM Variable Map (0800h–0BFFh)

| Addr | Name          | Meaning                 |
|------|---------------|-------------------------|
| 0800h | SYSFLAGS     | System flags            |
| 0801h | KEYBUF       | Keyboard buffer         |
| 0811h | PORT03 mirror | EXT/IOMEM mirror       |
| 0817h | ST_LIMIT     | Stack lower limit       |
| 0819h | HI_MEM       | Highest usable RAM      |
| 081Bh | P3RAM        | U3 RAM test result      |
| 0821h | WARM_FLAG    | Warm reset              |
| 0822h | COLD_FLAG    | Cold reset              |
| 0B13h | PORT06 mirror | Video mode             |
| 0B4Fh | BORDER       | Border color shadow     |

---

# 5.G TVC Assembly Example Routines

## 5.G.1 Clear Screen (GRAPHICS 2/4/16)

```
; The video memory has to be paged in at 8000h, see "Quick Start"
ClearScreen:
    LD HL, 8000h
    LD DE, 8001h
    LD BC, 0BBFFh - 8000h
    LD (HL), 0
    LDIR
    RET
```

## 5.G.2 Plot Pixel (GRAPHICS 2)

```
; Input: E = line 0-239, HL = column 0-511, video memory at 8000h
PlotPixel:
    LD A, L
    AND 7
    LD B, A
    INC B
    SRL H
    RR L
    SRL L
    SRL L               ; HL = byte in the line, 0-63
    LD D, 80h/64        ; DE * 64 = 8000h + 64 * line
    EX DE, HL
    ADD HL, HL
    ADD HL, HL
    ADD HL, HL
    ADD HL, HL
    ADD HL, HL
    ADD HL, HL
    ADD HL, DE
    LD A, 1
.shift:
    RRCA                ; the leftmost pixel is bit 7
    DJNZ .shift
    OR (HL)
    LD (HL), A
    RET
```

## 5.G.3 Read Keyboard

```
; Input: A = row 0-9. Output: A = keys of that row, 1 = pressed
ReadKey:
    LD B, A
    LD A, (0811h)       ; copy of port 03h
    AND 0F0h
    OR B
    LD (0811h), A
    OUT (03h), A
    IN A, (58h)
    CPL
    RET
```

## 5.G.4 Safe Paging Example

```
LD A, 50h
LD (0003h), A
OUT (02h), A
```

## 5.10 Full OS RAM Variable Map (0800h–0BFFh)

**Not verified.** Several addresses of this list contradict the ROM. Prefer chapter "5.F" and, in YATE, the `symbols` tool.

These variables reside in U0 RAM (LAP0) and are used internally by the TV‑Computer OS.

> “Az operációs rendszer változói a 0‑ás memórialapon helyezkednek el.”

### System Flags and Paging

| Address | Name            | Description                           |
|---------|-----------------|----------------------------------------|
| 0800h   | SYSFLAGS        | System state flags                     |
| 0801h   | KEYBUF          | Keyboard buffer pointer                |
| 0802h   | KEYLEN          | Keyboard buffer length                 |
| 0003h   | P_SAVE          | Saved paging state                     |
| 0804h   | IRQ_STAT        | Interrupt enable mask                  |
| 0805h   | INT_DES         | Interrupt device service mask          |
| 0806h   | INT_FLAG        | Internal interrupt flag                |
| 0807h   | INTINC_L        | Interrupt counter low byte             |
| 0808h   | INTINC_H        | Interrupt counter high byte            |
| 0811h   | PORT03_MIRROR   | Mirror of PORT 03h                     |
| 0812h   | PORT05_MIRROR   | Mirror of PORT 05h                     |
| 0B13h   | PORT06_MIRROR   | Mirror of PORT 06h                     |
| 0814h   | PORT07_MIRROR   | Mirror of PORT 07h                     |
| 0817h   | ST_LIMIT        | Stack lower limit                      |
| 0819h   | HI_MEM          | Highest usable RAM                     |
| 081Bh   | P3RAM           | U3 RAM test result                     |

### Warm/Cold Start Flags

| Address | Name        | Description               |
|---------|-------------|---------------------------|
| 0820h   | RESET_FLAG  | Internal reset indicator  |
| 0821h   | WARM_FLAG   | Warm start flag           |
| 0822h   | COLD_FLAG   | Cold start flag           |
| 0823h   | BOOT_MODE   | Boot mode selector        |

### Video System Variables

| Address | Name          | Description                         |
|---------|---------------|--------------------------------------|
| 0830h   | VID_MODE      | Current video mode                   |
| 0831h   | CURSOR_X      | Cursor X position                    |
| 0832h   | CURSOR_Y      | Cursor Y position                    |
| 0833h   | SCR_START_H   | Screen start high (CRT R12)          |
| 0834h   | SCR_START_L   | Screen start low (CRT R13)           |
| 0835h   | CURSOR_H      | Cursor position high (CRT R14)       |
| 0836h   | CURSOR_L      | Cursor position low (CRT R15)        |
| 0837h   | PAL0_SH       | Palette register 0 shadow            |
| 0838h   | PAL1_SH       | Palette register 1 shadow            |
| 0839h   | PAL2_SH       | Palette register 2 shadow            |
| 083Ah   | PAL3_SH       | Palette register 3 shadow            |
| 0B4Fh   | BORDER        | Border color shadow                  |

### Keyboard System Variables

| Address | Name        | Description               |
|---------|-------------|---------------------------|
| 0840h   | KBD_ROW     | Current keyboard row      |
| 0841h   | KBD_COL     | Last read column bits     |
| 0842h   | KBD_SHIFT   | Shift key state           |
| 0843h   | KBD_CTRL    | Control key state         |
| 0844h   | KBD_ALT     | Alt key state             |
| 0845h   | KBD_LAST    | Last key pressed          |
| 0846h   | KBD_REPEAT  | Key repeat counter        |
| 0847h   | KBD_DELAY   | Key repeat delay          |

### Cassette System Variables

| Address | Name       | Description                 |
|---------|------------|-----------------------------|
| 0850h   | CAS_STATE  | Cassette state machine      |
| 0851h   | CAS_ERR    | Cassette error code         |
| 0852h   | CAS_BUF    | Cassette buffer pointer     |
| 0853h   | CAS_LEN    | Cassette buffer length      |
| 0854h   | CAS_TYPE   | File type                   |
| 0855h   | CAS_MODE   | Read/write mode             |
| 0856h   | CAS_SYNC   | Synchronization counter     |

### Serial (RS232) Variables

| Address | Name       | Description                 |
|---------|------------|-----------------------------|
| 0860h   | SER_STATE  | Serial port state           |
| 0861h   | SER_ERR    | Serial error code           |
| 0862h   | SER_BUF    | Serial buffer pointer       |
| 0863h   | SER_LEN    | Serial buffer length        |
| 0864h   | SER_BAUD   | Baud rate setting           |
| 0865h   | SER_CTRL   | Control flags               |

### System Call Workspace

| Address        | Name   | Description                     |
|----------------|--------|---------------------------------|
| 0900h–09FFh    | SYSWS  | OS workspace                    |
| 0A00h–0AFFh    | VIDWS  | Video workspace                 |
| 0B00h–0B0Fh    | KBDWS  | Keyboard workspace              |
| 0B10h–0B1Fh    | PORTWS | Port mirror workspace           |
| 0B20h–0B3Fh    | CASWS  | Cassette workspace              |
| 0B40h–0B4Fh    | INTWS  | Interrupt workspace             |

### Interrupt Exit Vector

| Address | Name      | Description                         |
|---------|-----------|--------------------------------------|
| 0B41h   | INT_EXIT  | OS interrupt exit routine            |


# 6. TVC System Calls (OS Entry Points)

The system is called with `RST 30h` followed by the function number as a byte. Bit 7 of the number is the direction: set
for input. The video functions are described in "System Video Calls". Table for ROM 2.x, from freeTVC's ROM documentation:

| Code | Name | Parameters and result |
|------|------|-----------------------|
| 01h | VID_CHOUT | C = character, drawn at the graphics text position |
| 02h | VID_BKOUT | DE = text, BC = length |
| 03h | BTEXT | B = column, C = row, both from 1 |
| 04h | VMODE | C = 0, 1, 2 for GRAPHICS 2, 4, 16 |
| 05h | CLS | |
| 06h | BABS | DE = Y, BC = X |
| 07h | BREL | DE = change of Y, BC = change of X |
| 08h | BON | |
| 09h | BOFF | |
| 0Ah | FILL | |
| 0Bh | DEFC | C = character, DE = 10 bytes |
| 0Ch | PAL | DE = 4 bytes |
| 91h | KBD_CHIN | waits; C = character |
| 93h | KBD_STATUS | C = FFh if a key is waiting |
| 21h / A1h | ED_CHOUT / ED_CHIN | screen editor, C = character |
| 22h / A2h | ED_BKOUT / ED_BKIN | screen editor, DE = address, BC = length |
| 23h | CPOS | cursor of the screen editor |
| 33h | TONE_SET | DE = pitch, C = volume, B = length in 1/50 s |
| 41h | PAR_CHOUT | printer, C = character |
| 51h / D1h | CAS_CHOUT / CAS_CHIN | cassette, one character |
| 52h / D2h | CAS_BKOUT / CAS_BKIN | cassette, DE = address, BC = length |
| 53h / D3h | CAS_CRTE / CAS_OPEN | |
| 54h / D4h | CAS_CLOSE | |
| 61h / E1h | SER_CHOUT / SER_CHIN | RS232 card |

`RST 30h` returns an error number in A, 0 if there was none.

There are no fixed call addresses in RAM: 0A00h to 0AFFh is the work area of the video system.

# 7. TVC File Formats

The Videoton TV‑Computer uses several file formats for storage on cassette and serial devices.  
Understanding these formats allows an AI agent to generate loadable programs.

---

## 7.1 CAS (Cassette) File Format

A CAS file contains blocks with headers, data, and checksums.

### 7.1.1 Block Structure

| Field        | Size | Description                     |
|--------------|------|---------------------------------|
| Sync bytes   | 2    | 55h, 55h                        |
| Header flag  | 1    | 00h = header, FFh = data block  |
| Filename     | 10   | ASCII, padded with spaces       |
| Start addr   | 2    | Load address                    |
| Length       | 2    | Number of bytes                 |
| Data bytes   | N    | Program data                    |
| Checksum     | 1    | XOR of all bytes                |

### 7.1.2 Notes

- Header block always precedes data blocks.
- Programs load to the address specified in the header.
- Checksum failure triggers CAS_ERR.

---

## 7.2 BIN (Binary) File Format

BIN files are raw binary dumps without headers.

### 7.2.1 Structure

| Field      | Size | Description               |
|------------|------|---------------------------|
| Data bytes | N    | Raw program data          |

### 7.2.2 Notes

- BIN files must be loaded manually or via custom loader.
- No metadata (address, length, filename).

---

## 7.3 BASIC Token Format

TVC BASIC stores programs in tokenized form.

### 7.3.1 Line Structure

| Field      | Size | Description               |
|------------|------|---------------------------|
| Line link  | 2    | Address of next line      |
| Line num   | 2    | BASIC line number         |
| Tokens     | N    | Tokenized BASIC code      |
| 00h        | 1    | End-of-line marker        |

### 7.3.2 Token Examples

| Token | Meaning     |
|-------|-------------|
| 81h   | PRINT       |
| 82h   | INPUT       |
| 83h   | GOTO        |
| 84h   | IF          |
| 85h   | THEN        |

---

## 7.4 Loader Examples

### 7.4.1 BASIC Loader for BIN File

```
10 CLEAR 32767
20 LOAD "PROGRAM.BIN"
30 CALL 32768
```

### 7.4.2 Assembly Loader for CAS File

```
LD HL, buffer
CALL 0A40h     ; CAS_OPEN
CALL 0A43h     ; CAS_READ
JP (HL)
```

---

## 7.5 Notes for the Agent

- CAS is structured; BIN is raw.
- BASIC tokenization is required for generating BASIC loaders.
- Always generate correct checksums for CAS files.

# 6. TVC ROM Routine Index (Compact Summary)

This section provides a high‑level overview of the most important ROM entry points grouped by subsystem.  
Use this list when you need a quick reference.

---

## 6.1 Core System Entry Points

| Address | Name / Description |
|---------|--------------------|
| 0008h   | Error handler (variant 1) |
| 0010h   | Error handler (variant 2) |
| 0018h   | BASIC stack operations |
| 001Bh   | Function call via A |
| 0030h   | Function call dispatcher |
| 0038h   | Main interrupt entry |
| 0B23h   | Function call execution start |

---

## 6.2 Reset / Initialization

| Address | Name / Description |
|---------|--------------------|
| C229h J | Hard reset (RESET button equivalent) |
| C2C2h   | Warm reset |
| C33Eh   | RAM test (initialization) |
| D9EFh J | BASIC full initialization |
| DA19h J | Power‑on screen |
| DA4Fh J | “TV COMPUTER” blinking text |

---

## 6.3 Kernel Routines

| Address | Name / Description |
|---------|--------------------|
| C4B7h | KERNEL 01 — HI‑MEM‑SET |
| C4D0h | KERNEL 02 — SLOT‑ASN |
| C4E2h | KERNEL 03 — IO‑ASN |
| C50Eh | KERNEL 04 — SLOT‑NUM |

---

## 6.4 Video Routines

| Address | Name / Description |
|---------|--------------------|
| C98Fh | General video helper |
| C9AAh | Jump table handler |
| C9C6h | HL divided by 2^B |
| C9F2h | Set 4‑color mode |
| C9F4h | VIDEO 04 — VID‑MODE |
| CA38h | VIDEO 0C — PAL‑DEF |
| CA49h | VIDEO 05 — CLS |
| CA65h | VID address + pixel bits from coordinates |
| CACDh | Write pixel bits |
| CAD7h | VIDEO 07 — B‑REL |
| CADAh | VIDEO 06 — B‑ABS |
| CAEDh | Line drawing routine |
| CBF3h | VIDEO 08 — B‑ON |
| CBFFh | VIDEO 09 — B‑OFF |
| CC05h | PAPER color line byte |
| CC0Dh | INK color line byte |
| CC10h | A‑color line byte |
| CC3Fh | Last addressed pixel color |
| CC86h | VIDEO 02 — VID‑BKOUT |
| CC94h | VIDEO 01 — VID‑CHOUT |
| CCD7h | Raw character output |
| CD2Bh | VIDEO — line start output |
| CD31h | VIDEO — line feed |
| CD48h | VIDEO 0A — PAINT |
| CF2Ch | VIDEO 0B — CH‑DEF |
| CF4Bh | VIDEO 03 — CH‑POS |

---

## 6.5 Editor Routines

| Address | Name / Description |
|---------|--------------------|
| CFA3h | EDITOR 00 — Cursor control |
| CFD4h | EDITOR INIC — Editor init |
| D013h | EDITOR 04 — CU‑FIX |
| D01Dh | EDITOR 03 — CU‑POS |
| D041h | EDITOR 02 — BK‑IN/OUT |
| D052h | EDITOR 01 — CH‑IN/OUT |
| D124h | Printable/control char handler |
| D191h | Cursor left |
| D195h | Cursor up |
| D198h | Cursor right |
| D19Eh | Cursor down |
| D1A8h | Delete to end of paragraph |
| D1CDh | Tab forward |
| D1F7h | Insert line |
| D1FDh | Delete line |
| D205h | Insert character |
| D278h | Delete character |
| D2CBh | Insert new line |
| D311h | Scroll up full screen |
| D31Eh | Scroll from given line |
| D363h | Cursor to next line start |
| D370h | Cursor to paragraph start |
| D384h | Cursor coords → ASCII buffer address |
| D39Ch | Line attributes |
| D3ADh | Char output (mode 2) |
| D3BCh | Char output (mode 4) |
| D3D9h | Char output (mode 16) |
| D420h | ASCII char output |
| D449h | PAPER/INK line bytes |
| D459h | Cursor → VID address |
| D477h | Save character under cursor |
| D491h | Restore saved VID area |
| D4ADh | Clear cursor line |
| D4D3h | Clear character area |
| D4E0h | Scroll up |
| D509h | Scroll down |
| D52Ah | Move character |
| D542h | Move line left |
| D578h | Clear character position |
| D592h | Move line right |

---

## 6.6 Keyboard Routines

| Address | Name / Description |
|---------|--------------------|
| D5ECh | Keyboard init |
| D612h | BILL 03 — Key pressed? |
| D618h | BILL 01 — Key code |
| D62Dh | BILL 00 — Read keyboard |
| D6C7h | Keyboard matrix processing |
| D790h | Shift/Alt/Ctrl state |
| D7A5h | Physical keyboard scan |

---

## 6.7 Printer Routines

| Address | Name / Description |
|---------|--------------------|
| D906h | PRINTER 02 — Print text |
| D90Ch | PRINTER 01 — Print char |

---

## 6.8 Sound Routines

| Address | Name / Description |
|---------|--------------------|
| D933h | SOUND‑INT — Sound interrupt handler |
| D961h | HANG 03 — TONE‑SET |

---

## 6.9 Cassette Routines (ROM)

| Address | Name / Description |
|---------|--------------------|
| D9C8h | CAS‑OPEN/CRTE |
| D9CDh | CAS‑CLOSE |
| D9D2h | CAS‑CHIN/OUT |
| D9D7h | CAS‑BKIN/OUT |
| D9DCh | CAS‑VERIFY |
| D9E2h | Cassette init |

---

## 6.10 BASIC Keyword Entry Points

(Only a few shown here — full list in Section 7.)

| Address | Keyword |
|---------|---------|
| DD65h J | CONTINUE |
| DD80h J | LLIST |
| DD85h J | LIST |
| DD93h J | DELETE |
| DE08h J | NEW |
| DE1Bh J | RUN |
| DE31h J | TRACE |
| E382h J | GOSUB |
| E3B2h J | GOTO |
| E573h J | PRINT |
| E754h J | PLOT |
| E790h J | SET |
| E833h J | SOUND |
| E951h J | LOAD |
| E982h J | SAVE |
| E9D3h J | VERIFY |

---

## 6.11 EXT ROM Routines

| Address | Name / Description |
|---------|--------------------|
| *F2A4h | Serial init |
| *F33Ch | SER‑CHOUT |
| *F359h | SER‑CHIN |
| *F3BAh | SER‑BKOUT |
| *F3C0h | SER‑BKIN |
| *F3FDh | CAS‑OPEN (read) |
| *F4CFh | CAS‑CRTE (write) |
| *F55Bh | CAS‑CLOSE (write) |
| *F566h | Write block |
| *F585h | CAS‑CLOSE (read) |
| *F596h | CAS‑CHIN |
| *F5C1h | Read sector |
| *F605h | CAS‑VERIFY |
| *F633h | CAS‑BKIN |
| *F653h | CAS‑CHOUT |
| *F6ADh | CAS‑BKOUT |
| *F6DEh | Motor control |
| *F707h | CAS‑INIC |
| *F77Bh | Read array |
| *F919h | Read byte |
| *F92Bh | Read half bit |
| *F938h | Read bit |
| *F972h | Write array |
| *FA31h | Write pulses |
| *FA3Dh | Write byte |
| *FA7Ch | Sound interrupt enable |
| *FABDh | Restore system interrupt |
| *FAF7h | CRC calculation |

# 7. TVC ROM Routine Index (Full Structured Summary)

This section summarizes all ROM routines described in the TV‑Computer ROM documentation.  
It is rewritten in original wording and grouped by subsystem for clarity.

---

## 7.1 Core System Entry Points

These routines handle basic OS functions, error handling, and the main interrupt entry.

- Error handlers (two variants)
- BASIC stack manipulation
- Function call dispatcher (A‑based and general)
- Main interrupt entry point
- Function execution start (internal dispatcher)

---

## 7.2 Reset and Initialization

These routines perform cold/warm reset, memory testing, and BASIC initialization.

- Hard reset (equivalent to RESET button)
- Warm reset
- RAM test used during initialization
- Full BASIC initialization
- Power‑on screen and animated “TV COMPUTER” logo

---

## 7.3 Kernel Services

These routines configure memory limits, slot assignments, and I/O routing.

- Set highest usable memory
- Assign interface card to function class
- Configure input/output routing
- Query slot number

---

## 7.4 Video Subsystem

These routines implement all graphics operations, including pixel plotting, line drawing, palette control, and character output.

Categories include:

- Video mode selection
- Palette definition
- Screen clearing
- Coordinate → video address conversion
- Pixel bit manipulation
- Relative/absolute point positioning
- Line drawing
- Pen up/down
- Color byte generation (PAPER/INK/A‑color)
- Character output (raw and formatted)
- Painting/filling shapes
- Character definition
- Character positioning

---

## 7.5 Editor Subsystem

These routines implement the text editor used by BASIC and system utilities.

Functions include:

- Cursor movement (all directions)
- Cursor positioning and fixing
- Line insertion/deletion
- Character insertion/deletion
- Scrolling (full screen and partial)
- Tabulation
- ASCII buffer addressing
- Line attribute queries
- Character output in multiple video modes
- Saving/restoring screen areas
- Clearing character regions
- Moving characters and lines

---

## 7.6 Keyboard Subsystem

These routines handle keyboard scanning, matrix processing, and modifier keys.

Functions include:

- Keyboard initialization
- Check if a key is pressed
- Read key code
- Full keyboard scan
- Matrix processing
- Shift/Alt/Ctrl state detection
- Physical keyboard read

---

## 7.7 Printer Subsystem

- Print text
- Print single character

---

## 7.8 Sound Subsystem

- Sound interrupt handler
- Tone setup routine

---

## 7.9 Cassette Subsystem (ROM)

These routines implement cassette file handling:

- Open/create file
- Close file
- Character I/O
- Block I/O
- Verify block
- Cassette initialization

---

## 7.10 BASIC Keyword Entry Points

Every BASIC keyword has a corresponding ROM entry point.

Categories include:

- Program control (RUN, NEW, CONTINUE, TRACE)
- Listing (LIST, LLIST)
- Editing (DELETE)
- Flow control (IF, THEN, ELSE, FOR, NEXT, GOTO, GOSUB, RETURN)
- I/O (PRINT, INPUT, GET, OUT, POKE)
- Graphics (GRAPHICS, PLOT, SET)
- Sound (SOUND)
- File operations (OPEN, CLOSE, LOAD, SAVE, VERIFY)
- Math functions (ABS, ATN, COS, EXP, INT, LEN, LOG, PI, RND, SGN, SIN, SQR, TAN)
- String functions (VAL, symbol table operations, conversions)

---

## 7.11 BASIC Interpreter Internals

These routines support:

- Token parsing
- Expression evaluation (numeric and string)
- Stack manipulation
- Symbol table management
- Line search
- Line linking
- BASIC line compression
- Random number generation
- Error handling
- Text output
- Numeric output

---

## 7.12 EXT ROM Routines

These routines extend cassette and serial functionality.

Categories include:

- Serial initialization
- Serial character I/O
- Serial block I/O
- Cassette open/create (extended)
- Cassette close (read/write)
- Cassette block I/O (extended)
- Cassette motor control
- Cassette workspace initialization
- Bit/byte/array read/write
- CRC calculation
- Interrupt control for cassette operations

---

# 7.13 Notes for the Agent

- EXT ROM routines require correct paging (LAP3 = EXT).
- Many routines expect workspace variables to be initialized.
- BASIC keyword entry points allow direct invocation of BASIC functionality from assembly.
- Video routines require correct video mode and palette setup.
- Cassette routines depend on timing and interrupt behavior.

# 8. System Video Calls (RST 30h Interface)

The TV‑Computer provides a high‑level system call interface through `RST 30h`.  
These routines are used by BASIC and are compatible with all three graphics modes.

They are not the fastest methods, but they are ideal for initialization and general-purpose tasks.

---

## 8.1 Calling Convention

```
RST 30h
DB <function_code>
```

Parameters are passed in registers as described below.

---

## 8.2 System Video Call Table

| Function | Code | Parameters | Description |
|----------|------|------------|-------------|
| VMODE | 04h | C = mode (0=G2, 1=G4, 2=G16) | Set graphics mode |
| PAL | 0Ch | DE = palette address (4 bytes) | Set palette colors |
| CLS | 05h | — | Clear screen |
| BTEXT | 03h | B = column, C = line | Set text cursor position |
| VID_CHOUT | 01h | C = character code | Write one character |
| VID_BKOUT | 02h | DE = text address, BC = length | Write text block |
| BABS | 06h | DE = Y, BC = X | Set absolute position, 0,0 is the bottom left |
| BREL | 07h | DE = ΔY, BC = ΔX | Set relative position |
| BON | 08h | — | Pen ON (draw pixel) |
| BOFF | 09h | — | Pen OFF |
| FILL | 0Ah | — | Flood fill from current position |
| DEFC | 0Bh | C = char code, DE = 10‑byte matrix | Define character |

---

## 8.3 Example: Set Graphics Mode to GRAPHICS 16

```
LD C, 2        ; GRAPHICS 16
RST 30h
DB 04h
```

---

## 8.4 Example: Write Text

```
LD DE, TextData
LD BC, 12
RST 30h
DB 02h
```

---

## 8.5 Example: Set Pixel Position

```
LD DE, 200     ; Y, from the bottom
LD BC, 100     ; X
RST 30h
DB 06h
```

---

## 8.6 Notes for the Agent

- These calls automatically handle graphics mode differences.
- They are slower than direct video RAM access.
- Useful for initialization, menus, and BASIC‑compatible output.

# 9. CRTC Practical Usage

The TV‑Computer uses a Motorola 6845 CRTC to generate video timing.  
Understanding its behavior is essential for raster effects, smooth scrolling, and advanced graphics.

---

## 9.1 Raster Interrupt Position

The raster interrupt position is defined by CRTC registers:

- **R14** — high byte  
- **R15** — low byte  

The value is a byte offset into the CRTC “character line” space.

### 9.1.1 Formula

```
CharLine = INT(Ypos / 4)
TVLine   = Ypos - (CharLine * 4)
RasterPosAddr = CharLine * 64 + Xpos
```

Where:

- `Ypos` = 0–239  
- `Xpos` = 1–63 (never use 0!)  
- Each CRTC line = 4 pixel rows  
- Each CRTC line = 64 bytes  

### 9.1.2 Setting Raster Interrupt Position

```
; HL = RasterPosAddr
LD A, 14
OUT (70h), A
LD A, H
OUT (71h), A

LD A, 15
OUT (70h), A
LD A, L
OUT (71h), A
```

### 9.1.3 Warning

- **Never set Xpos = 0** — this may cause undefined behavior.
- Recommended: **Xpos = 63** (last byte of the line).

---

## 9.2 Screen Start Offset

CRTC registers:

- **R12** — screen start high byte  
- **R13** — screen start low byte  

The screen start offset scrolls the visible screen vertically.

### 9.2.1 Formula

```
Offset = 0–4095   ; 64 CRTC lines × 64 bytes
```

### 9.2.2 Example: Set Screen Start

```
; HL = offset (0–4095)
LD A, 12
OUT (70h), A
LD A, H
OUT (71h), A

LD A, 13
OUT (70h), A
LD A, L
OUT (71h), A
```

---

## 9.3 Notes for the Agent

- Raster interrupts allow split‑screen effects and per‑line palette changes.
- Screen start offset enables smooth vertical scrolling.
- CRTC lines are **not** pixel lines — each is 4 pixels tall.

# 10. Pixel Encoding Diagrams

The TV‑Computer uses three graphics modes with different pixel encodings.

---

## 10.1 Graphics 2 (512×240, 2 colors)

- 8 pixels per byte  
- 1 bit per pixel  

```
Bit7 Bit6 Bit5 Bit4 Bit3 Bit2 Bit1 Bit0
 P0   P1   P2   P3   P4   P5   P6   P7
```

Pixel value:

- 0 → palette color 0  
- 1 → palette color 1  

---

## 10.2 Graphics 4 (256×240, 4 colors)

- 4 pixels per byte  
- 2 bits per pixel  

```
Bit7 Bit6 Bit5 Bit4 Bit3 Bit2 Bit1 Bit0
 P0b0 P1b0 P2b0 P3b0 P0b1 P1b1 P2b1 P3b1
```

Pixel value:

```
Color = (bit1 << 1) | bit0
```

---

## 10.3 Graphics 16 (128×240, 16 colors)

- 2 pixels per byte  
- 4 bits per pixel  

```
Bit7 Bit6 Bit5 Bit4 Bit3 Bit2 Bit1 Bit0
 P0I  P1I  P0G  P1G  P0R  P1R  P0B  P1B
```

Pixel value:

```
Color = I*8 + G*4 + R*2 + B*1
```

Intensity bit:

- 0 → dark version  
- 1 → bright version  

This produces two blacks in the palette.

---

## 10.4 Notes for the Agent

- Graphics 4 and 16 require bit manipulation for pixel plotting.
- Graphics 2 is simplest but highest resolution.


# 11. PUT IMAGE Example (Sprite Blitting)

This example demonstrates how to copy a small image (sprite) into video RAM.

---

## 11.1 Screen Position Formula

```
Address = 8000h + (Ypos * 64) + Xpos
```

Where:

- Xpos = horizontal byte position (0–63)  
- Ypos = vertical line (0–239)  

---

## 11.2 PUT_IMAGE Routine

```
; HL = image data
; DE = screen address
; A  = image height (lines)

PUT_IMAGE:
LineLoop:
    LD BC, 64        ; bytes per screen line; LDI takes 4 off
    LDI              ; copy 4 bytes (image width = 4)
    LDI
    LDI
    LDI

    EX DE, HL
    ADD HL, BC       ; advance screen pointer by 64 bytes
    EX DE, HL

    DEC A
    JP NZ, LineLoop

    RET
```

---

## 11.3 Notes for the Agent

- This routine assumes Graphics 4 (4 pixels per byte).
- For Graphics 2 or 16, image data must match pixel encoding.


# 12. Screen Position Calculation

Correct screen addressing is essential for drawing, blitting, and scrolling.

---

## 12.1 Formula

```
Address = 8000h + (Y * 64) + X
```

Where:

- `Y` = 0–239  
- `X` = 0–63 (byte position, not pixel position)

---

## 12.2 Examples

### Example 1 — Top-left corner

```
Y = 0, X = 0
Address = 8000h
```

### Example 2 — Middle of screen

```
Y = 120, X = 32
Address = 8000h + (120*64) + 32
```

### Example 3 — Bottom-right corner

```
Y = 239, X = 63
Address = 8000h + (239*64) + 63
```

---

## 12.3 Pitfalls

- X is **bytes**, not pixels.  
- In Graphics 2, 1 byte = 8 pixels.  
- In Graphics 4, 1 byte = 4 pixels.  
- In Graphics 16, 1 byte = 2 pixels.  

---

## 12.4 Notes for the Agent

- Always convert pixel coordinates to byte coordinates before writing.

# 13. CRTC Line Mapping

The CRTC divides the screen into “character lines,” each 4 pixels tall.

---

## 13.1 CRTC Line Height

```
CRTC line height = 4 pixels
```

Thus:

- 240‑pixel screen → 60 CRTC lines  
- 256‑pixel screen → 64 CRTC lines  

---

## 13.2 Mapping Table (Conceptual)

| Pixel Rows | CRTC Line |
|------------|-----------|
| 0–3        | 0 |
| 4–7        | 1 |
| 8–11       | 2 |
| …          | … |
| 236–239    | 59 |
| 240–243    | 60 (extended mode) |
| 244–247    | 61 |
| 248–251    | 62 |
| 252–255    | 63 |

---

## 13.3 Notes for the Agent

- Raster interrupts operate on **CRTC lines**, not pixel lines.
- Screen start offset scrolls by CRTC lines (4 pixels at a time).












