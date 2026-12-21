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

Status marks: ✅ confirmed by two sources or by [BIN]; ❓ not confirmed, to be checked in Phase 0.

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
  The segédlet says a numeric variable has 6 data bytes [SEG p.51]; the ROM book's 7-byte copy routines suggest 7.
  ❓ The variable layout is checked in Phase 0 by dumping a variable after `LET`.
  [BIN] agrees with the stack layout: `SQR` tests `BIT 7,(IY+8)` for the sign, `INT` reads `(IY+8)` as the exponent.
- **Strings**: at most 254 characters. A string variable has a fixed maximum length, 18 by default; a longer one must be
  declared with `DIM` [SEG p.10]. Data bytes: maximum length, current length, characters [SEG p.51]. Because every
  string variable has a fixed size, **no garbage collection is needed** — a big simplification for the compiler.
- **Arrays**: numeric or string, any number of dimensions, first index 0, must be declared with `DIM` before use
  [SEG p.16, p.26]. Data: number of dimensions, a 16-bit maximum index per dimension, then the elements [SEG p.51].
- **Substrings**: `A$(m:n)` reads a slice; `LET A$(m:n)=…` replaces one, with the rules in the table of [SEG p.17]
  (the slice code is in the string evaluator, [ROM p.327]).
- **Truth values**: -1 and 0 [SEG p.11]. `AND`, `OR`, `XOR`, `NOT` work on 16-bit integers.
- **Operator priority**: `( )`, `^`, `* /`, `+ -`, relations, `NOT`, `AND`, `OR XOR` [SEG p.11] [ROM p.316].

### A ROM quirk the compiler must copy

The interpreter's `XOR` only works on the low byte: the ROM book says so in a comment ("Sajnos, így csak az alsó byte
lett XOR szerinti!", [ROM p.318]). The compiler reproduces this by default, so compiled and interpreted programs agree;
a setting gives the correct 16-bit `XOR`.

## 4. What the compiler supports

### Compiled

