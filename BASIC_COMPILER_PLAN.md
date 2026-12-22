# YATE BASIC Compiler Plan

This plan describes a compiler, built into YATE, that turns standard Videoton TV Computer BASIC programs into Z80 machine
code. The machine code calls the routines of the TVC ROM, version 1.2, for arithmetic, text, graphics and sound. It is a
plan only: there is no compiler code yet.

## 1. Main decisions

1. **The ROM does the arithmetic.** TVC BASIC has one number type, a decimal (BCD) floating point number. The compiled
   program keeps numbers in exactly the ROM's format and calls the ROM's own routines for `+ - * /`, comparison, the
   built-in functions and number-to-text conversion. A compiled program then prints the same digits as the interpreter,
   which is what makes the tests in section 9 possible. The speed gain comes from removing the interpreter's work:
   parsing the program text, reading number literals from ASCII each time, finding variables in a linked list, and
   searching for line numbers.
2. **Control flow is native.** `GOTO`, `IF`, `FOR`, `GOSUB` and `ON` become Z80 jumps and calls; line numbers disappear
   except where the program needs them at run time (`RESTORE n`, error messages).
3. **The tokeniser of the BASIC editor is the front door.** Plain text goes through `PortableTvcBasicProgram.Tokenize`
   first, so the compiler sees the same bytes the ROM would see. Programs read from TVC memory or from a `.cas` file are
   already tokenised.
4. **The compiler is an in-process toolchain**, like the sjasmplus plug-in is an out-of-process one. It implements the
   same `IToolchain` / `IProjectType` / `ILanguage` contracts of `YATE.Ide.Contracts`, so the Project Manager, the build
   service, the Error List, the debugger and the MCP `build` / `load_program` tools work with it without special cases.
5. **No external assembler.** The compiler emits machine code through its own small Z80 emitter (labels, fix-ups, a
   listing). sjasmplus is an optional external tool today and the compiler must work without it.
6. **ROM 1.2 only, checked.** Addresses inside the BASIC interpreter differ between 1.2 and 2.x (the symbol files
   show it: the RST 18h interpreter is at FB82h in 1.2 and F7DBh in 2.2). The compiled program checks the ROM when it
   starts and refuses to run on another version.

## 2. Sources

The ROM addresses in this plan come from these places. Every table row names its source.

| Tag | Source |
|-----|--------|
| [ROM p.N] | Ludányi László: *A TV-Computer ROM programja*, Novotrade 1988, `tvcdoc/TVC_ROM_20190616.pdf`, book page N. It describes the 64k machine with BASIC 1.2. Section 4.2 "Rutingyűjtemény" (p. 451–456) lists the entry points. |
| [SEG p.N] | Baloda László: *BASIC programozási segédlet*, `tvcdoc/basicprogramozasisegedlet.pdf` (scanned), page N. Statements, functions, memory map, symbol table, BASIC stack, machine-code subroutines. |
| [BK p.N] | Baróti Bernadette, Balogh László: *TVC BASIC*, Novotrade, `tvcdoc/tvc_basic_konyv.pdf` (scanned). A tutorial; used for how statements are used in practice. |
| [SYM] | `YATE.Core/Resources/RomSymbols/tvc-sys12.sym` and `tvc-ram.sym` (copied from FreeTVC). |
| [BIN] | Checked during this planning in `Resources/rom_1_2.bin` (the 16 KB SYS ROM, C000h–FFFFh), by reading the dispatch tables and the first bytes of routines. |

Status marks: ✅ confirmed by two sources, by [BIN], or by a Phase 0 test. [TEST] marks a fact checked by
`YATE.Tests/BasicRomContractTests.cs` against the real ROM 1.2 in the emulator (Phase 0, section 10).

A warning about [ROM]: the code listings in the PDF are pictures, so only the comments came out as text. In the routine
list of section 4.2 the text extraction also shifts some descriptions by one row (editor, keyboard, sound, cassette).
For those rows the dispatch tables in [BIN] are the authority.

## 3. What TVC BASIC 1.2 is

### Program storage [SEG p.50] [ROM p.226]

A line is: length byte (line length + 1), 2-byte binary line number, tokenised text, FFh. The program ends with a 00h
length byte. Keywords are single bytes with bit 7 set; `DATA` items, string literals and remarks stay ASCII. Function
names (`SIN`, `LEN`, `CHR$` …) are **not** tokens: they are plain ASCII names that the interpreter finds in the symbol
table, where the ROM's built-in functions are chained after the user's variables [ROM p.287].

Statement tokens of 1.2, from the dispatch table at C067h [BIN]: FFh–D0h, that is `!` `:` `REM` `DATA` `CLOSE` `CLS`
`CONTINUE` `DEF` `DELETE` `DIM` `ELSE` `END` `FOR` `GET` `GOSUB` `GOTO` `GRAPHICS` `IF` `INPUT` `LET` `LIST` `LLIST`
`LOAD` `LOMEM` `NEW` `NEXT` `OK` `ON` `OPEN` `OUTPUT` `OUT` `PLOT` `POKE` `PRINT` `RANDOMIZE` `READ` `RESTORE` `RETURN`
`RUN` `SAVE` `SET` `SOUND` `STOP` `TRACE` `VERIFY` `EXT` `LPRINT`. Secondary tokens C9h–AEh: `AND` `CHARACTER` `DELAY`
`DURATION` `INKEY$` `INK` `MODE` `NOT` `OFF` `ORD` `OR` `PAINT` `PALETTE` `PAPER` `PITCH` `PROMPT` `RATE` `STEP`
`STYLE` `TAB` `THEN` `TO` `VOLUME` `XOR` `ATN` `AT` `USING` `BORDER`, then the operators A8h–95h.

In 1.2 the keyword table at DE6Dh [BIN] [SYM] has placeholders (`!`) where 2.x has `AUTO` `FKEY` `RENUMBER`
`EXCEPTION` (CFh–CAh) and `POLIGON` `RECTANGLE` `ELLIPSE` (ADh–A9h). YATE's tokeniser knows the 2.x names, so the
compiler must reject these tokens with "not in BASIC 1.2".

### Data types [SEG p.10–11, p.50–51]

- **Numbers**: one type, BCD floating point, range about 1E-63 to 0.9999999999E+63. On the BASIC stack a number is 9
  bytes: identifier 09h, 6 mantissa bytes (lowest digit pair first), one 00h guard byte for overflow, then the exponent
  byte (offset 40h, sign in bit 7) [ROM p.55, p.290]. The ROM's constants are 7 bytes (no guard byte) [ROM p.58].
  A numeric variable has 6 data bytes [SEG p.51] [TEST]: the upper 5 mantissa bytes (10 digits) and the exponent.
  FA63h pushes one with 00h as the lowest digit pair; storing one (op `VAR`, FB28h) rounds to 10 digits first, up when
  the lowest pair is 50 or more (F767h) [BIN] [TEST]. Zero is all zero bytes. Exponent bytes 00h–7Eh are valid
  (1E-64 is a number, 7Fh is "Overflow").
  Number literals: F914h keeps only the first **10** significant digits and cuts the rest (no rounding); 1E63 and
  even 0E64 are "Overflow" (the power is checked before the digits); below 1E-64 a literal is 0 [TEST].
  `TvcBasicNumber` (`YATE.Core/Emulation/Basic/`) encodes and decodes all three layouts and parses literals exactly
  as F914h does.
  [BIN] agrees with the stack layout: `SQR` tests `BIT 7,(IY+8)` for the sign, `INT` reads `(IY+8)` as the exponent.
- **Strings**: at most 254 characters. A string variable has a fixed maximum length, 18 by default; a longer one must be
  declared with `DIM` [SEG p.10]. Data bytes: maximum length, current length, characters [SEG p.51]. Because every
  string variable has a fixed size, **no garbage collection is needed** — a big simplification for the compiler.
- **Arrays**: numeric or string, any number of dimensions, first index 0, must be declared with `DIM` before use
  [SEG p.16, p.26]. Data: number of dimensions, then a 16-bit **size** per dimension (largest index + 1; [SEG p.51]
  says maximum index, the dump shows the size), then the elements with the **last index fastest** (`T(i,j)` of
  `DIM T(2,3)` is element `i*4+j`). A numeric element is 6 bytes, a string element is maximum length + 2 bytes
  (maximum length, length, characters) [TEST].
- **Symbol-table entries** [SEG p.50] [TEST]: link to the previous entry (16 bits), name length, name, type byte, data.
  `CHAIN` (1724h) points at the newest entry; the oldest links to F094h, the ROM's own function names. `TOP` (1726h)
  is just past the last entry. Type bytes: numeric 82h (02h after a `NEXT` of it), string 80h, numeric array 03h, string array 01h, string
  declared with `DIM` 00h (bit 7: created by use, without `DIM`). A string variable's maximum length is 18 (12h) unless
  declared.
- **Substrings**: `A$(m:n)` reads a slice; `LET A$(m:n)=…` replaces one, with the rules in the table of [SEG p.17]
  (the slice code is in the string evaluator, [ROM p.327]).
- **Truth values**: -1 and 0 [SEG p.11]. `AND`, `OR`, `XOR`, `NOT` work on 16-bit integers.
- **Operator priority**: `( )`, `^`, `* /`, `+ -`, relations, `NOT`, `AND`, `OR XOR` [SEG p.11] [ROM p.316].

### A ROM quirk the compiler must copy

The interpreter's `XOR` only works on the low byte: the ROM book says so in a comment ("Sajnos, így csak az alsó byte
lett XOR szerinti!", [ROM p.318]). More exactly, the high bytes are ORed and the low bytes XORed: `257 XOR 257` is 256,
`-1 XOR -1` is −256 [TEST]. `XOR` has the priority of `OR` and goes left to right (`1 OR 2 XOR 3` is 0). The compiler
reproduces this, so compiled and interpreted programs agree; a setting for the correct 16-bit `XOR` is not done yet.

