# Compiling BASIC programs

YATE compiles TVC BASIC 1.2 programs to Z80 machine code. The compiled program calls the ROM of BASIC 1.2 for numbers, text, graphics and sound, so it needs a machine with that ROM. It gives the same screen, the same error messages and the same numbers as the interpreter, only faster.

## Compile, load, debug

1. `build` with a `.bas` file (plain text, one BASIC line in each text line: `10 PRINT "HELLO"`), and `source` to write it first. It returns the errors with the file and the text line, or the segments, the address of each BASIC line and the variables. It also writes, in the folder `build` beside the file:
   - `main.cas`: a tape file that starts itself after `LOAD` on a real TVC with ROM 1.2;
   - `main.bin`: the code;
   - `main.lst`: a listing, with each BASIC line as a comment before its code;
   - `main.debug.json`: the lines and variables, for `load_program` with `debug_info` when the program comes from the `.cas`.
2. `load_program` without a path loads the last build and stops at its first instruction.
3. `breakpoints` with `address` set to a text line of the `.bas` file (`main.bas:3`) or a BASIC line number as a symbol (`L30`). `run` goes to it.
4. `basic_variables` lists the variables with their values; `names` reads some of them or elements: `A N$ B(2,3)`. It also works for a program that the interpreter runs.
5. `step` with `line` true goes on to the next BASIC line.

A compile error names what the compiler does not understand. Most errors are those of the interpreter ("Not understood" and the like); fix the line and build again.

## What is compiled

- Assignment (`LET`, implied, string slices on the left), `GOTO`, `GOSUB`, `RETURN`, `ON … GOTO/GOSUB`, `IF … THEN … ELSE`, `FOR … TO … STEP`, `NEXT`, `END`, `STOP`, `RUN`.
- `DIM`, `DATA`, `READ`, `RESTORE [n]`.
- `PRINT`, `LPRINT` with `;` `,` `AT` `TAB`, `INPUT [PROMPT]`, `GET`, `CLS`.
- `ABS ATN CHR$ COS EXP FREE IN INT LEN LOG ORD PEEK PI RND SGN SIN SQR STR$ STRING$ TAN USR VAL VARPTR VERNUM INKEY$`, `^`, `DEF FN`.
- `POKE`, `OUT`, `EXT`, `RANDOMIZE`.
- `GRAPHICS`, `PLOT` (with `PAINT`), `SET` (`INK PAPER BORDER PALETTE STYLE MODE CHARACTER DELAY RATE`), `SOUND` (`PITCH DURATION VOLUME`).

Files (`OPEN`, `CLOSE`, `PRINT #`, `INPUT #n:`, `GET #n:`), `PRINT USING` and machine code after the program (`BYTES`, kept at its address) are compiled. Not compiled: statements that work on the program text: `LIST`, `LOAD`, `SAVE`, `NEW`, `DELETE`, `CONTINUE`, `TRACE`, `LOMEM`. `SET PALETTE` and `SET CHARACTER` take bytes, not strings.

## Differences from the interpreter

- Loops run much faster, so delay loops are shorter. Arithmetic on whole numbers from -32767 to 32767 is fastest (6 to 8 times the interpreter); fractions, functions, strings and graphics use the ROM's own routines, so they gain less. The build's report says how many bytes each part takes and what was optimised.
- Jump targets are line numbers written in the program (as BASIC 1.2 requires).
- `DIM A$*n` needs a constant n.
- Arrays are not in BASIC's symbol table after the program ends; numbers and strings are.
- `FREE` gives the memory left after the compiled program, which is less than the interpreter's.