| Group | Statements and functions | Notes |
|-------|--------------------------|-------|
| Assignment | `LET`, implied `LET`, string slices on the left | |
| Flow | `GOTO`, `GOSUB`, `RETURN`, `ON … GOTO/GOSUB`, `IF … THEN … ELSE`, `FOR … TO … STEP`, `NEXT`, `END`, `STOP`, `RUN` inside a program (restart) | `GOTO` with a number expression, if 1.2 allows it ❓, uses a run-time line table |
| Data | `DIM`, `DATA`, `READ`, `RESTORE [n]` | |
| Text | `PRINT`, `LPRINT`, `;` `,` `TAB` `AT`, `INPUT [PROMPT]`, `GET`, `CLS` | `PRINT USING` in Phase 5 |
| Functions | `ABS ATN CHR$ COS EXP FREE IN INT LEN LOG ORD PEEK PI RND SGN SIN SQR STR$ STRING$ TAN USR VAL VARPTR VERNUM INKEY$`, `^`, `DEF FN` | the 23 chained functions found at EAE2h–F094h [BIN] plus `ATN`, `ORD`, `INKEY$`, which the expression evaluator handles as tokens |
| Machine | `POKE`, `OUT`, `EXT`, `RANDOMIZE` | `EXT n` calls the address in `USRTAB` (0021h) [SEG p.54] [SYM] |
| Graphics | `GRAPHICS`, `PLOT`, `SET` (`INK`, `PAPER`, `BORDER`, `PALETTE`, `STYLE`, `MODE`, `CHARACTER`, `DELAY`, `RATE`, …), `PAINT` | through RST 30h system calls and the system variables the ROM handlers write |
| Sound | `SOUND` with `PITCH`, `DURATION`, `VOLUME` | through `TONE_SET` |
| Files | `OPEN`, `CLOSE`, `INPUT #`, `PRINT #`, `OUTPUT`, `GET #` | Phase 5, through the cassette/disk system calls |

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
   strings [SEG p.10]). ❓ Whether names are case-sensitive, and how many characters count, is checked in Phase 0.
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
| F726h | op 04h `NEG` | [BIN] | ✅ address, ❓ that it is NEG (by the book's order) |
| EA82h | op 05h `Di`: push ROM constant i (index in the next byte; 7-byte constants from C111h) | [ROM p.58, p.289] [SYM] [BIN] | ✅ |
| EA9Fh / EA9Ah | ops 06h, 07h: push X / Y | [BIN] | ❓ which is which |
| EAD2h, EACDh, EAC3h, EABEh | ops 08h–0Bh: SX, SY, SXD, SYD (copy or move the top number into X or Y) | [BIN], names by the book's order | ❓ order |
| FA92h | op 0Ch `DUP` | [BIN] | ❓ by order |
| FB28h | op 0Dh `VAR`: store the top number into a variable | [BIN] | ❓ by order |
| EA68h | op 0Eh `NUM`: evaluate a parenthesised numeric expression from the program text | [ROM p.289] [BIN] | ✅ (not used by compiled code) |
| 19C0h, 19C7h | floating point registers X and Y | [ROM p.45] [SYM] | ✅ |
| C111h–C228h | 40 BCD constants (D0 = 0.5 is `00 00 00 00 00 50 3F`, D1 = 1.0) | [ROM p.58] [BIN] | ✅ |
| F693h | compare two numbers on the stack | [ROM p.344] | ❓ result convention |
| F6D7h | compare two strings on the stack | [ROM p.346] | ❓ result convention |
| EF17h | power `^` | [ROM p.310] | ❓ entry conditions |
| ED8Bh | division remainder (used by SIN/COS) | [ROM p.303] | ❓ |
| F80Eh | number on the stack to ASCII | [ROM p.352] | ❓ buffer and format |
| F8A1h | text to the stack (string) | [ROM p.354] | ❓ |
| F914h | ASCII digits to a number on the stack | [ROM p.356] | ❓ pointer in HL or HL' |
| FA1Bh / FA21h | drop a number / a string from the stack | [ROM p.360] | ❓ |
| FA2Bh | HL to a number on the stack | [ROM p.361] [BIN: VERNUM is `LD HL,000Ch / JP FA2Bh`] | ✅ |
| FAC3h | number on the stack to HL | [ROM p.363] | ❓ |
| FB16h | number on the stack to A (`CHR$`, `IN`, `IO` call FB1Ah, just after it) | [ROM p.365] [BIN] | ❓ which entry |
| FEBAh | print the number on the stack | [ROM p.381] | ❓ |
| FF19h | print the number in HL | [ROM p.383] | ❓ |
| FE79h | print the length-prefixed text after the `CALL` | [ROM p.380] [SYM] | ✅ |

`AND`, `OR`, `XOR` and `NOT` are done in the compiled code: number to HL (FAC3h), bit operation, HL back to the stack
(FA2Bh), as the ROM does [ROM p.317–318].

A later phase (section 10, Phase 6) adds 16-bit integer code where the compiler can prove that the result is exactly
the same, for example loop counters with integer bounds used as subscripts or coordinates.

### Built-in functions

The ROM's built-in functions parse their own argument from the program text: almost all start with `CALL EA68h`
(numeric argument in parentheses) or `CALL EA75h` (string argument) [ROM p.289] [BIN]. The compiled program puts the
argument on the BASIC stack itself and calls the routine **just after that first `CALL`**, at code + 3. The chain was
walked in [BIN]; it starts at F094h and ends at EAE2h, as [ROM p.287] says.

| Function | Code | Compiled entry | Status |
|----------|------|----------------|--------|
| ABS | EAE9h | EAECh | ✅ (`CALL EA68h` first) |
| ATN | EAF1h (not chained, a token) | EAF7h (after `CALL FC43h`, `CALL EA68h`) | ✅ bytes, ❓ behaviour |
| CHR$ | EB88h | EB8Bh | ✅ |
| COS | EBA4h | EBA7h | ✅ |
| EXP | EBB5h | EBB8h | ✅ |
| INT | ECACh | ECAFh | ✅ |
| IN | EC71h | EC74h | ✅ |
| IO | ECEBh | ECEEh | ✅ (not in [SEG]'s list ❓ what it does) |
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
| RND | EDEEh | core E6D8h, then FA2Bh | ❓ argument handling |
| FREE | EC4Ch | compiled: free space between the heap end and IY | — |
| USR | F013h | compiled: argument to HL, `CALL`, HL to the stack | — |
| VARPTR | F073h | compiled: the address of the variable's data, known at compile time | — |
| STRING$ | EFABh | ❓ two arguments; Phase 0 finds an inner entry, or the runtime does it | ❓ |
| ORD, INKEY$ | tokens; INKEY$ at EC89h | ❓ inner entries; `INKEY$` can also be `KBD_STATUS` + `KBD_CHIN` | ❓ |

The ROM functions work the same in 1.2 whether they are called by the interpreter or by compiled code, so `SIN`, `RND`
and so on give bit-identical results. `RND` keeps its seed at 1709h–170Bh [ROM p.45]; `RANDOMIZE` (E6C7h) is compiled to
the same seed update ❓.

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
- the debugger, the MCP tools and a later "interpreted island" (Phase 5) can walk the variables by name;
- after the program ends, `CHAIN` (1724h) and `TOP` (1726h) are restored, so BASIC is not confused.

Arrays declared with constant bounds are laid out at compile time. `DIM` with expressions takes memory from a heap above
the variables at run time; "No memory" (error 6) if it meets the BASIC stack.

### FOR / NEXT and GOSUB / RETURN

The interpreter keeps FOR and GOSUB entries on the BASIC stack (identifiers 43 and 6 [SEG p.51]) and `NEXT X` / `RETURN`
search that stack, discarding inner entries. The compiler keeps the same semantics with its own **control stack**, a
fixed area of the runtime: a FOR frame holds the variable's address, the limit, the step and the loop address; a GOSUB
frame holds the return address. `NEXT` without a matching frame is error 8 "No FOR", `RETURN` without a frame is error 9
"No GOSUB". The CPU stack is not used for BASIC calls, so the CPU stack depth stays fixed and an error or `END` can
unwind everything at once.

When the compiler can prove that a FOR loop is entered and left only through its `FOR` and `NEXT`, it compiles it as a
plain loop with the limit and step in fixed slots and no frame.

`ON n GOTO/GOSUB` compiles to a jump table.

### DATA / READ / RESTORE

All `DATA` items are collected at compile time into one table, in program order, kept as text exactly as written, with
the start index of each line's items in a line table. `READ` into a number converts the text with the ROM's F914h, so
it behaves like the interpreter (including errors), and `READ` into a string copies the text. `RESTORE n` looks the line
up in the table; error 7 "No DATA" when the items run out.

### INPUT and keyboard

`INPUT` reads a line through the screen editor (`ED_BKIN`, RST 30h function A2h) into the BASIC input buffer (1831h
[ROM p.45]), splits it at commas and converts each item as `READ` does, repeating the question on a bad item ❓ (the
interpreter's exact behaviour is checked at E1CBh [ROM p.252]). `GET` and `INKEY$` use `KBD_STATUS` (93h) and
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
0B4Bh, `DELAY_KEY` 0B65h, `RATE_KEY` 0B67h [SYM], `PITCH` 172Ah [ROM p.45]. Phase 3 reads each handler — `GRAPHICS`
E733h, `PLOT` E754h, `SET` E790h, `SOUND` E833h, `PRINT` E573h, `CLS` DFFCh [ROM p.244–281] [BIN, statement table] — to
copy what it does exactly, for example how `PLOT` scales logical coordinates and how a colour number becomes a palette
value.

### Errors

BASIC errors go through `RST 08h` (error number in the next byte), `RST 10h` (error in A unless Z) or FD5Ch (error in A)
[ROM p.376–377] [SYM]. The vectors at 0008h–0012h are in RAM, copied from FB5Bh by BASIC's start-up [SYM] [BIN], so the
compiled program can **redirect them** to its own handler while it runs and put them back afterwards. The handler:

1. prints `*** ` and the ROM's message for the number, from the message table at FDC6h (number, length, text, FFh;
   texts use the fragment tokens 90h–94h) [ROM p.378–379] [SYM];
2. adds the BASIC line number, which the compiled code keeps in a runtime variable updated at the start of each BASIC
   line (an option can switch this off for size, using the debug map instead);
3. resets IY, the control stack and the CPU stack, closes open files, restores the vectors and the symbol-table pointers,
   and returns to BASIC.

Error numbers of 1.2 [ROM p.379], to be matched against the table bytes ❓: 1 Not understood, 2 Line missing,
3 Argument missing, 4 Bad argument, 5 Bad subscript, 6 No memory, 7 No DATA, 8 No FOR, 9 No GOSUB, 10 Cannot
CONTINUE, 11 Cannot divide by 0, 12 Cannot READ, 13 Overflow, 14 Type mismatch, 15 Variable declared twice, 16 Bad
file, 17 BASIC corrupted. Errors from system calls have bit 7 set and print as "System error n" [ROM p.378].

`STOP` and CTRL+ESC: the IRQ handler sets `STOP_FLAG` (0B16h) [SYM]. The compiled code tests it at each line start and
each backward jump (an option, on by default), so a running program can be stopped as in the interpreter.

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
`FlashFolder/tvc256k++/setmousespd/basic-header.asm`). ❓ `PRINT USR` prints the returned number when the program ends;
Phase 1 picks a loader line that prints nothing, for example `X=USR(6656)`, or a quiet return path into BASIC.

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
- the debug map is also written next to the output (sjasmplus SLD layout, so `SjasmplusSldParser` can reload it ❓ that
  the subset is enough; else a small JSON file).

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

### Phase 2: The core language

- Strings (variables, `DIM` lengths, concatenation, slices, slice assignment, comparison), arrays, `FOR`/`NEXT` with the
  control stack, `GOSUB`/`RETURN`, `ON`, `DATA`/`READ`/`RESTORE`, `INPUT`, `GET`, `DEF FN`, `STOP`, `RUN`.
- All functions of section 4; `RANDOMIZE`; `POKE`, `OUT`, `EXT`, `USR`, `VARPTR`, `FREE`.
- Every run-time error of section 6.

*Done when:* the differential corpus for the core language (about 60 programs) passes, including every error message.

### Phase 3: Screen, graphics and sound

- `CLS`, `GRAPHICS`, `SET …`, `PLOT`, `PAINT`, `SOUND`, `PRINT AT`, `TAB`, `LPRINT`, `INKEY$`, copied from the ROM
  handlers.

*Done when:* graphics and sound programs (for example the circle, spiral and piano examples of [BK p.47–70]) give the
same picture and the same notes compiled and interpreted.

### Phase 4: Debugger and LLM tools

- Variables in Symbols and Watches with the BASIC number format; `.lst` and the saved debug map; step by BASIC line in
  the UI; MCP `build` / `load_program` / `basic_variables`; CLI `build`; `guide` text.

*Done when:* an MCP client can compile a `.bas`, set a breakpoint on a BASIC line, run to it, read a variable by name,
and fix a compile error from the returned diagnostics — covered by tests like `McpTests`.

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

### Phase 6: Speed and size

- Constant folding, integer code where exact, static FOR loops, keeping the top number in X instead of on the stack
  where possible, peephole clean-up, a size and speed report after each build.

*Done when:* the benchmark programs run at least several times faster than interpreted (the target is set from the
Phase 1 measurements) and the whole corpus still passes.

## 11. Risks and open points

- **Interpreter behaviour hides in details.** `PRINT` spacing of numbers, rounding in `STR$`, `INPUT` re-prompting.
  The differential tests are the defence; when compiled and interpreted output differ, the interpreter is right.
- **ROM routines with hidden inputs.** Some may read HL', `BAS_START` (170Ch) or flags in 1700h–1702h [ROM p.44].
  Each one used gets a contract test in Phase 0.
- **The two interpreters in one machine.** While the compiled program runs, BASIC's own state (its program = the loader
  line) must stay consistent, or returning to BASIC will fail. Covered by tests that type a command after the program
  ends.
- **Russian 1.2 ROM** (`Resources/rom_1_2_ru.bin`): not checked. The ROM check refuses it until it is tested.
- **2.x ROMs** are out of scope. Most of the design carries over (same system calls, the same kind of RST 18h
  interpreter), but every BASIC-internal address differs; a later port would add a second address table.
- **Large programs** may not fit below 8000h. The size report will show whether moving data above 8000h is enough.

## 12. Assumed choices

- Correctness first: ROM arithmetic everywhere until Phase 6, so compiled programs print what the interpreter prints.
- The compiler copies the interpreter's quirks (XOR) by default and offers the corrected behaviour as an option.
- No change to the BASIC language: no new statements, no integer variables (`%`), no labels.
- Run-time error messages look like the interpreter's, plus the line number.
- A compiled program starts from BASIC (loader line) and returns to BASIC when it ends.