## 4. What the compiler supports

### Compiled

| Group | Statements and functions | Notes |
|-------|--------------------------|-------|
| Assignment | `LET`, implied `LET`, string slices on the left | |
| Flow | `GOTO`, `GOSUB`, `RETURN`, `ON … GOTO/GOSUB`, `IF … THEN … ELSE`, `FOR … TO … STEP`, `NEXT`, `END`, `STOP`, `RUN` inside a program (restart) | `GOTO X` is "Not understood" in 1.2 [TEST], so jump targets are constants and need no run-time line table |
| Data | `DIM`, `DATA`, `READ`, `RESTORE [n]` | |
| Text | `PRINT`, `LPRINT`, `;` `,` `TAB` `AT`, `USING`, `INPUT [PROMPT]`, `GET`, `CLS` | `PRINT USING` formats in the EXT ROM (Phase 5) |
| Functions | `ABS ATN CHR$ COS EXP FREE IN INT LEN LOG ORD PEEK PI RND SGN SIN SQR STR$ STRING$ TAN USR VAL VARPTR VERNUM INKEY$`, `^`, `DEF FN` | the 23 chained functions found at EAE2h–F094h [BIN] plus `ATN`, `ORD`, `INKEY$`, which the expression evaluator handles as tokens |
| Machine | `POKE`, `OUT`, `EXT`, `RANDOMIZE` | `EXT n` calls the address in `USRTAB` (0021h) [SEG p.54] [SYM] |
| Graphics | `GRAPHICS`, `PLOT`, `SET` (`INK`, `PAPER`, `BORDER`, `PALETTE`, `STYLE`, `MODE`, `CHARACTER`, `DELAY`, `RATE`, …), `PAINT` | through RST 30h system calls and the system variables the ROM handlers write |
| Sound | `SOUND` with `PITCH`, `DURATION`, `VOLUME` | through `TONE_SET` |
| Files | `OPEN`, `CLOSE`, `INPUT #`, `PRINT #`, `OUTPUT`, `GET #` | Phase 5, through the cassette/card system calls |

### Rejected, with a diagnostic

| Statement | Reason |
|-----------|--------|
| `LIST`, `LLIST`, `DELETE`, `NEW`, `CONTINUE`, `TRACE`, `OK` | They act on the program text, which the compiled program does not have. `TRACE` could come back later as a compiler option that prints line numbers. |
| `LOAD`, `SAVE`, `VERIFY` | They load or save BASIC programs, which would replace the running compiled program. |
| `LOMEM` | It moves the BASIC area [ROM p.263], which the compiled memory layout fixes. |
| 2.x tokens | Not in BASIC 1.2 (section 3). |

### Things that behave differently

- **Speed.** Delay loops such as `FOR I=1 TO 1000:NEXT` finish much sooner. A compiler setting could add a delay per
  loop pass later; not in the first phases.
- **POKEs into the BASIC text**, and machine code that reads the interpreter's state (HL' text pointer, the symbol table
  through `CHAIN`) do not work. The segédlet documents that `USR` code may use HL' as the source pointer and IX as the
  variable area [SEG p.54]; the compiler warns when it sees `USR` or `EXT`.
- **Run-time-only checks** stay at run time, with the ROM's error numbers: `DIM` twice ("Variable declared twice"),
  `NEXT` without `FOR`, `RETURN` without `GOSUB`, out-of-range subscripts.

## 5. Reading the program

1. Plain text (`.bas`, as in the BASIC editor) goes through `PortableTvcBasicProgram.Tokenize`. It handles the
   Hungarian characters, `\xNN` escapes and the `BYTES` / `BYTESOFFSET` / `AUTOSTART` binary tail.
2. The tokeniser needs one addition: a variant that also returns, for each tokenised line, the line of the text file it
   came from, so diagnostics and debug info point at file lines. `Tokenize` itself keeps its behaviour.
3. Tokenised input (TVC memory through the editor's "Read from TVC", or a `.cas` file through
   `PortableTvcProgramFileLoader`) skips step 1; diagnostics then use BASIC line numbers.
4. A **token reader** walks a line the way the ROM's fetch routine FC43h does [ROM p.224]: keyword tokens, `:` as
   statement end, quoted strings, numbers, names (letters, digits and a few signs, first character a letter, `$` for
   strings [SEG p.10]). Names are not case-sensitive (`ab` and `AB` are one variable) [TEST]; the whole name is stored
   with its length, and a keyword inside a name stays a token byte (`LONGNAME` is stored as `L`, E3h, `GNAME`), so the
   token reader must treat such names as the ROM does.
5. A **parser** builds a syntax tree per statement with the ROM's operator priorities. The semantic pass fixes types
   (from `$` and function types), collects variables, `DIM`s, `DATA`, line numbers and jump targets, and reports
   "Type mismatch", "Line missing" (unknown jump target) and unsupported statements at compile time.
6. The binary tail after the program (machine code appended with `BYTES`) is kept at the same address it had
   (19EFh + `BYTESOFFSET`), because programs call it with absolute addresses; the compiled code goes after it.

## 6. Run time

### Registers and the ROM's environment

The ROM's BASIC routines expect: **IY** = BASIC stack pointer (grows down from `HI_MEM`), **IX** = BASIC variable area,
**HL'** = pointer into the program text [SEG p.54] [ROM p.55]. The compiled program keeps IY as the BASIC stack for
expression values, exactly as the interpreter does. It sets HL' and IX only for the few ROM entries that need them, and
never calls a ROM routine that reads the program text (see "Functions" below). Invariant: at the start of each compiled
statement the BASIC stack is empty, which makes errors and tests easy to reason about.

### Numbers

Expressions compile to stack code on the BASIC stack:

