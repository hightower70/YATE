namespace YATE.Basic;

/// <summary>
/// The ROM 1.2 entries and work areas that compiled code uses. Each is checked by <c>BasicRomContractTests</c>
/// (BASIC_COMPILER_PLAN.md, section 6).
/// </summary>
internal static class Rom12
{
    // work areas
    public const int Flags = 0x1700; // IX points here; bit 2: a program runs
    public const int OutputClass = 0x1705; // the channel PRINT writes to; 20h is the screen
    public const int CurrentLine = 0x170c; // the line in run, as length, number, text: errors and STOP show it
    public const int Chain = 0x1724; // the newest variable
    public const int Top = 0x1726; // just past the last variable
    public const int FirstVariableLink = 0xf094; // the oldest variable links to the ROM's own names

    // the BASIC stack
    public const int PushConstant = 0xeaa2; // HL: 7-byte constant
    public const int PushVariable = 0xfa63; // HL: 6-byte variable
    public const int PushHl = 0xfa2b; // HL, signed
    public const int PopHl = 0xfac3; // to HL, -32768..32767, else Bad argument
    public const int DropNumber = 0xfa1b;
    public const int Compare = 0xf693; // Z: equal, C: the first pushed is smaller; pops both
    public const int RaisePower = 0xef17;
    public const int PushString = 0xfa7c; // HL: a string variable's maximum-length byte
    public const int StoreString = 0xfb41; // into the string variable at HL (its maximum-length byte); Overflow if too long; pops
    public const int CompareStrings = 0xf6d7; // the same flags as Compare; pops both
    public const int DropString = 0xfa21;
    public const int Duplicate = 0xfa92; // the top number again
    public const int PopByte = 0xfb1a; // to A, 0..255, else Bad argument
    public const int PopAddress = 0xfd02; // to HL, 0..65535, else Bad argument
    public const int MemoryCheck = 0xfc8e; // No memory unless 256 bytes are free below IY
    public const int MemoryCheckDe = 0xfc99; // No memory unless TOP + DE is below IY
    public const int FindFrame = 0xfce7; // A: the size byte of the entry looked for; drops the entries above it; CY: not found
    public const int TextToNumber = 0xf914; // text at HL; pushes it; CY: a number was read; bit 7 of A: overflow
    public const int InputNumberFix = 0xec7f; // after TextToNumber: INPUT's rule (no number is 0, too large is the largest)
    public const int ReadItem = 0xf8a1; // one DATA or INPUT item at HL, pushed as a string; HL after it
    public const int ReadLine = 0xff4f; // reads a line from the keyboard into 1831h; NZ with A: error or STOP (F5h)
    public const int StopNow = 0xffa4; // prints "STOP at line n" and ends the program
    public const int Overflow = 0xf912; // error 13
    public const int StringOfCharacters = 0xefd7; // STRING$: the CPU stack holds AF (character), AF (count), the return address
    public const int Random = 0xe6d8; // the next random number, as RANDOMIZE and RND use it
    public const int RomPage = 0xffe7; // HL: an address; for C000h and above, H moved down and A the page to switch in
    public const int RndNoArgument = 0xedf2;
    public const int RndOfN = 0xee05;

    // RST 18h operations
    public const byte OpAdd = 0x00;
    public const byte OpDivide = 0x01;
    public const byte OpMultiply = 0x02;
    public const byte OpSubtract = 0x03;
    public const byte OpNegate = 0x04;
    public const byte OpStore = 0x0d; // into the 6 bytes at HL, rounded; pops

    // text
    public const int PrintCharacter = 0xfe9a; // A, to the channel at 1705h
    public const int PrintText = 0xfe7f; // HL: length, characters
    public const int PrintNumber = 0xfeba; // the top number as PRINT shows it; it stays
    public const int PrintNewLine = 0xfe93; // CR, LF
    public const int CursorTo = 0xe68b; // AT and TAB: C row (0 for TAB), B column; CPOS only when 1705h is 00h or 20h

    // Files [ROM p.281-286]
    public const int Syscall = 0x001b; // SYSCALL_A: RST 30h with the function in A
    public const int FileBuffer = 0x0b6b; // BUFFER: OPEN stores its function code here
    public const int NoFileName = 0x19ce; // BAS_FILENAME: the name of OPEN without one
    public const byte CassetteClass = 0x50;
    public const byte CardClass = 0x60;
    public const byte KeyboardClass = 0x10;
    public const byte ScreenClass = 0x20;