- a literal is copied onto the stack from a 7-byte constant the compiler encoded at compile time (a C# encoder, checked
  against the ROM's own conversion F914h in Phase 0);
- a variable is copied onto the stack from its data bytes, and stored back after `LET`;
- operators call the ROM: through `RST 18h` with operation bytes (one byte each, bit 7 set on the last [ROM p.56]), or
  directly by `CALL` to the same routines.

| Address | Routine | Source | Status |
|---------|---------|--------|--------|
| 0018h | `RST 18h` threaded-code interpreter (in RAM, jumps to FB82h) | [ROM p.56, p.368] [SYM] | ✅ |
| C0C7h | `RST 18h` operation table, ops 00h–0Eh | [SYM] [BIN] | ✅ |
| F493h | op 00h `+` : n = n1 + n2 | [ROM p.336] [BIN] | ✅ |
| F5FBh | op 01h `/` | [ROM p.342] [BIN] | ✅ |
| F512h | op 02h `*` | [ROM p.337] [BIN] | ✅ |
| F48Eh | op 03h `-` | [ROM p.335] [BIN] | ✅ |
| F726h | op 04h `NEG` | [BIN] [TEST] | ✅ |
| EA82h | op 05h `Di`: push ROM constant i (index in the next byte; 7-byte constants from C111h) | [ROM p.58, p.289] [SYM] [BIN] | ✅ |
| EA9Fh / EA9Ah | ops 06h, 07h: push X / push Y | [BIN] [TEST] | ✅ |
| EAD2h, EACDh, EAC3h, EABEh | ops 08h, 09h: copy the top into X, Y (it stays); 0Ah, 0Bh: pop it into X, Y | [BIN] [TEST] | ✅ |
| FA92h | op 0Ch `DUP` | [BIN] [TEST] | ✅ |
| FB28h | op 0Dh `VAR`: pop the top number, rounded to 10 digits, into the 6 variable bytes at **HL** (`RST 18h` keeps HL across ops; DE does not survive the ops before it) | [BIN] [TEST] | ✅ |
| EA68h | op 0Eh `NUM`: evaluate a parenthesised numeric expression from the program text | [ROM p.289] [BIN] | ✅ (not used by compiled code) |
| 19C0h, 19C7h | floating point registers X and Y | [ROM p.45] [SYM] | ✅ |
| C111h–C228h | 40 BCD constants (D0 = 0.5 is `00 00 00 00 00 50 3F`, D1 = 1.0) | [ROM p.58] [BIN] | ✅ |
| F693h | compare two numbers; pops both. Z: equal; CY and M: the first pushed is smaller; NZ NC P: larger | [ROM p.344] [TEST] | ✅ |
| F6D7h | compare two strings; pops both; the same flags as F693h (a shorter prefix is smaller) | [ROM p.346] [TEST] | ✅ |
| EF17h | power `^`: n1 ^ n2 from the stack, result pushed | [ROM p.310] [TEST] | ✅ |
| ED8Bh | remainder of n1 / n2 (used by SIN/COS) | [ROM p.303] [TEST] | ✅ |
| F80Eh | number on the stack to text: length at 1930h, characters from 1931h (`BAS_BUFFER`); the number stays. No leading space, `-` if negative, no leading 0 (`.5`), plain up to 10 digits (`1234567890`, `.0000000001`), else `1E+10`, `1.23456789E+10` | [ROM p.352] [TEST] | ✅ |
| F8A1h | read one `DATA`/`INPUT` item from text at HL (spaces skipped, quoted or up to a comma) and push it as a string; HL after the item | [ROM p.354] [TEST] | ✅ |
| F914h | text at **HL** (not HL') to a number on the stack; CY when a number was read, bit 7 of A on overflow | [ROM p.356] [TEST] | ✅ |
| FA1Bh / FA21h | drop a number / a string from the stack | [ROM p.360] [TEST] | ✅ |
| F9F1h / FA08h | push 0 (with the memory check) / set the top number to 1 (does not push) | [BIN] [TEST] | ✅ |
| EAA2h / FA63h / FA7Ch | push a 7-byte constant / a 6-byte variable / a string variable (HL at its maximum-length byte) | [BIN] [TEST] | ✅ |
| FA2Bh | HL, **signed**, to a number on the stack (65535 is -1) | [ROM p.361] [BIN] [TEST] | ✅ |
| FAC3h | pop a number into HL, cut toward 0; -32768…32767, else error 4 "Bad argument" | [ROM p.363] [TEST] | ✅ |
| FB1Ah | pop a number into A, 0…255, else error 4 (FB16h first evaluates an expression from the text) | [ROM p.365] [BIN] [TEST] | ✅ |
| FEBAh | print the top number as `PRINT` does (leading space or `-`, trailing space); the number stays | [ROM p.381] [TEST] | ✅ |
| FF19h | print HL as a number | [ROM p.383] [TEST] | ✅ |
| FE79h | print the length-prefixed text after the `CALL` | [ROM p.380] [SYM] | ✅ |

`AND`, `OR`, `XOR` and `NOT` are done in the compiled code: number to HL (FAC3h), bit operation, HL back to the stack
(FA2Bh), as the ROM does [ROM p.317–318].

Phase 6 (section 10) adds 16-bit integer code that runs while every value is a small integer, where the result is
exactly the ROM's, and falls back to the ROM's arithmetic whenever it could differ.

### Built-in functions

The ROM's built-in functions parse their own argument from the program text: almost all start with `CALL EA68h`
(numeric argument in parentheses) or `CALL EA75h` (string argument) [ROM p.289] [BIN]. The compiled program puts the
argument on the BASIC stack itself and calls the routine **just after that first `CALL`**, at code + 3. The chain was
walked in [BIN]; it starts at F094h and ends at EAE2h, as [ROM p.287] says.

| Function | Code | Compiled entry | Status |
|----------|------|----------------|--------|
| ABS | EAE9h | EAECh | ✅ (`CALL EA68h` first) |
| ATN | EAF1h (not chained, a token) | EAF7h (after `CALL FC43h`, `CALL EA68h`) | ✅ [TEST] |
| CHR$ | EB88h | EB8Bh | ✅ |
| COS | EBA4h | EBA7h | ✅ |
| EXP | EBB5h | EBB8h | ✅ |
| INT | ECACh | ECAFh | ✅ |
| IN | EC71h | EC74h | ✅ |
| IO | ECEBh | ECEEh | ✅ (not in [SEG]'s list; returns a 16-bit word from a table at 1941h [BIN]) |
| LEN | ED07h | ED0Ah (`CALL EA75h` first) | ✅ |
| LOG | ED1Eh | ED21h | ✅ |
| PEEK | EDC6h | EDC9h | ✅ |
| SGN | EE3Bh | EE3Eh | ✅ |
| SIN | EE5Bh | EE5Eh | ✅ |
| SQR | EEC7h | EECAh | ✅ |
| STR$ | EF94h | EF97h | ✅ |
| TAN | EFF8h | EFFBh | ✅ |
| VAL | F03Dh | F040h (`CALL EA75h` first) | ✅ |
| PI | EDE3h | the same: `RST 18h / DB 85h, 22h` pushes constant 22h | ✅ |
| VERNUM | F09Eh | the same: `LD HL,000Ch / JP FA2Bh` | ✅ |
| RND | EDEEh | without argument EDF2h (0…1); `RND(n)` EE05h with n on the stack (a whole number 0…n−1; n ≤ 0 is "Bad argument") [TEST] | ✅ [TEST] |
| FREE | EC4Ch | compiled: free space between the heap end and IY | — |
| USR | F013h | compiled: argument to HL, `CALL`, HL to the stack | — |
| VARPTR | F073h | compiled: the address of the variable's data, known at compile time | — |
| STRING$ | EFABh | jump to EFD7h with the CPU stack holding (top first) AF with the character in A, AF with the count in A, then the return address | ✅ [TEST] |
| ORD | token | EDAFh, string on the stack (error 4 if empty) | ✅ [TEST] |
| INKEY$ | EC89h | EC8Ch, pushes the key or an empty string (uses `KBD_STATUS` 93h, `KBD_CHIN` 91h) | ✅ [TEST] |

The ROM functions work the same in 1.2 whether they are called by the interpreter or by compiled code, so `SIN`, `RND`
and so on give bit-identical results. `RND` keeps its seed at 1709h–170Bh [ROM p.45]; `RANDOMIZE` (E6C7h) ends with
`JP DBB1h` into the interpreter, so it is compiled as a copy of its body: `LD A,R` into 1709h, `INTINC` (0B1Dh) into
170Ah, `CALL E6D8h` [BIN].

### Strings

A string value on the BASIC stack is identifier 01h, a length byte and the characters [SEG p.51]. String variables live
in fixed buffers (maximum length, current length, characters) laid out by the compiler. The runtime library has its own
small routines for concatenation, slices and slice assignment, because the ROM's versions sit inside the expression
parser [ROM p.326–327]; they copy the ROM's rules (length overflow is error 13 "Overflow", the slice rules of
[SEG p.17]). Comparison uses F6D7h.

### Variables

Every variable gets a fixed place, chosen at compile time. The compiler lays each one out **as a real symbol-table
entry** (link to the previous entry, name length, name, type byte, data [SEG p.50–51]) even though the compiled code
reaches it by address. That costs a few bytes per variable and gives:

- `VARPTR` returns the same kind of address as in the interpreter;
- the ROM routines that store into a variable (op `VAR`) work unchanged;
- the debugger and the MCP tools can walk the variables by name;
- after the program ends, `CHAIN` (1724h) and `TOP` (1726h) are restored, so BASIC is not confused.

Arrays declared with constant bounds are laid out at compile time. `DIM` with expressions takes memory from a heap above
the variables at run time; "No memory" (error 6) if it meets the BASIC stack. **As built in Phase 2:** every array is
made by `DIM` when it runs, at `TOP`, whatever its bounds; see Phase 2.

### FOR / NEXT and GOSUB / RETURN

The interpreter keeps FOR and GOSUB entries on the BASIC stack (identifiers 43 and 6 [SEG p.51]) and `NEXT X` / `RETURN`
search that stack, discarding inner entries. The compiler keeps the same semantics with its own **control stack**, a
fixed area of the runtime: a FOR frame holds the variable's address, the limit, the step and the loop address; a GOSUB
frame holds the return address. `NEXT` without a matching frame is error 8 "No FOR", `RETURN` without a frame is error 9
"No GOSUB". The CPU stack is not used for BASIC calls, so the CPU stack depth stays fixed and an error or `END` can
unwind everything at once.

When the compiler can prove that a FOR loop is entered and left only through its `FOR` and `NEXT`, it compiles it as a
plain loop with the limit and step in fixed slots and no frame.

**As built in Phase 2:** the frames live on the BASIC (IY) stack itself, as the interpreter's do, and their first byte
is their size, so the ROM's own frame search (FCE7h: A = the size byte looked for; it walks numbers, strings and frames
and drops what is above the frame; CY at the 0 byte that the start-up puts at the bottom) finds them. A GOSUB frame is
3 bytes (03h, return address); a FOR frame is 23 bytes (17h, the variable's address, the loop address, the step, the
limit). The interpreter's rules, all pinned by the corpus [TEST]: the body runs at least once; the variable is assigned
before the limit is worked out (`FOR I=1 TO I+5` runs 1…6); the step is worked out once; a new `FOR` never removes an
older frame of the same variable (a `GOTO` back to a `FOR` leaks frames until "No memory"); `NEXT` drops everything
above its frame, GOSUB frames too, and `RETURN` drops FOR frames; `NEXT` adds the step, stores the rounded sum and
compares the sum *before* rounding with the limit (step ≥ 0: go on while sum ≤ limit; step < 0: while sum ≥ limit;
`STEP 0` counts as positive). The CPU stack stays flat between statements.

`ON n GOTO/GOSUB` compiles to a jump table.

### DATA / READ / RESTORE

All `DATA` items are collected at compile time into one table, in program order, kept as text exactly as written, with
the start index of each line's items in a line table. `READ` into a number converts the text with the ROM's F914h, so
it behaves like the interpreter (including errors), and `READ` into a string copies the text. `RESTORE n` looks the line
up in the table; error 7 "No DATA" when the items run out.

### INPUT and keyboard

`INPUT` reads a line through the screen editor (`ED_BKIN`, RST 30h function A2h) into the BASIC input buffer (1831h
[ROM p.45]), splits it at commas and converts each item as `READ` does (as built: numbers as `VAL` reads them, never asking again; see Phase 2) (the
interpreter's code is at E1CBh [ROM p.252]; the differential tests of section 9 pin the exact behaviour). F8A1h reads
one item [TEST]. `GET` and `INKEY$` use `KBD_STATUS` (93h) and
`KBD_CHIN` (91h).

### Screen, graphics and sound

The compiled code uses the operating system's documented interface, `RST 30h` with a function byte, not fixed ROM
addresses. The OS dispatcher deals with memory paging and the device tables. The handler addresses are listed for
reference and were read from the dispatch tables in [BIN].

| RST 30h | Name | 1.2 handler | Source |
|---------|------|-------------|--------|
| 01h | VID_CHOUT | CC94h | [ROM p.127] [SYM] [BIN] ✅ |
| 02h | VID_BKOUT | CC86h | [ROM p.127] [SYM] [BIN] ✅ |
| 03h | BTEXT (CH-POS) | CF4Bh | [ROM p.139] [SYM] [BIN] ✅ |
| 04h | VMODE | C9F4h | [ROM p.106] [SYM] [BIN] ✅ |
| 05h | CLS | CA49h | [ROM p.108] [SYM] [BIN] ✅ |
| 06h | BABS | CADAh | [ROM p.113] [SYM] [BIN] ✅ |
| 07h | BREL | CAD7h | [ROM p.113] [SYM] [BIN] ✅ |
| 08h | BON | CBF3h | [ROM p.122] [SYM] [BIN] ✅ |
| 09h | BOFF | CBFFh | [ROM p.122] [SYM] [BIN] ✅ |
| 0Ah | FILL (PAINT) | CD48h | [ROM p.132] [SYM] [BIN] ✅ |
| 0Bh | DEFC (CH-DEF) | CF2Ch | [ROM p.138] [SYM] [BIN] ✅ |
| 0Ch | PAL | CA38h | [ROM p.108] [SYM] [BIN] ✅ |
| 21h / A1h | ED_CHOUT / ED_CHIN | D052h | [SYM] [BIN] ✅ |
| 22h / A2h | ED_BKOUT / ED_BKIN | D041h | [SYM] [BIN] ✅ |
| 23h | CPOS | D01Dh | [SYM] [BIN] ✅ |
| 33h | TONE_SET | D961h | [ROM p.209] [SYM] [BIN] ✅ |
| 41h | PAR_CHOUT (printer) | D90Ch | [SYM] [BIN] ✅ |
| 91h | KBD_CHIN | D618h | [SYM] [BIN] ✅ |
| 93h | KBD_STATUS | D612h | [SYM] [BIN] ✅ |

The register conventions are in `TVCskill.md` §6 (written for 2.x, same function numbers). The statements set the same
system variables as the ROM's statement handlers: `INK` 0B4Dh, `PAPER` 0B4Eh, `BORDER` 0B4Fh, `L_STYLE` 0B4Ch, `L_MODE`
0B4Bh, `DELAY_KEY` 0B65h, `RATE_KEY` 0B67h [SYM], `PITCH` 172Ah [ROM p.45]. Phase 3 read each handler — `GRAPHICS`
E733h, `PLOT` E754h, `SET` E790h, `SOUND` E833h, `PRINT` E573h, `CLS` DFFCh [ROM p.244–281] [BIN, statement table] — to
copy what it does exactly, for example how `PLOT` scales logical coordinates and how a colour number becomes a palette
value.

### Errors

BASIC errors go through `RST 08h` (error number in the next byte), `RST 10h` (error in A unless Z) or FD5Ch (error in A)
[ROM p.376–377] [SYM]. The vectors at 0008h–0012h are in RAM, copied from FB5Bh by BASIC's start-up [SYM] [BIN], so the
compiled program can **redirect them** to its own handler while it runs and put them back afterwards: a handler set
by writing its address to 0013h receives the error number in A from the ROM's own routines [TEST]. FD5Ch itself
resets IY from 171Ah, prints the message and the line at 170Ch, and ends the program (E10Eh) [BIN]. The handler:

1. prints `*** ` and the ROM's message for the number, from the message table at FDC6h (number, length, text, FFh;
   texts use the fragment tokens 8Fh "Cannot ", 90h "No ", 91h "Bad ", 92h "rgument", 93h " missing") [ROM p.378–379]
   [SYM] [BIN];
2. adds the BASIC line number, which the compiled code keeps in a runtime variable updated at the start of each BASIC
   line (an option can switch this off for size, using the debug map instead);
3. resets IY, the control stack and the CPU stack, closes open files, restores the vectors and the symbol-table pointers,
   and returns to BASIC.

Error numbers of 1.2 [ROM p.379] [TEST], through FD5Ch: 1 Not understood, 2 Line missing,
3 Argument missing, 4 Bad argument, 5 Bad subscript, 6 No memory, 7 No DATA, 8 No FOR, 9 No GOSUB, 10 Cannot
CONTINUE, 11 Cannot divide by 0, 12 Cannot READ, 13 Overflow, 14 Type mismatch, 15 Variable declared twice, 16 Bad
file, 17 BASIC corrupted (18 and above also print "BASIC corrupted"). Errors from system calls have bit 7 set and print
as "System error n" (85h prints "System error 133") [ROM p.378] [TEST].

`STOP` and CTRL+ESC: the IRQ handler sets `STOP_FLAG` (0B16h) [SYM]. The compiled code tests it at each line start and
each backward jump (an option, on by default), so a running program can be stopped as in the interpreter.

**As built in Phase 1:** the redirect above is not needed. The compiled code keeps `BAS_START` (170Ch) pointing at a
copy of the current tokenized line (length, line number, text, FFh), stored in the data section; one
`LD HL,line : LD (170Ch),HL` at each line start (6 bytes). The ROM's own FD5Ch then prints `*** message`, lists the line
and ends the program exactly as the interpreter does, and `STOP` is `LD A,F5h : JP FD5Ch`. CTRL+ESC is `CALL FF9Dh` at
each line start: it clears `STOP_FLAG` and prints `STOP at line n` from 170Ch when the flag is set (bit 2 of 1700h, which
the start-up sets). Both are options (`TrackLines`, `StopKey`, on by default). `END` and the end of the program jump to
E10Eh as the interpreter's `END` does; it resets the stack and prints `ok`, so the program never returns to `USR`, and
starting it with `PRINT USR(n)` (the debugger's start) prints no number. The differential tests compare these screens.

### Runtime library

The runtime is written in C# as calls to the compiler's Z80 emitter, one method per routine, and only the routines a
program uses are linked in. Planned routines: start-up and ROM check, exit, error handler, control stack (FOR/GOSUB),
string assign/concat/slice/compare glue, array index (with "Bad subscript"), `DATA` reader, `INPUT` line splitter,
`PRINT` item formatting (column tracking for `,` and `TAB`), heap for `DIM`, `STOP_FLAG` test.

## 7. Memory layout and output

### Layout (64 KB machine; 32 KB works the same with `HI_MEM` = 7FFFh)

| Address | Content |
|---------|---------|
| 0000h–19EEh | system and BASIC work areas, untouched [ROM p.15–45] [SYM] |
| 19EFh | a one-line BASIC loader, then 00h [SYM `BASIC_AREA`] |
| (19EFh + `BYTESOFFSET`) | the program's own binary tail, if it had one |
| 1A00h or after the tail | runtime library, compiled code, constants, string literals, `DATA` table, line table |
| then | variables (symbol-table entries), control stack, `DIM` heap |
| up to `HI_MEM` | free memory, then the BASIC stack (IY) growing down from `HI_MEM` (0B19h [SYM]) |

Code and the data passed to system calls must stay below 8000h: video memory is paged in at 8000h while the ROM draws
(`TVCskill.md`, "Video memory"). That leaves 26 KB (1A00h–7FFFh) for code; the compiler reports the size and fails
clearly if code would cross 8000h. Variables and arrays may go above.

The loader line follows the existing convention (`TVCskill.md`: `PRINT USR(6656)`, entry 1A00h; an example is in
`FlashFolder/tvc256k++/setmousespd/basic-header.asm`). `PRINT USR` prints the returned number, so the compiler uses
**`1 IF USR(n) THEN END`** instead: `RUN` then prints nothing and makes no variable, whatever HL holds [TEST]
(`X=USR(n)` is quiet too, but leaves `X`). `RUN` sets `TOP` (1726h) to the end of the BASIC text, below the compiled
code, and the ROM's memory check (FC8Eh) only keeps 256 bytes between `TOP` and IY, so the runtime's start-up moves
`TOP` past its own code and data; variables typed after the program ends then go above it [TEST]. At the USR entry
IX = 1700h and IY = (171Ah) = `HI_MEM` [TEST].

### Output

| Output | How |
|--------|-----|
| Straight into the emulator | the segments go through `IEmulatorMemory` / `ProgramDebugger.Load` and start like other machine code (the existing `PRINT USR` path). This is "Compile and run". |
| `.cas` | the loader line + code wrapped by `PortableTvcCasWriter.Wrap(…, autoStart: true)`; `LOAD` then `RUN` (or autostart) on a real TVC with ROM 1.2. |
| `.bin` | the raw image, as for assembly projects (`BuildService.WriteOutputAsync`). |
| `.lst` | a listing in sjasmplus `--lst` layout, with the BASIC line as a comment before its code, so `ListingFile` can show and debug it without the project. |
| debug map | see section 8. |

## 8. YATE integration

### Projects

| Piece | What it is |
|-------|------------|
| `YATE.Basic` (new, UI-free class library) | token reader, parser, semantic pass, code generator, Z80 emitter, runtime library, linker, debug info. References `YATE.Core` (tokeniser, CAS writer) and `YATE.Ide.Contracts`. |
| `YATE.Ide.Plugin.TvcBasic` (new) | the IDE plug-in, like `YATE.Ide.Plugin.Sjasmplus`: `IYateToolPlugin` with `Compiler | Language`, an `ILanguage` for `.bas` (reusing `YATE.AvaloniaHost/Assets/TVCBasic.xshd`, moved to the plug-in), an `IProjectType` "TVC BASIC program (compiled)" with main file `main.bas` and target `tvc-cpu`, an `IToolchain` that calls `YATE.Basic` in-process. Its `ConfigurationSchema` holds the options: XOR compatibility, line tracking for errors, CTRL+ESC test, listing. |
| `YATE.AvaloniaHost`, `YATE.Cli` | reference the new plug-in as they reference the sjasmplus one. |

### User interface

- **New Project** offers the BASIC project type; **Build** works as for assembly: Error List with file and line,
  Output window, `.cas` / `.bin` in the project folder (`AsmProject.OutputFormat`).
- **BASIC editor pane** (`BasicEditorPane`, `BasicEditorPaneViewModel`): next to "Send to TVC" a **Compile and run**
  button compiles the editor text without a project, loads it and starts it. It raises an event that `MainWindow`
  handles, like `SendToTvcRequested` today; errors go to the Error List.
- The IDE's `.bas` files (`IdeController.NewBasicSourceCommand`) open in the code editor with BASIC highlighting.

### Debugging

The toolchain returns an `IDebugInfo`:

- `TryGetLocation(address)` → the `.bas` file and its text line, for every compiled statement (several statements on a
  line map to the same line; the map also keeps the statement index for a later "step by statement");
- `TryGetAddress(file, line)` → the first instruction of that BASIC line, so breakpoints in the `.bas` file and "step
  by source line" work through the existing `SourceBreakpoints` and `ProgramDebugger`;
- `Symbols`: variables by BASIC name (`A`, `NAME$`, `T()`), BASIC lines as `L100`, runtime routines as `rt_…`
  (`IsLabel` false for variables, so the disassembler does not show them as code labels).

Additions:

- a decoder for the ROM's BCD numbers in `YATE.Core` (also used by the tests), and a "BASIC number" display format in
  the Watches and Memory panes;
- the debug map is also written next to the output (sjasmplus SLD layout, so `SjasmplusSldParser` can reload it, if
  the subset turns out to be enough in Phase 2; else a small JSON file).

### MCP and command line

- `build` accepts a `.bas` file or a BASIC project, with `source` to write the file first, and returns errors with file
  and line or the segments, as for assembly. The MCP server already takes a list of project types
  (`new SjasmplusPlugin().ProjectTypes` in the tests and the CLI); the BASIC project type joins that list.
- `load_program` with no path loads and starts the last build, as today.
- A new read-only tool `basic_variables` lists the compiled program's variables with decoded values (from the debug
  info and memory).
- `guide` (`TvcGuide`) gets a section on the compiler: what is supported, how to compile and debug.
- `yate build program.bas` on the command line.

## 9. Testing

All tests use `TvcTestMachine` with `PortableTvcRomVersion.Basic12` (its default is 2.2). Input is timed in emulated
frames, so runs are repeatable.

1. **ROM contract tests (Phase 0).** Small machine-code shims call each ROM entry in the tables above and check the
   result: for example, push two constants, call F493h, decode the stack. Each ❓ in this plan becomes a test or is
   removed from the plan.
2. **Number encoding.** The C# encoder of literals against the ROM's F914h for thousands of random and edge-case
   literals (0, negative zero, 1E63, 1E-63, 12-digit mantissas, rounding).
3. **Unit tests** of the token reader, parser and semantic pass: priorities, types, slices, every rejected statement,
   diagnostics with the right line.
4. **Differential tests**, the main safety net. A corpus of BASIC programs in `YATE.Tests/TestData/Basic/`. For each:
   - run it in the interpreter: tokenise, load, type `RUN`, run frames until the prompt returns;
   - compile it, load it, start it, run frames until it returns;
   - compare the text screen (`ReadScreen`), and where the program draws, the picture (`FrameHash`), and where it plays
     sound, the note list from `SoundAnalysis` (timing differs, notes do not). For `LPRINT`, the printer output.
   The corpus covers arithmetic and `PRINT` formatting, every function, strings and slices, arrays, loops (including
   `NEXT` out of order and jumps out of loops), `GOSUB` nesting, `DATA`, `INPUT` (keys typed by the test), every error
   message, graphics and sound statements.
5. **Error tests**: the same `*** message` in both, with the BASIC line.
6. **IDE and MCP tests**, like `BuildTests`, `McpTests` and `DebugInfoTests`: build a `.bas` project, breakpoint on a
   BASIC line, step by line, `basic_variables`.
7. **Speed report** (not a pass/fail test): frames to finish for a few benchmark programs, interpreted against compiled.
8. **Real programs** (optional, skipped when the files are missing, like `SjasmplusFactAttribute`): compile a folder of
   existing TVC BASIC programs and count which statements stop them, to choose what comes next.

## 10. Phases

### Phase 0: ROM contract and groundwork

- Contract tests for every address in this plan; fix or drop each ❓.
- Find the inner entries for `STRING$`, `ORD`, `INKEY$`, `RND`, and the result conventions of F693h, F6D7h, F80Eh,
  FEBAh.
- Dump a numeric, a string and an array variable after `LET` / `DIM` in the interpreter to fix their exact layout.
- Find a loader line or exit path that returns to BASIC without printing.
- BCD encoder and decoder in `YATE.Core`, tested against F914h.

*Done when:* every address the plan relies on is ✅ with a test, and the layout questions are answered in this file.

*Done* (December 2026): `YATE.Tests/BasicRomContractTests.cs` checks every ROM entry above, the variable layouts, the
quiet loader, error redirection and F914h against `TvcBasicNumber` for about 400 literals (random and edge cases);
`YATE.Tests/TvcBasicNumberTests.cs` tests the encoder alone; `YATE.Tests/BasicRom12.cs` is the harness (a small Z80
code builder, run through `PRINT USR` on ROM 1.2). Found on the way: YATE's `PortableTvcBasicProgram.TokenMap` names
the error-text fragments 90h–94h one place off (8Fh is "Cannot ").

### Phase 1: First program end to end

- `YATE.Basic` and `YATE.Ide.Plugin.TvcBasic` projects; tokeniser addition with source-line map; token reader, parser;
  Z80 emitter with listing; layout; loader line; `.cas` and `.bin`.
- Statements: `LET` (numbers), `PRINT` (numbers, string literals, `;` `,`), `GOTO`, `IF … THEN` with a line number or
  statements, `END`, `REM`, `!`; arithmetic and relations.
- Error handler with line numbers; ROM check at start; CTRL+ESC.
- Debug info (line ↔ address); "Compile and run" in the BASIC editor; New Project type.
- Differential test harness with the first programs.

*Done when:* a counting loop written with `IF`/`GOTO` compiles in the BASIC editor, runs, prints the same screen as the
interpreter, stops on a breakpoint set on a BASIC line, and its `.cas` loads in a freshly powered-on emulator.

*Done* (December 2026), uncommitted:

- `YATE.Basic`: `BasicLexer` (reads the tokenized line), `BasicParser` (syntax tree in `Syntax.cs`), `CodeGenerator`,
  `Z80Emitter` (labels, fix-ups, sjasmplus-style listing that `ListingFile` reads), `Rom12` (addresses), `BasicCompiler`
  (loader line, image, `.cas`, size check below 8000h), `BasicDebugInfo` (line ↔ address, L*n* labels, variables by
  name). `PortableTvcBasicProgram.Tokenize(text, sourceLines)` gives the text line of each BASIC line.
- `YATE.Ide.Plugin.TvcBasic`: `.bas` language (the editor's TVCBasic.xshd, embedded), project type
  "TVC BASIC program (compiled)" (`tvcbasic-tvc`, main.bas) and an in-process toolchain that also writes
  `build/main.cas` (starts itself after `LOAD`) and `build/main.lst`; settings `tvcbasic.trackLines`, `tvcbasic.stopKey`.
- IDE: *New BASIC Project…* in the Assembly IDE menu; a *Compile and run* button in the BASIC editor (errors go to the
  Error List; the code is started through the debugger, as *Build and run* does). The segments start at the code entry,
  so the debugger's `PRINT USR` start runs it; the loader line is only in the `.cas`. The breakpoints in the editor's
  margin stop this program too (`CompiledBasicBreakpoints` gives each a second one at the line's code), and *Step line*
  steps it.
- `YATE.Tests/BasicCompilerTests.cs`: differential tests over `TestData/Basic/*.bas` (counting loop, arithmetic,
  branches, a ROM error, `STOP`), CTRL+ESC, variables left for BASIC, a second `RUN`, the `.cas` in a fresh machine, a
  breakpoint on a BASIC line, the toolchain, diagnostics with text lines, the listing.

Found on the way, now in the tests:

- ROM 1.2 allows a sign only at the start of an expression or after `(`: `2*-3`, `2+-3`, `--4` and `2^-1` are
  "Not understood". `-2^2` is −4 and `^` goes left to right (`2^3^2` = 64). Only one relation per expression:
  `1<2<3` is "Not understood". The compiler follows this.
- YATE's tokeniser writes `=<`, `><` and `=>` as one token (A3h, A5h, A6h), which ROM 1.2 rejects in a program line
  ("Not understood") although it accepts them typed in direct mode. The compiler reports them and names `<=`, `<>`,
  `>=` instead. Follow-up: check what the real tokeniser of ROM 1.2 stores for them.
- `AND`/`OR` need values in −32768…32767 (else "Bad argument") and cut fractions toward 0.
- After an error the interpreter prints no `ok`; the test harness waits for the screen to settle instead.

### Phase 2: The core language

- Strings (variables, `DIM` lengths, concatenation, slices, slice assignment, comparison), arrays, `FOR`/`NEXT` with the
  control stack, `GOSUB`/`RETURN`, `ON`, `DATA`/`READ`/`RESTORE`, `INPUT`, `GET`, `DEF FN`, `STOP`, `RUN`.
- All functions of section 4; `RANDOMIZE`; `POKE`, `OUT`, `EXT`, `USR`, `VARPTR`, `FREE`.
- Every run-time error of section 6.

*Done when:* the differential corpus for the core language (about 60 programs) passes, including every error message.

**Done (Phase 2).** All of the above is compiled except `FREE`'s value, which is the ROM's (IY − TOP − 256) and so
differs from the interpreter's because the layout differs. The corpus has 63 programs (`TestData/Basic/*.bas`, typed
input in `name.in`), each run in the interpreter and compiled with the screens compared; all pass, with every run-time
error of the core language: Bad argument, Bad subscript, No memory, No DATA, No FOR, No GOSUB, Cannot divide by 0,
Cannot READ, Overflow, Variable declared twice. A further test stops a program waiting in `INPUT` with CTRL+ESC.

How it is built:

- `YATE.Basic/CodeGenerator.cs` (lines and statements), `CodeGenerator.Expressions.cs`, `CodeGenerator.Runtime.cs`
  (the runtime routines, written only when used) and `CodeGenerator.Data.cs` (layout). `Z80Assembler.cs` turns one
  line of Z80 text into bytes, so the runtime routines are written as assembler text (`_code.A("LD A,(IY+1)", …)`),
  with labels and `label+n` operands.
- **Parsing.** The parser first finds the array names (from `DIM`) and the `DEF` functions of the whole program
  (`ProgramNames`), because they decide how a line reads. Statements are a flat list per line; `IF` and `ON` jump, when
  false, past the first `ELSE` later in the line, whatever `IF` it belongs to, as the ROM does; an `ELSE` reached by
  running jumps to the end of the line. `ELSE` is accepted only at the start of a statement on a line with an `IF` or
  `ON`, and `ELSE n` is `GOTO n`.
- **Strings.** Literals are pushed with FA7Ch; string variables are symbol-table entries (type 80h, then maximum length,
  length, characters) with the maximum 18 or the constant of `DIM A$*n` (0…254). Concatenation, slices and slice
  assignment are runtime routines; comparison is F6D7h, assignment FB41h ("Overflow" when too long).
- **Arrays.** `DIM` makes every array at `TOP` when it runs (bounds may be expressions), with a header of the number of
  dimensions, the element size and the sizes; a 2-byte pointer per array (0 until `DIM`) is in the runtime state.
  Arrays are not linked into `CHAIN`, so BASIC does not see them after the program.
- **Runtime state.** After the variables' entries, the template also holds the array pointers, the flags of `DIM A$*n`
  and `DEF` ("Variable declared twice" the second time), the `DEF` parameters (local, 6 bytes or a string of 18), and the
  `DATA` pointer. Start-up and `RUN` copy it, reset `TOP` and the BASIC stack, and jump to the line.
- **DATA.** One table of the `DATA` texts as written, each ending with FFh (cut at an unquoted `!`), the last with 00h;
  `READ` reads an item with F914h (numbers) or F8A1h (strings), then skips spaces and needs `,` or the end ("Cannot
  READ" otherwise). `RESTORE n` starts at the first `DATA` at line n or after it.
- **INPUT** prints the prompt (the ROM's "? " at E2EBh, or `PROMPT` text), reads a line with FF4Fh, and reads each item
  as the interpreter does: numbers with F914h and EC7Fh, as `VAL` reads them ("12X" is 12, "X" is 0, 1E70 is the largest
  number), strings with F8A1h; missing items are 0 or empty, extra ones are ignored, and nothing is asked again.
- **DEF FN** bodies are subroutines; the argument goes into the parameter's slot. While the body runs, the `DEF`'s line
  is the current line, because the interpreter names that line in an error inside the body. A function that calls
  itself, at any depth, compiles to "No memory", as the interpreter ends.
- Line tracking: `GOSUB` returns and `FOR` loop starts set the current line again, so an error after them names the
  right line.

Found on the way, now in the tests or the notes above:

- `RND(n)` gives 0…n−1, not 1…n. `XOR` ORs the high bytes (section 3).
- Slices: indexes are cut toward 0 (`A$(1.9:2.9)` is `A$(1:2)`); a first index below 1 counts as 1; a last index past
  the end is the end; an empty result when the first is past the last or past the end. They work on any string
  (`"HELLO"(2:3)`, `CHR$(65)(1)`, `A$(2:3)(2)`). Slice assignment: left(s, m′−1) & x & the rest after max(n, m′−1),
  m′ = min(max(m, 1), len+1): `A$(2:3)="XYZ"` on HELLO gives HXYZLO, `A$(7:8)="X"` gives HELLOX, `A$(3:1)="X"` gives
  HEXLLO; "Overflow" if the result is longer than the maximum.
- `&` joins strings; `+` on strings is "Type mismatch". A comparison of strings is allowed in `IF`, in a number
  expression and in parentheses, but not right after a string in `PRINT` (`PRINT "A"="A"` is "Not understood").
  Strings compare by length first (F6D7h compares the length bytes before the characters).
- Arrays: subscripts are cut toward 0; out of range is "Bad subscript"; `DIM` of a negative bound or of a string length
  over 254 is "Bad argument"; `DIM A(20000)` is "No memory".
- `ON n`: n is cut toward 0; 0, negative or past the list is "Bad argument", unless an `ELSE` follows on the line.
- Interpreter bugs that the compiler does not copy, kept out of the corpus: after a call of a string `DEF` function or
  of a `DEF` function without a parameter, the interpreter goes on reading the line at the wrong place, so anything
  after the call on the same line (`;`, `:`) gives "Bad argument". Using an array before its `DIM` reads `A(1)` as `A`
  and `(1)`; compiled, it is "Bad subscript". A string variable used before its `DIM A$*n` makes that `DIM` "Variable
  declared twice" in the interpreter; compiled, the length is fixed when compiling.

Follow-ups:

- `DIM A$*n` needs a constant n; a different n in two `DIM`s of one string is a compile error.
- Two `DIM`s of one array with different numbers of dimensions are checked only when the program runs ("Not
  understood" from the element routine); otherwise the number of subscripts is checked when compiling.
- The debugger's Symbols and Watches read every variable as 6 number bytes; string variables need their own view
  (Phase 4).
- `OUT` and `EXT` with a function in `USRTAB` have no differential test (they act on hardware or need machine code);
  `EXT 7` ("Bad argument") has.

### Phase 3: Screen, graphics and sound

- `CLS`, `GRAPHICS`, `SET …`, `PLOT`, `PAINT`, `SOUND`, `PRINT AT`, `TAB`, `LPRINT`, `INKEY$`, copied from the ROM
  handlers.

*Done when:* graphics and sound programs (for example the circle, spiral and piano examples of [BK p.47–70]) give the
same picture and the same notes compiled and interpreted.

**Done (Phase 3).** All of the above is compiled (`INKEY$` already was). The scanned BASIC book has no text layer, so
the corpus has programs of the same kind written for the tests: `gfx_plot`, `gfx_paint`, `gfx_set`, `gfx_modes`,
`gfx_character`, `gfx_circle`, `gfx_spiral`, `snd`, `snd_scale`, `print_at`, `err_graphics`, `err_sound`, `err_set`.
The corpus test now also compares, for every program without typed input, the rendered picture (a hash; on a
difference both pictures are written as `.ppm` files to `%TEMP%\yate-basic-pictures`) and the sound register writes,
taken when the program comes back to the prompt's code (DADAh, reached after END, an error message or STOP, before the
cursor blinks). A further test logs the printer in both runs and compares what `LPRINT` sent. Breaking `BON` or the
pitch on purpose makes these tests fail.

What the ROM handlers do, as copied (`CodeGenerator.cs`, `Graphics`, `Plot`, `Set`, `SetBytes`, `Sound`):

- **CLS** is `RST 30h` CLS, then `RST 10h` (error if the call failed). **GRAPHICS n** pops a byte; 2, 4, 16 give VMODE
  0, 1, 2, anything else "Bad argument".
- **PLOT** is a list of system calls. `x,y` (each −32768…32767) is BABS with BC = x, DE = y, the pen as it is; `;`
  puts the pen down (BON) and `,` lifts it (BOFF), alone or after a point; a point followed by neither is drawn as a dot
  (BON, BOFF); `PAINT` is FILL, then a dot. `PLOT` alone is a dot. The pen stays as the statement leaves it, so
  `PLOT 10,10;` then `PLOT 20,20` draws a line. After a point only `;`, `,` or the end may follow (the ROM skips the next
  token otherwise; compiled, it is an error).
- **SET** takes settings separated by `;`. `MODE`, `STYLE`, `INK`, `PAPER`, `DELAY`, `RATE` store a byte at 0B4Bh,
  0B4Ch, 0B4Dh, 0B4Eh, 0B65h, 0B67h; `BORDER n` stores 2n at 0B4Fh. `PALETTE` and `CHARACTER code` read up to 127
  bytes into 1941h, zero the rest of the 127 (after all 127 the ROM writes one zero more), and call PAL (0Ch) or DEFC
  (0Bh) through `SYSCALL_AGAIN` (001Eh, the function at 001Fh), DE = 1941h, C = the code. `SET n,…` (a raw system
  call) is not compiled.
- **SOUND** starts each statement from pitch 0D15h (172Ah), volume 7 and duration 50 (002Ch, 002Dh) and sets `SND_IRQ`
  (0B15h) to FFh. `PITCH` is stored, then a negative one is "Bad argument"; `DURATION` and `VOLUME` are bytes. Settings
  are separated by `,`; the tone (TONE_SET with DE = pitch, BC = (002Ch)) starts at a `;` or the end, and `SND_IRQ` is
  cleared after it and at each `;`. `SOUND` alone plays the default tone; `SOUND;` plays none.
- **PRINT / LPRINT** set the channel at 1705h (`IX+5`) to 20h (screen) or 40h (printer). `AT row,col` must come first,
  followed by `,` or `:` (the colon belongs to the PRINT: `PRINT AT 5,10:"HELLO"`), or end the statement; after it a
  new line is printed at the end unless a `;` or `,` ends the items. `TAB(n)` may stand among the items. Both pop their
  bytes and call E68Bh (C = row, 0 for TAB; B = column), which calls CPOS only when the channel is 00h or 20h, so they
  do nothing in `LPRINT`. `AT` after an item is "Not understood" in the interpreter and an error when compiling.

Found on the way:

- `SET CHARACTER code,"text"` fails in the interpreter ("System error 248"): the string routine changes C, the code.
  Strings in `SET PALETTE` and `SET CHARACTER` are therefore not compiled; the bytes must be given.
- `Type()` of the test machine runs frames itself, so a short compiled program can end while RUN is being typed; the
  breakpoint for the picture is set before typing, and `Type`'s own stop is looked at.

### Phase 4: Debugger and LLM tools

- Variables in Symbols and Watches with the BASIC number format; `.lst` and the saved debug map; step by BASIC line in
  the UI; MCP `build` / `load_program` / `basic_variables`; CLI `build`; `guide` text.

*Done when:* an MCP client can compile a `.bas`, set a breakpoint on a BASIC line, run to it, read a variable by name,
and fix a compile error from the returned diagnostics — covered by tests like `McpTests`.

**Done (Phase 4).** `YATE.Tests/BasicMcpTests.cs` drives the MCP server as a client does: `build` of a `.bas` with an
error (`prog.bas(7): error: Line 70: …`), the fixed `build`, `load_program`, a breakpoint on `prog.bas:4` and on `L60`,
`run`, `step` by line, `basic_variables` with names (`A I N$ T(1)`) and without, `symbols`. Other tests load the `.cas`
with its saved debug file and stop on a line, read the saved file back, and read compiled arrays and the symbols'
comments.

- **Debug information** (`BasicDebugInfo`): lines (BASIC number, text line, address), variables with their kind
  (number, string, number array, string array) and address, the `L`*n* and `rt_…` labels. Arrays are in the symbols as
  `T()`, at their pointer. `IDebugInfo` gained `DescribeSymbol`, a default method, so the Symbols pane and the MCP
  `symbols` tool say "BASIC number variable (6 bytes)", "BASIC string variable: maximum length (18), length,
  characters", "BASIC number array: pointer set by DIM", "BASIC line 60" or "BASIC runtime".
- **Saved debug map**: the toolchain writes `build/main.debug.json` beside `main.lst` and `main.cas` (JSON, the `.bas`
  relative to it; the SLD layout has no place for the variables' kinds). `DebugFile.Load` reads it, so `load_program`
  with `debug_info` (and `yate run --debug-info`) can debug a compiled program loaded from its `.cas`. The `.lst` was
  already written in Phase 1.
- **Variables.** Numbers and strings of a compiled program are in BASIC's chain while it runs, so the debugger
  session's reader (`TvcBasicVariables`) reads them as for the interpreter; `TvcBasicVariables.ReadCompiledArray` reads
  the compiler's arrays (pointer → dimensions, element size, sizes, elements) and `BasicDebugInfo.ReadVariables` puts
  both together. The **BASIC Variables** pane uses it when the loaded program is compiled, and says which line the
  compiled program is in. The **Watches** pane shows a compiled program's variables and elements by name (`A`, `N$`,
  `T(2)`) with their BASIC values, and `expression,basic` reads the 6 bytes at any address as a BASIC number. This
  closes the Phase 2 follow-up about string variables.
- **MCP**: `build` takes a `.bas` (and `source` for it); a single file's project type is chosen by the extension of the
  types' main file (`ProjectFiles.Open(path, projectTypes)`). For BASIC the report lists the lines with their addresses
  and the variables instead of the runtime's labels. `load_program` without a path loads the build and refuses it with a
  clear message on a machine without ROM 1.2. New read-only tool `basic_variables`: the variables with decoded values,
  or the ones named; it works for interpreted programs too. The server instructions mention the compiler; `guide` has
  a last chapter, "Compiling BASIC programs" (`YATE.Automation/Mcp/TvcBasicGuide.md`, embedded), so `TVCskill.md` is
  unchanged.
- **CLI**: `yate build program.bas` (and `run`, `debug`, `mcp`) know the BASIC project type. `yate run program.bas` still
  gives the text to the interpreter. Diagnostics without a line no longer print `(0)`.
- **Step by BASIC line** in the UI is the existing step by source line of the code editor (Phase 1 debug info), and for
  interpreted programs the debugger session's Step line. Stepping by line from `NEXT` stops first in the `FOR` line, at
  the loop's restart code (which sets the line for error messages again), then in the loop's first line.

Not done: a "BASIC number" format in the **Memory** pane (section 8 mentions it; the Watches' `,basic` covers reading
one). The app's panes were not tried by hand; the tests cover the readers they use.

### Phase 5: Files and the rest

- `OPEN`, `CLOSE`, `INPUT #`, `PRINT #`, `OUTPUT`, `GET #` through the cassette/card system calls; `PRINT USING`
  (its number formatting continues in the EXT ROM, E647h and E66Dh [SYM]).
- Programs with a `BYTES` tail.
- Experiment, behind an option: **interpreted islands** for statements the compiler cannot do. The statement is kept
  tokenised and run by the ROM's own handler with HL' pointing at it. This is hard because the dispatcher resets the
  CPU stack before it jumps to a handler, and handlers continue with the next statement instead of returning
  [ROM p.223–225]; a trailing `:EXT n` whose `USRTAB` entry leads back into the compiled code is the idea to try. Kept
  only if it is reliable.

*Done when:* the file examples of [SEG] and [BK p.44] run compiled; the islands experiment is kept or dropped with the
reason written here.

**Done (Phase 5).** The scans have no text layer, so the file examples are my own, in the style of the book's phone
book: `file_phone_book.bas` writes names and numbers from `DATA` to tape, reads them back and searches them; with
`file_get`, `file_items`, `file_no_name`, `using`, `using_at`, `using_file` and seven `err_` programs for files and
formats, they are in the corpus. The corpus test now gives each run its own folder as the cassette
(`Cassette.Folder`, so `OPEN` and `PRINT #` write host `.CAS` files) and compares the files written, byte for byte, as
well as the screens. Other tests: `LPRINT USING` to the printer, and a program that calls and changes machine code in
its `BYTES` tail.

- **Files** copy the ROM's handlers. `#n` gives the device class 16·(n AND 7), stored at 1705h [ROM FB16h]; after
  `#n` comes `:` or the statement's end [ROM FBEEh]. `OPEN [#n:] [INPUT|OUTPUT] [name]` calls function 3 of the class
  (80h added for reading) through `SYSCALL_A` (001Bh), with the function code in `BUFFER` (0B6Bh) and DE at the name's
  length byte, or at 19CEh without a name [ROM E8C9h]. `CLOSE` is function 4 [ROM E89Bh]. Only classes 5 (cassette) and
  6 (card) are files; any other gives System error 255, as in the ROM. `PRINT #n,` and `PRINT #n:` set the class
  before the items, so the printing routines write to the file. `INPUT #n:` reads a line through the class
  (`FF4Fh`) and prints "? " only for the screen. `INPUT #n,` is refused: the ROM goes back to the keyboard there.
  `GET #n:` calls function 1 of the class; at the end of the file it gives an empty string. Errors (236 for a missing
  file or reading past the end) are the ROM's.
- **`PRINT USING`** keeps the format in `BAS_BUFFER` (1831h) with its pointer (172Eh) and end (1730h), as the ROM does
  [ROM E583h]. The literal characters between fields are printed by the ROM's own routine (E69Ch), and the list starts
  the format again when it is used up. The fields themselves are formatted by the EXT ROM (FF9Ch for strings, FCB5h
  for numbers, through the bridge at FFF0h). After formatting it goes back into `PRINT`'s code in the interpreter,
  not to its caller. So the compiled code gives it a text to read on, `; : EXT 0` (`rt_island_text`). `;` ends
  `PRINT` without a new line, and `EXT 0` calls the first address of `USRTAB`, which for that moment points back into
  the compiled code (`rt_island`). The interpreter sets SP to 16ACh before `EXT`, over the compiled program's calls,
  so `rt_island` copies the stack from SP up to 16ACh aside (96 bytes; the program's calls are a few return addresses
  deep, since `GOSUB` and `FOR` use the BASIC stack) and puts it back, with the alternate registers. A format error is
  the ROM's "Bad argument" with the line, as interpreted. In 1.2 a string takes a `#` field at least as long as the
  string; `<`, `>` and the other characters give "Bad argument" for strings, in both.
- **`BYTES` tail**: the machine code stays at 19EFh + `BYTESOFFSET`, after the loader line and zeros, and the compiled
  code goes after it. The interpreter's `RUN` puts the variables just after the program's end mark, over the tail, so a
  program whose tail must survive cannot use variables when it is interpreted. The compiled program keeps its variables
  after the code and has no such limit. A tail that starts inside the loader line (a BASIC part of 1 short line) is
  refused.
- **Interpreted islands: dropped.** The mechanism works: an island statement ran with HL' at its text, from the
  dispatcher (DB80h), and came back through `: EXT 0` with the stack kept as for `PRINT USING`. Errors in it showed
  the right line, and `FOR` and `GOSUB` around it went on. It was dropped because there is nothing left for it to run.
  After this phase every BASIC 1.2 statement that works in a program is compiled. What is left either fails in the
  interpreter too (`SET CHARACTER` and `SET PALETTE` with a string give System error 248 and "Type mismatch") or is
  refused on purpose (`LOMEM`, `LOAD`, `LIST` …, section 4). Arrays are not in BASIC's chain, so a statement that used
  one could not have run as an island anyway. Running a statement in the ROM is still how `PRINT USING` works, and
  `rt_island` is general (it takes where to go, its HL and the text), so a later statement could use it.

Not done: `OPEN` and the other file statements on the card (class 6) were not tried. The emulator's host folder serves
the cassette, and the code is the same apart from the class.

### Phase 6: Speed and size

- Constant folding, integer code where exact, static FOR loops, keeping the top number in X instead of on the stack
  where possible, peephole clean-up, a size and speed report after each build.

*Done when:* the benchmark programs run at least several times faster than interpreted (the target is set from the
Phase 1 measurements) and the whole corpus still passes.

**Target.** Measured first (emulated T-states from `RUN` to `END`, so the numbers repeat), the compiled programs ran
0.85× to 4.2× as fast as the interpreter: the time went into the ROM's BCD arithmetic, its rounding store, `NEXT`'s
frame search and the compare, which the compiled code called just as the interpreter does. The target set from that is
**2× for every benchmark that does not mostly wait for the ROM**, and well above that for integer loops; `plot`,
`bm8_functions` and `strings` spend their time in the ROM's drawing, transcendental and string routines and are held
to 1×. `BasicBenchmarkTests` checks it on every run.

**Done (Phase 6).** `YATE.Tests/TestData/BasicBench` holds eleven benchmarks: an empty loop, an `IF` loop, integer and
fractional arithmetic, `GOSUB`, nested loops, array stores, functions, the sieve of Eratosthenes, string building and
drawing. `BasicBenchmarkTests` runs each interpreted, compiled with `Optimize = false` and compiled as usual, and checks
that all three print the same, that the interpreted run ends with `ok`, and the target. Before is the build without the
optimisations, which takes exactly the Phase 5 times (bm6 and bm7 are a little faster because `rt_multiply`, which
both builds share, now loops over the set bits only):

| Benchmark | Interpreted (T) | Before (T) | | After (T) | | Bytes before → after |
|---|---:|---:|---:|---:|---:|---|
| bm1_empty_loop | 5,034,260 | 5,919,917 | 0.9× | 2,461,905 | 2.0× | 533 → 1146 |
| bm2_if_loop | 11,932,052 | 2,851,906 | 4.2× | 1,466,345 | 8.1× | 409 → 986 |
| bm3_arithmetic | 18,993,506 | 11,198,982 | 1.7× | 2,801,764 | 6.8× | 505 → 1335 |
| bm4_constants | 24,368,710 | 16,306,142 | 1.5× | 9,779,097 | 2.5× | 528 → 1321 |
| bm5_gosub | 26,522,912 | 16,532,675 | 1.6× | 10,005,630 | 2.7× | 615 → 1408 |
| bm6_inner_loop | 38,555,462 | 26,179,034 | 1.5× | 13,926,288 | 2.8× | 1173 → 2067 |
| bm7_array | 52,099,377 | 32,475,626 | 1.6× | 19,725,732 | 2.6× | 1375 → 2331 |
| bm8_functions (ROM) | 78,088,414 | 74,198,785 | 1.1× | 73,882,743 | 1.1× | 601 → 1178 |
| plot (ROM) | 2,430,252 | 2,218,762 | 1.1× | 2,183,893 | 1.1× | 669 → 1326 |
| sieve | 63,411,379 | 35,684,840 | 1.8× | 23,059,212 | 2.7× | 1346 → 2220 |
| strings (ROM) | 9,327,158 | 7,100,378 | 1.3× | 6,572,774 | 1.4× | 1362 → 2312 |

Every benchmark meets the target. "Several times faster" holds for integer work (6.8× and 8.1×), not for programs
whose values are fractions: `K/2` for odd `K` must go through the ROM's BCD division to print the same digits, and
bm4, bm5 and bm7 spend most of their time there. The empty loop is held at 2× by writing the loop variable back in BCD
after every step (about 800 T), which the debugger and the program both need. The code grows by about 600 bytes of
runtime routines and by both paths of each optimised statement.

- **Constant folding** only where the ROM's result cannot differ: integer literals with `+ - * /` and unary minus, when
  every step is an integer below 10^10 and a division leaves no remainder. There is no reassociation: in
  `K/2*3+4-5`, `4-5` is not folded, because the ROM rounds `K/2*3+4` first. `1/3*3` stays unfolded (the ROM gives
  0.9999999999). A folded value is a literal, so `A=2*3` copies its six bytes.
- **Integer code, checked at run time.** The compiler cannot prove a variable holds an integer, so each optimised
  expression has two paths. The integer path decodes each variable from BCD into HL (`rt_ivar`: at most 5 digits, the
  rest 0, −32767…32767) and works in 16 bits; any doubt (a fraction, a value out of range, an overflow, a division
  with a remainder or by 0) jumps to the ROM's path, which works the whole expression out again from the start, so a
  half-done integer path leaves nothing behind. In that range the ROM's arithmetic is exact, so both give the same
  number; `rt_iput` writes the same bytes the ROM writes (normalised, 0 as six zero bytes, never −0: checked with
  `PEEK` in `opt_integers.bas`). Used for `LET` to a variable or an array element, numeric relations in `IF` and
  expressions, subscripts and other places FAC3h pops a number (the same −32768…32767 range and "Bad argument"
  otherwise), and anywhere else a number is pushed (then FA2Bh pushes HL). `LET` of a literal or another variable
  copies the six bytes: FA63h pushes a variable with 00 as its lowest pair, so VAR's rounding cannot change it.
  **Errors keep their line and their kind**: the integer path raises nothing of its own; a subscript error comes from
  the same `rt_element`, at the same line. **"No memory" comes at the same place**: before the integer path the code
  checks that the BASIC stack has room for the most numbers the ROM's path would push, with a margin (FC8Eh wants 256
  bytes free at each push); short of that it takes the ROM's path, which then fails exactly as the interpreter does.
- **Static FOR loops.** A loop is static when the frame of its `FOR` is sure to be on top of the BASIC stack at its
  `NEXT`: its variable is a simple variable; no statement between `FOR` and `NEXT` jumps (`GOTO`, `GOSUB`, `ON`,
  `RETURN`, `IF … THEN n`, `RUN`); no jump anywhere lands on a line after the `FOR`'s up to the `NEXT`'s; no `FOR` or
  `NEXT` from the `FOR` to the `NEXT` comes after an `IF`, `ELSE` or `ON` on its line (they could skip it); inner loops
  close inside it; and no inner `FOR` uses the same variable. `FOR` still builds the ROM's 23-byte frame (so `FREE`,
  "No memory" and an unstatic `NEXT` later see the same stack), and notes whether its step and limit are integers.
  `NEXT` skips the frame search, and when the step and limit are integers it decodes the variable again (the body may
  have changed it: `opt_loops.bas` sets `I=I+0.5` and `I=100` inside loops), adds, writes it back and compares in 16 bits,
  with the ROM's rule: equal goes on, then the step's sign decides. Anything else takes the ROM's add, store and compare.
- **Top number in X: dropped.** The ROM's arithmetic (RST 18h, F693h and the functions) takes its operands from the
  BASIC stack at IY, so a number kept in registers or a work area would have to be pushed back before every ROM call,
  and the copy costs what the push saves. The integer paths keep their values in HL instead, which is where the time
  was won.
- **Peephole clean-up**, as the code is written and only on its last instructions, never across a label, so nothing
  already written moves: `CALL x` + `RET` becomes `JP x`, `JP x` right before `x:` goes, and `OR A` before `ADC HL` or
  `SBC HL` goes when a `JP C` just before it (with at most one `LD rr,nn` between) was not taken, so carry is clear. Only
  the last one occurs in the generated code; it saves 4 T a time.
- **Build report**: a second Info diagnostic says how many bytes went to statements, runtime routines and data, and what
  each optimisation did ("2 constants folded, 5 integer paths, 2 direct stores, 1 static FOR loops, 1 peephole
  changes"); `yate build` and the MCP `build` show it. The speed is not known at build time (it depends on the data), so
  `BasicBenchmarkTests` reports it; `BasicCompilerOptions.Optimize = false` builds without the optimisations.
- **Debugging is unchanged**: each line still starts at its label with the line set for errors and `CTRL+ESC`, every
  variable is written back in BASIC's format at once, and `NEXT` goes back to the same loop address. The MCP test that
  stops in a loop, steps by line and reads `A`, `I`, `N$` and `T()` passes on the optimised code.

Tests: the corpus programs `opt_integers`, `opt_loops`, `opt_fold`, `opt_not_static` and `opt_error_lines` (overflow at
32767 and −32768, products that leave 16 bits, exact and inexact division, division by 0, zero results and their bytes,
loop variables changed inside loops, fractional and zero steps, loops that must not be static, errors in integer
subscripts with their line), and `BasicOptimisationTests`: the optimised and plain builds of those programs print the
same, the report's counts, which constants fold and which loops are static, and the emitter's clean-up.

## 11. Risks and open points

- **Interpreter behaviour hides in details.** `PRINT` spacing of numbers, rounding in `STR$`, `INPUT` re-prompting.
  The differential tests are the defence; when compiled and interpreted output differ, the interpreter is right.
- **ROM routines with hidden inputs.** Some may read HL', `BAS_START` (170Ch) or flags in 1700h–1702h [ROM p.44].
  Each one used gets a contract test in Phase 0.
- **The two interpreters in one machine.** While the compiled program runs, BASIC's own state (its program = the loader
  line) must stay consistent, or returning to BASIC will fail. Covered by tests that type a command after the program
  ends.
- **Russian 1.2 ROM** (`Resources/rom_1_2_ru.bin`): it differs from the Hungarian 1.2 ROM in 323 bytes, all from C5DDh on
  (keyboard and character set); the BASIC routines are identical, so it passes the ROM check (the 6 bytes at F09Eh) and
  compiled programs run on it.
- **2.x ROMs** are out of scope. Most of the design carries over (same system calls, the same kind of RST 18h
  interpreter), but every BASIC-internal address differs; a later port would add a second address table.
- **Large programs** may not fit below 8000h. The size report will show whether moving data above 8000h is enough.

## 12. Assumed choices

- Correctness first: ROM arithmetic everywhere until Phase 6, so compiled programs print what the interpreter prints.
- The compiler copies the interpreter's quirks (XOR) by default and offers the corrected behaviour as an option.
- No change to the BASIC language: no new statements, no integer variables (`%`), no labels.
- Run-time error messages look like the interpreter's, plus the line number.
- A compiled program starts from BASIC (loader line) and returns to BASIC when it ends.