    // PRINT USING [ROM E583h-E6BDh]; the formatting itself is in the EXT ROM, reached through the bridge at FFF0h
    public const int UsingBuffer = 0x1831; // BAS_BUFFER: the format, as a string variable of at most 127 characters
    public const int UsingFirst = 0x1833; // its first character
    public const int UsingPointer = 0x172e; // the next character of the format
    public const int UsingEnd = 0x1730; // just past the format, where a 0 is
    public const int UsingLiterals = 0xe69c; // prints the format's characters up to the next of < > # * + , - $ ^ .
    public const int ExtBridge = 0xfff0; // switches the EXT ROM in and jumps to HL
    public const int UsingString = 0xff9c; // in the EXT ROM: formats the string on the BASIC stack, then back to E64Fh
    public const int UsingNumber = 0xfcb5; // in the EXT ROM: formats the number on the BASIC stack

    // Screen, graphics and sound [ROM p.273-281]
    public const int SyscallAgain = 0x001e; // RST 30h with the function at 001Fh
    public const int SyscallCode = 0x001f;
    public const int SetBuffer = 0x1941; // the 127 bytes of SET PALETTE and SET CHARACTER
    public const int LineMode = 0x0b4b; // L_MODE: SET MODE
    public const int LineStyle = 0x0b4c; // L_STYLE: SET STYLE
    public const int Ink = 0x0b4d;
    public const int Paper = 0x0b4e;
    public const int Border = 0x0b4f; // SET BORDER n stores 2n
    public const int KeyDelay = 0x0b65; // SET DELAY
    public const int KeyRate = 0x0b67; // SET RATE
    public const int Pitch = 0x172a; // SOUND's pitch, a word
    public const int Volume = 0x002c; // SOUND's volume; its duration is at 002Dh
    public const int SoundIrq = 0x0b15; // SND_IRQ: FFh while SOUND sets up a tone
    public const int DefaultPitch = 0x0d15;
    public const int DefaultVolumeDuration = 0x3207; // volume 7, duration 50

    // control
    public const int StopCheck = 0xff9d; // CTRL+ESC: prints "STOP at line n" and ends the program
    public const int Error = 0xfd5c; // A: error number; F5h is STOP
    public const int End = 0xe10e; // the END statement: back to the prompt, quietly

    /// <summary>The code of VERNUM (<c>LD HL,000Ch / JP FA2Bh</c>), which tells ROM 1.2 from 2.x.</summary>
    public const int VersionCheckAddress = 0xf09e;
    public static readonly byte[] VersionCheckBytes = [0x21, 0x0c, 0x00, 0xc3, 0x2b, 0xfa];

    public const int BasicText = 0x19ef; // where BASIC programs start
    public const int InputPrompt = 0xe2eb; // "? " with its length
    public const int UsrTable = 0x0021; // EXT's 7 addresses
    public const int Hook = 0x0015; // JP (0016h)
    public const int BasicStackTop = 0x16ac; // BASIC_WORK: where the interpreter sets SP before each statement

    public const int RandomSeed = 0x1709;
    public const int Timer = 0x0b1d; // INTINC

    // error numbers (RST 08h)
    public const byte NotUnderstood = 1;
    public const byte BadArgument = 4;
    public const byte BadSubscript = 5;
    public const byte NoMemory = 6;
    public const byte NoData = 7;
    public const byte NoFor = 8;
    public const byte NoGosub = 9;
    public const byte CannotRead = 12;
    public const byte OverflowError = 13;
    public const byte DeclaredTwice = 15;

    public static string? NameOf(int address) => address switch
    {
        PushConstant => "push constant",
        PushVariable => "push variable",
        PushHl => "push HL",
        PopHl => "pop to HL",
        DropNumber => "drop number",
        Compare => "compare numbers",
        RaisePower => "power",
        PrintCharacter => "print A",
        PrintText => "print text at HL",
        PrintNumber => "print number",
        PrintNewLine => "print CR LF",
        CursorTo => "cursor to",
        StopCheck => "CTRL+ESC",
        Error => "error",
        End => "END",
        PushString => "push string",
        StoreString => "store string",
        CompareStrings => "compare strings",
        DropString => "drop string",
        Duplicate => "duplicate",
        PopByte => "pop to A",
        PopAddress => "pop address to HL",
        MemoryCheck => "memory check",
        FindFrame => "find frame",
        TextToNumber => "text to number",
        ReadItem => "read item",
        _ => null,
    };
}
