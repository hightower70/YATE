namespace YATE.Basic;

/// <summary>The runtime routines, each written only when the program uses it.</summary>
internal sealed partial class CodeGenerator
{
    private readonly HashSet<string> _routines = new(StringComparer.Ordinal);

    private string Routine(string name)
    {
        _routines.Add(name);
        return name;
    }

    /// <summary>A label that raises the BASIC error.</summary>
    private string Error(byte number) => Routine($"rt_error_{number}");

    /// <summary>The routines and what each one uses.</summary>
    private static readonly (string Name, string[] Uses)[] Library =
    [
        ("rt_not", []),
        ("rt_and", []),
        ("rt_or", []),
        ("rt_xor", []),
        ("rt_print_string", []),
        ("rt_concat", []),
        ("rt_slice", ["rt_clamp", "rt_push_empty"]),
        ("rt_slice_assign", ["rt_clamp"]),
        ("rt_clamp", []),
        ("rt_first_character", []),
        ("rt_push_empty", []),
        ("rt_string_of", []),
        ("rt_gosub", []),
        ("rt_return", ["rt_error_9"]),
        ("rt_on", []),
        ("rt_for", []),
        ("rt_next", ["rt_error_8", "rt_push9"]),
        ("rt_push9", []),
        ("rt_bound", ["rt_error_4"]),
        ("rt_length", ["rt_error_4"]),
        ("rt_dim", ["rt_multiply", "rt_error_6"]),
        ("rt_element", ["rt_multiply", "rt_error_1", "rt_error_5"]),
        ("rt_multiply", []),
        ("rt_read_number", ["rt_read_item", "rt_error_12"]),
        ("rt_read_string", ["rt_read_item"]),
        ("rt_read_item", ["rt_error_7", "rt_error_12"]),
        ("rt_input_line", []),
        ("rt_input_number", ["rt_input_after"]),
        ("rt_input_string", ["rt_input_after"]),
        ("rt_input_after", []),
        ("rt_get", []),
        ("rt_using_next", []),
        ("rt_using_string", ["rt_using_number"]),
        ("rt_using_number", ["rt_island"]),
        ("rt_island", []),
        ("rt_poke", []),
        ("rt_usr", []),
        ("rt_ext", []),
    ];

    private void Routines()
    {
        // what the used routines use in turn
        bool added;
        do
        {
            added = false;
            foreach ((string name, string[] uses) in Library.Concat(IntegerLibrary))
            {
                if (_routines.Contains(name))
                {
                    foreach (string use in uses)
                    {
                        added |= _routines.Add(use);
                    }
                }
            }
        }
        while (added);

        foreach ((string name, _) in Library.Concat(IntegerLibrary))
        {
            if (_routines.Contains(name))
            {
                Write(name);
            }
        }

        foreach (string error in _routines.Where(r => r.StartsWith("rt_error_", StringComparison.Ordinal)).Order(StringComparer.Ordinal))
        {
            byte number = byte.Parse(error["rt_error_".Length..]);
            _code.Label(error);
            _code.Op($"RST 08h : DB {number:X2}h", 0xcf, number);
        }
    }

    /// <summary>The room for the program's calls while the interpreter runs; they are a few return addresses deep.</summary>
    private const int IslandStack = 96;

    private void Write(string name)
    {
        switch (name)
        {
            case "rt_not":
                _code.Comment("NOT: the bits of the 16-bit number");
                _code.Label(name);
                _code.A($"CALL {N(Rom12.PopHl)}", "LD A,H", "CPL", "LD H,A", "LD A,L", "CPL", "LD L,A", $"JP {N(Rom12.PushHl)}");
                break;
            case "rt_and" or "rt_or" or "rt_xor":
                // XOR in ROM 1.2 is an OR of the high bytes and an XOR of the low bytes: 257 XOR 257 is 256
                string high = name == "rt_and" ? "AND D" : "OR D";
                string low = name switch { "rt_and" => "AND E", "rt_or" => "OR E", _ => "XOR E" };
                _code.Comment($"{name[3..].ToUpperInvariant()} of two 16-bit numbers");
                _code.Label(name);
                _code.A($"CALL {N(Rom12.PopHl)}", "PUSH HL", $"CALL {N(Rom12.PopHl)}", "POP DE",
                    "LD A,H", high, "LD H,A", "LD A,L", low, "LD L,A", $"JP {N(Rom12.PushHl)}");
                break;
            case "rt_print_string":
                _code.Comment("prints the string on the top of the BASIC stack and drops it");
                _code.Label(name);
                _code.A("PUSH IY", "POP HL", "INC HL", $"CALL {N(Rom12.PrintText)}", $"JP {N(Rom12.DropString)}");
                break;
            case "rt_concat":
                Concat();
                break;
            case "rt_slice":
                Slice();
                break;
            case "rt_slice_assign":
                SliceAssign();
                break;
            case "rt_clamp":
                _code.Comment("a slice's first index, HL, in A: 1..255; rt_clamp_to: its last index in A: 0..254");
                _code.Label("rt_clamp_from");
                _code.A("BIT 7,H", "JR NZ,rt_clamp_1", "LD A,H", "OR A", "JR NZ,rt_clamp_255", "LD A,L", "OR A", "RET NZ",
                    "rt_clamp_1:", "LD A,1", "RET", "rt_clamp_255:", "LD A,0FFh", "RET");
                _code.Label("rt_clamp_to");
                _code.A("BIT 7,H", "JR NZ,rt_clamp_0", "LD A,H", "OR A", "JR NZ,rt_clamp_254", "LD A,L", "CP 0FFh", "RET NZ",
                    "rt_clamp_254:", "LD A,0FEh", "RET", "rt_clamp_0:", "XOR A", "RET");
                break;
            case "rt_first_character":
                _code.Comment("A: the first character of the string on the stack, Z if it is empty; drops it");
                _code.Label(name);
                _code.A("LD A,(IY+1)", "OR A", "LD A,(IY+2)", "PUSH AF", $"CALL {N(Rom12.DropString)}", "POP AF", "RET");
                break;
            case "rt_push_empty":
                _code.Comment("pushes an empty string");
                _code.Label(name);
                _code.A($"CALL {N(Rom12.MemoryCheck)}", "DEC IY", "DEC IY", "LD (IY+0),1", "LD (IY+1),0", "RET");
                break;
            case "rt_string_of":
                _code.Comment("STRING$: C characters A, by the ROM's code, which takes them from the CPU stack");
                _code.Label(name);
                _code.A($"CALL {N(Rom12.MemoryCheck)}", "LD B,A", "LD A,C", "PUSH AF", "LD A,B", "PUSH AF", $"JP {N(Rom12.StringOfCharacters)}");
                break;
            case "rt_gosub":
                _code.Comment("GOSUB: a frame of 3 bytes on the BASIC stack, with the return address in HL");
                _code.Label(name);
                _code.A($"CALL {N(Rom12.MemoryCheck)}", "LD BC,-3", "ADD IY,BC", $"LD (IY+0),{GosubFrame}", "LD (IY+1),L", "LD (IY+2),H", "RET");
                break;
            case "rt_return":
                _code.Comment("RETURN: drops what is above the newest GOSUB frame (FOR frames), then goes back");
                _code.Label(name);
                _code.A($"LD A,{GosubFrame}", $"CALL {N(Rom12.FindFrame)}", "JP C,rt_error_9", "LD L,(IY+1)", "LD H,(IY+2)",
                    "LD BC,3", "ADD IY,BC", "JP (HL)");
                break;
            case "rt_on":
                _code.Comment("ON: HL the value, B the number of lines, DE their table; HL the line, or CY when outside");
                _code.Label(name);
                _code.A("LD A,H", "OR A", "SCF", "RET NZ", "LD A,L", "OR A", "SCF", "RET Z", "LD A,B", "CP L", "RET C",
                    "DEC L", "ADD HL,HL", "ADD HL,DE", "LD A,(HL)", "INC HL", "LD H,(HL)", "LD L,A", "OR A", "RET");
                break;
            case "rt_for":
                _code.Comment("FOR: the limit and the step are on the stack; DE the variable, HL the first statement of the loop");
                _code.Label(name);
                _code.A($"CALL {N(Rom12.MemoryCheck)}", "LD BC,-5", "ADD IY,BC", $"LD (IY+0),{ForFrame}",
                    "LD (IY+1),E", "LD (IY+2),D", "LD (IY+3),L", "LD (IY+4),H", "RET");
                break;
            case "rt_next":
                Next();
                break;
            case "rt_push9":
                _code.Comment("pushes a copy of the number at HL, a stack entry");
                _code.Label(name);
                _code.A($"CALL {N(Rom12.MemoryCheck)}", "LD BC,-9", "ADD IY,BC", "PUSH IY", "POP DE", "LD BC,9", "LDIR", "RET");
                break;
            case "rt_bound":
                _code.Comment("DIM: a bound in HL, as the size of the dimension");
                _code.Label(name);
                _code.A("BIT 7,H", "JP NZ,rt_error_4", "INC HL", "RET");
                break;
            case "rt_length":
                _code.Comment("DIM: a string length in HL (0..254), as the size of an element");
                _code.Label(name);
                _code.A("LD A,H", "OR A", "JP NZ,rt_error_4", "LD A,L", "CP 0FFh", "JP Z,rt_error_4", "INC HL", "INC HL", "RET");
                break;
            case "rt_dim":
                Dim();
                break;
            case "rt_element":
                Element();
                break;
            case "rt_multiply":
                _code.Comment("HL = HL * DE, CY if it does not fit in 16 bits; keeps BC");
                _code.Label(name);
                // over the set bits of the smaller number, lowest first: a doubling that overflows while bits are left means
                // the product does not fit either
                _code.A("PUSH BC", "OR A", "SBC HL,DE", "ADD HL,DE", "JR NC,rt_multiply_1", "EX DE,HL",
                    "rt_multiply_1:", "LD B,H", "LD C,L", "LD HL,0",
                    "rt_multiply_2:", "LD A,D", "OR E", "JR Z,rt_multiply_4", "SRL D", "RR E", "JR NC,rt_multiply_3",
                    "ADD HL,BC", "JR C,rt_multiply_5",
                    "rt_multiply_3:", "LD A,D", "OR E", "JR Z,rt_multiply_4", "SLA C", "RL B", "JR NC,rt_multiply_2", "JR rt_multiply_5",
                    "rt_multiply_4:", "POP BC", "OR A", "RET",
                    "rt_multiply_5:", "POP BC", "SCF", "RET");
                break;
            case "rt_read_number":
                _code.Comment("READ: the next DATA item as a number");
                _code.Label(name);
                _code.A("CALL rt_read_item", $"CALL {N(Rom12.MemoryCheck)}", $"CALL {N(Rom12.TextToNumber)}", "JP NC,rt_error_12",
                    "RLA", $"JP C,{N(Rom12.Overflow)}", "JR rt_read_after");
                break;
            case "rt_read_string":
                _code.Comment("READ: the next DATA item as a string");
                _code.Label(name);
                _code.A("CALL rt_read_item", $"CALL {N(Rom12.ReadItem)}", "JR rt_read_after");
                break;
            case "rt_read_item":
                _code.Comment("HL: the next DATA item; then rt_read_after: past the comma after it");
                _code.Label(name);
                _code.A("LD HL,(rt_data_pointer)",
                    "rt_read_item_1:", "LD A,(HL)", "OR A", "JP Z,rt_error_7", "CP 0FFh", "JR NZ,rt_read_item_2", "INC HL", "JR rt_read_item_1",
                    "rt_read_item_2:", "CP 20h", "RET NZ", "INC HL", "JR rt_read_item_1");
                _code.Label("rt_read_after");
                _code.A("LD A,(HL)", "INC HL", "CP 20h", "JR Z,rt_read_after", "CP 2Ch", "JR Z,rt_read_after_1", "DEC HL",
                    "BIT 7,(HL)", "JP Z,rt_error_12",
                    "rt_read_after_1:", "LD (rt_data_pointer),HL", "RET");
                break;
            case "rt_input_line":
                _code.Comment("INPUT: reads a line; CTRL+ESC stops the program");
                _code.Label(name);
                _code.Rst30(0x24, "CFIX");
                _code.A($"CALL {N(Rom12.ReadLine)}", "JR NZ,rt_input_line_1", "INC HL", "LD (rt_w_input),HL", "RET",
                    "rt_input_line_1:", "CP 0F5h", "RST 10h", $"JP {N(Rom12.Error)}");
                break;
            case "rt_input_number":
                _code.Comment("INPUT: the next item as a number, as VAL reads it");
                _code.Label(name);
                _code.A("LD HL,(rt_w_input)", $"CALL {N(Rom12.MemoryCheck)}", $"CALL {N(Rom12.TextToNumber)}", "PUSH HL",
                    $"CALL {N(Rom12.InputNumberFix)}", "POP HL", "JR rt_input_after");
                break;
            case "rt_input_string":
                _code.Comment("INPUT: the next item as a string");
                _code.Label(name);
                _code.A("LD HL,(rt_w_input)", $"CALL {N(Rom12.ReadItem)}", "JR rt_input_after");
                break;
            case "rt_input_after":
                _code.Comment("INPUT: past the next comma, or at the end of the line");
                _code.Label(name);
                _code.A("LD A,(HL)", "INC HL", "CP 2Ch", "JR Z,rt_input_after_1", "INC A", "JR NZ,rt_input_after", "DEC HL",
                    "rt_input_after_1:", "LD (rt_w_input),HL", "RET");
                break;
            case "rt_get":
                _code.Comment("GET: reads a character with the function in A, 91h for the keyboard, and pushes it as a string; at the end of a file, an empty one");
                _code.Label(name);
                _code.A("PUSH AF", $"CALL {N(Rom12.MemoryCheck)}", "POP AF", "CALL 001Bh", "PUSH IY", "POP HL", "CP 0ECh",
                    "JR Z,rt_get_1", "OR A", "RST 10h", "DEC HL", "LD (HL),C", "LD A,1", "JR rt_get_2",
                    "rt_get_1:", "XOR A",
                    "rt_get_2:", "DEC HL", "LD (HL),A", "DEC HL", "LD (HL),1", "PUSH HL", "POP IY", "RET");
                break;
            case "rt_using_next":
                _code.Comment("PRINT USING: at the end of the format, from its start again [ROM E622h]");
                _code.Label(name);
                _code.A($"LD HL,({N(Rom12.UsingPointer)})", $"LD DE,({N(Rom12.UsingEnd)})", "OR A", "SBC HL,DE", "RET C",
                    $"LD HL,{N(Rom12.UsingFirst)}", $"LD ({N(Rom12.UsingPointer)}),HL", $"JP {N(Rom12.UsingLiterals)}");
                break;
            case "rt_using_string":
                // The EXT ROM formats the item and goes back into PRINT's code in the interpreter, which reads the
                // statement on at HL'. That text is "; : EXT 0", so PRINT ends without a new line.
                _code.Comment("PRINT USING: the EXT ROM formats the string at the top of the BASIC stack");
                _code.Label(name);
                _code.A($"LD HL,{N(Rom12.UsingString)}", "JR rt_using_number_1");
                break;
            case "rt_using_number":
                _code.Comment("PRINT USING: the EXT ROM formats the number at the top of the BASIC stack");
                _code.Label(name);
                _code.A($"LD HL,{N(Rom12.UsingNumber)}", "rt_using_number_1:", $"LD BC,{N(Rom12.ExtBridge)}", "LD DE,rt_island_text", "JR rt_island");
                break;
            case "rt_island":
                // The interpreter reads the text at DE as a program line, where ': EXT 0' calls the first address of
                // USRTAB, which for this moment leads back here. (Phase 5 tried running whole statements this way, as
                // "interpreted islands", and dropped it: BASIC_COMPILER_PLAN.md says why.)
                _code.Comment("into the interpreter: BC where, with HL; DE the text, whose ': EXT 0' comes back here");
                _code.Label(name);
                _code.A("EXX", "PUSH BC", "PUSH DE", "PUSH HL", "EXX", "EX AF,AF'", "PUSH AF", "EX AF,AF'", // the interpreter's text pointer and token
                    "LD (rt_w_island_sp),SP", "PUSH BC", "PUSH HL", "PUSH DE",
                    // the interpreter's statements start again at SP=16ACh, where this program's calls are: keep them
                    "CALL rt_island_length", "EX DE,HL", "LD DE,rt_island_stack", "LDIR",
                    $"LD HL,({N(Rom12.UsrTable)})", "LD (rt_w_island_usr),HL", "LD HL,rt_island_back", $"LD ({N(Rom12.UsrTable)}),HL",
                    "POP HL", "LD B,0A0h", "EXX", // HL' the text; the token is ';' for PRINT USING
                    "EX AF,AF'", "XOR A", "INC A", "EX AF,AF'", // PRINT USING's flag; no new line is due
                    "POP HL", "RET", // to BC
                    "rt_island_back:",
                    "CALL rt_island_length", "LD HL,rt_island_stack", "LDIR",
                    "LD SP,(rt_w_island_sp)", "LD HL,(rt_w_island_usr)", $"LD ({N(Rom12.UsrTable)}),HL",
                    "EX AF,AF'", "POP AF", "EX AF,AF'", "EXX", "POP HL", "POP DE", "POP BC", "EXX", "RET");
                _code.Comment("BC: the bytes from the saved SP up to 16ACh; DE: the saved SP");
                _code.Label("rt_island_length");
                _code.A("LD DE,(rt_w_island_sp)", $"LD HL,{N(Rom12.BasicStackTop)}", "OR A", "SBC HL,DE", "LD B,H", "LD C,L", "RET");
                _code.Label("rt_island_text");
                _code.Db([0xfd, 0xd1, (byte)'0', 0xff]);
                _code.Label("rt_island_stack");
                _code.Db(new byte[IslandStack]);
                break;
            case "rt_poke":
                _code.Comment("POKE: A into HL, paging the memory in as the ROM does");
                _code.Label(name);
                _code.A("LD C,A", $"CALL {N(Rom12.RomPage)}", "JR C,rt_poke_1", "DI", "OUT (2),A",
                    "rt_poke_1:", "LD (HL),C", "LD A,70h", "OUT (2),A", "EI", "RET");
                break;
            case "rt_usr":
                _code.Comment("USR: calls HL; the value of HL it returns is the result");
                _code.Label(name);
                _code.A($"LD DE,{N(Rom12.PushHl)}", "PUSH DE", "PUSH HL", "RET");
                break;
            case "rt_ext":
                _code.Comment("EXT: A twice the function's number; HL, DE and BC its arguments");
                _code.Label(name);
                _code.A("PUSH HL", "PUSH DE", "LD E,A", "LD D,0", $"LD HL,{N(Rom12.UsrTable)}", "ADD HL,DE", "LD E,(HL)", "INC HL",
                    "LD D,(HL)", "LD A,D", "OR E", "JR Z,rt_ext_1", $"LD ({N(Rom12.Hook + 1)}),DE", "POP DE", "POP HL", $"JP {N(Rom12.Hook)}",
                    "rt_ext_1:", "POP DE", "POP HL", "RET");
                break;
            default:
                WriteInteger(name);
                break;
        }
    }

    /// <summary>a &amp; b, both on the stack, b on the top. The result takes the place of both.</summary>
    private void Concat()
    {
        _code.Comment("&: a & b, b on the top; Overflow over 254 characters");
        _code.Label("rt_concat");
        _code.A(
            $"CALL {N(Rom12.MemoryCheck)}",
            "LD A,(IY+1)", "LD (rt_w_lb),A", "LD C,A", "LD B,0",
            "PUSH IY", "POP HL", "INC HL", "INC HL", "PUSH HL", // b's characters
            "ADD HL,BC", "INC HL", // a's length
            "LD A,(HL)", "LD (rt_w_la),A", "ADD A,C", $"JP C,{N(Rom12.Overflow)}", "CP 0FFh", $"JP Z,{N(Rom12.Overflow)}",
            "LD (rt_w_total),A", "INC HL", "LD (rt_w_source),HL", // a's characters
            "POP HL", "PUSH IY", "POP DE", "EX DE,HL", "OR A", "SBC HL,BC", "LD (rt_w_temp),HL", "EX DE,HL", // b's characters below IY
            "LD A,C", "OR A", "JR Z,rt_concat_1", "LDIR",
            "rt_concat_1:",
            "LD A,(rt_w_la)", "LD C,A", "LD B,0", "PUSH IY", "POP DE", "INC DE", "INC DE", "INC DE", "INC DE",
            "LD HL,(rt_w_source)", "OR A", "JR Z,rt_concat_2", "LDIR", // a's characters to IY+4
            "rt_concat_2:",
            "LD A,(rt_w_lb)", "LD C,A", "LD HL,(rt_w_temp)", "OR A", "JR Z,rt_concat_3", "LDIR", // then b's
            "rt_concat_3:",
            "INC IY", "INC IY", "LD (IY+0),1", "LD A,(rt_w_total)", "LD (IY+1),A", "RET");
    }

    /// <summary>s(m:n) of the string on the stack; HL m, DE n.</summary>
    private void Slice()
    {
        _code.Comment("s(m:n): HL m, DE n; the characters go to the end of the string, which then starts later");
        _code.Label("rt_slice");
        _code.A(
            "CALL rt_clamp_from", "LD B,A", "EX DE,HL", "CALL rt_clamp_to",
            "LD C,(IY+1)", "CP C", "JR C,rt_slice_1", "LD A,C", // n = min(n, len)
            "rt_slice_1:",
            "LD E,A", "SUB B", "JR C,rt_slice_empty", "INC A", "LD (rt_w_count),A",
            "PUSH IY", "POP HL", "INC HL", "LD D,0", "ADD HL,DE", "PUSH HL", // the last character
            "PUSH IY", "POP HL", "INC HL", "LD B,0", "ADD HL,BC", "EX DE,HL", "POP HL", // where it goes
            "LD A,(rt_w_count)", "LD C,A", "LD B,0", "LDDR",
            "EX DE,HL", "LD (HL),A", "DEC HL", "LD (HL),1", "PUSH HL", "POP IY", "RET",
            "rt_slice_empty:",
            $"CALL {N(Rom12.DropString)}", "JP rt_push_empty");
    }

    /// <summary>s(m:n) = x: BC the string variable, HL m, DE n, x on the stack.</summary>
    private void SliceAssign()
    {
        _code.Comment("s(m:n)=x: left(s,m-1) & x & the rest after n; BC the variable, HL m, DE n, x on the stack");
        _code.Label("rt_slice_assign");
        _code.A(
            "LD (rt_w_variable),BC",
            "CALL rt_clamp_from", "LD (rt_w_m),A", "EX DE,HL", "CALL rt_clamp_to", "LD (rt_w_n),A",
            "LD HL,(rt_w_variable)", "LD A,(HL)", "LD (rt_w_max),A", "INC HL", "LD A,(HL)", "INC A", "LD C,A", // C = len+1
            "LD A,(rt_w_m)", "CP C", "JR C,rt_slice_assign_1", "LD A,C",
            "rt_slice_assign_1:",
            "LD (rt_w_m),A", "LD B,A", // m' = min(m, len+1)
            "LD A,(rt_w_n)", "INC A", "CP B", "JR NC,rt_slice_assign_2", "LD A,B",
            "rt_slice_assign_2:",
            "CP C", "JR C,rt_slice_assign_3", "LD A,C",
            "rt_slice_assign_3:",
            "LD (rt_w_t),A", "LD E,A", "LD A,C", "SUB E", "LD (rt_w_tail),A", // the rest starts at t = min(max(n+1, m'), len+1)
            "LD D,A", "LD A,B", "DEC A", "ADD A,(IY+1)", $"JP C,{N(Rom12.Overflow)}", "ADD A,D", $"JP C,{N(Rom12.Overflow)}",
            "LD (rt_w_total),A", "LD HL,rt_w_max", "CP (HL)", "JR Z,rt_slice_assign_4", $"JP NC,{N(Rom12.Overflow)}",
            "rt_slice_assign_4:",
            "LD A,(rt_w_tail)", "OR A", "JR Z,rt_slice_assign_copy",
            "LD HL,(rt_w_variable)", "INC HL", "LD D,0", "LD A,(rt_w_t)", "LD E,A", "ADD HL,DE", "PUSH HL", // the rest now
            "LD HL,(rt_w_variable)", "INC HL", "LD A,(rt_w_m)", "LD E,A", "ADD HL,DE", "LD E,(IY+1)", "ADD HL,DE", // where it goes
            "POP DE", "PUSH HL", "OR A", "SBC HL,DE", "POP HL", "JR Z,rt_slice_assign_copy",
            "EX DE,HL", "LD A,(rt_w_tail)", "LD C,A", "LD B,0", "JR C,rt_slice_assign_left",
            "ADD HL,BC", "DEC HL", "EX DE,HL", "ADD HL,BC", "DEC HL", "EX DE,HL", "LDDR", "JR rt_slice_assign_copy",
            "rt_slice_assign_left:",
            "LDIR",
            "rt_slice_assign_copy:",
            "LD HL,(rt_w_variable)", "INC HL", "LD A,(rt_w_m)", "LD E,A", "LD D,0", "ADD HL,DE", "EX DE,HL",
            "PUSH IY", "POP HL", "INC HL", "LD C,(HL)", "LD B,0", "INC HL", "LD A,C", "OR A", "JR Z,rt_slice_assign_5", "LDIR",
            "rt_slice_assign_5:",
            "LD HL,(rt_w_variable)", "INC HL", "LD A,(rt_w_total)", "LD (HL),A", $"JP {N(Rom12.DropString)}");
    }

    /// <summary>NEXT: DE the variable, or 0 for NEXT alone.</summary>
    private void Next()
    {
        _code.Comment("NEXT: DE the variable or 0; finds the newest FOR frame of it, dropping what is above it");
        _code.Label("rt_next");
        _code.A(
            $"LD A,{ForFrame}", $"CALL {N(Rom12.FindFrame)}", "JP C,rt_error_8",
            "LD A,D", "OR E", "JR Z,rt_next_found",
            "LD A,(IY+1)", "CP E", "JR NZ,rt_next_skip", "LD A,(IY+2)", "CP D", "JR Z,rt_next_found",
            "rt_next_skip:",
            $"LD BC,{ForFrame}", "ADD IY,BC", "JR rt_next",
            "rt_next_found:",
            "LD (rt_w_frame),IY", "LD L,(IY+1)", "LD H,(IY+2)", $"CALL {N(Rom12.PushVariable)}",
            "LD HL,(rt_w_frame)", "LD BC,5", "ADD HL,BC", "CALL rt_push9");
        _code.Rst18(Rom12.OpAdd);
        _code.A($"CALL {N(Rom12.Duplicate)}", "LD HL,(rt_w_frame)", "INC HL", "LD A,(HL)", "INC HL", "LD H,(HL)", "LD L,A");
        _code.Rst18(Rom12.OpStore);
        _code.Comment("the sum before it was rounded is compared with the limit");
        _code.A(
            "LD HL,(rt_w_frame)", "LD BC,14", "ADD HL,BC", "CALL rt_push9", $"CALL {N(Rom12.Compare)}",
            "LD IY,(rt_w_frame)", "JR Z,rt_next_again",
            "PUSH AF", "LD A,(IY+13)", "RLA", "JR C,rt_next_down", "POP AF", "JR C,rt_next_again", "JR rt_next_exit",
            "rt_next_down:",
            "POP AF", "JR NC,rt_next_again",
            "rt_next_exit:",
            $"LD BC,{ForFrame}", "ADD IY,BC", "RET",
            "rt_next_again:",
            "LD L,(IY+3)", "LD H,(IY+4)", "POP BC", "JP (HL)");
    }

    /// <summary>DIM of an array: the sizes on the CPU stack (the last on top), DE the element size, HL the array's pointer, A the number of dimensions (bit 7: strings).</summary>
    private void Dim()
    {
        _code.Comment("DIM: makes an array at TOP; A dimensions (bit 7: strings), DE the element size, HL its pointer, the sizes on the CPU stack");
        _code.Label("rt_dim");
        _code.A(
            "POP BC", "LD (rt_w_return),BC", "LD (rt_w_variable),HL", "LD (rt_w_size),DE", "LD (rt_w_dimensions),A",
            "AND 7Fh", "LD B,A", "ADD A,A", "LD E,A", "LD D,0", "LD HL,rt_w_sizes", "ADD HL,DE", "LD (rt_w_pointer),HL",
            "LD HL,1",
            "rt_dim_1:",
            "POP DE", "PUSH HL", "LD HL,(rt_w_pointer)", "DEC HL", "LD (HL),D", "DEC HL", "LD (HL),E", "LD (rt_w_pointer),HL", "POP HL",
            "CALL rt_multiply", "JP C,rt_error_6", "DJNZ rt_dim_1",
            "LD (rt_w_elements),HL",
            "LD DE,(rt_w_size)", "CALL rt_multiply", "JP C,rt_error_6",
            "LD A,(rt_w_dimensions)", "AND 7Fh", "ADD A,A", "ADD A,3", "LD E,A", "LD D,0", "ADD HL,DE", "JP C,rt_error_6",
            "LD (rt_w_total_size),HL", "LD DE,256", "ADD HL,DE", "JP C,rt_error_6", "EX DE,HL", $"CALL {N(Rom12.MemoryCheckDe)}",
            $"LD HL,({N(Rom12.Top)})", "PUSH HL", "LD DE,(rt_w_total_size)", "ADD HL,DE", $"LD ({N(Rom12.Top)}),HL", "POP HL",
            "LD DE,(rt_w_variable)", "EX DE,HL", "LD (HL),E", "INC HL", "LD (HL),D", "EX DE,HL", // the pointer
            "PUSH HL", "LD BC,(rt_w_total_size)", "DEC BC", "LD (HL),0", "LD D,H", "LD E,L", "INC DE", "LDIR", "POP HL",
            "LD A,(rt_w_dimensions)", "AND 7Fh", "LD (HL),A", "INC HL", "LD DE,(rt_w_size)", "LD (HL),E", "INC HL", "LD (HL),D", "INC HL",
            "EX DE,HL", "LD HL,rt_w_sizes", "ADD A,A", "LD C,A", "LD B,0", "LDIR", // DE: the first element
            "LD A,(rt_w_dimensions)", "RLA", "JR NC,rt_dim_3",
            "LD A,(rt_w_size)", "SUB 2", "LD (rt_w_max),A", "LD BC,(rt_w_elements)", "EX DE,HL", "LD DE,(rt_w_size)",
            "rt_dim_2:",
            "LD A,(rt_w_max)", "LD (HL),A", "ADD HL,DE", "DEC BC", "LD A,B", "OR C", "JR NZ,rt_dim_2",
            "rt_dim_3:",
            "LD HL,(rt_w_return)", "JP (HL)");
    }

    /// <summary>The address of an array element: HL the array's pointer, A the number of subscripts, which are on the CPU stack (the last on top).</summary>
    private void Element()
    {
        _code.Comment("HL: an array element; HL the array's pointer, A the number of subscripts, on the CPU stack (the last on top)");
        _code.Label("rt_element");
        _code.A(
            "POP BC", "LD (rt_w_return),BC",
            "LD E,(HL)", "INC HL", "LD D,(HL)", "LD (rt_w_array),DE", "LD C,A", "LD A,D", "OR E", "JP Z,rt_error_5",
            "LD A,(DE)", "CP C", "JP NZ,rt_error_1",
            "LD HL,3", "ADD HL,DE", "LD B,0", "ADD HL,BC", "ADD HL,BC", "LD (rt_w_pointer),HL",
            "LD HL,0", "LD (rt_w_offset),HL", "INC HL", "LD (rt_w_multiplier),HL", "LD B,C",
            "rt_element_1:",
            "LD HL,(rt_w_pointer)", "DEC HL", "LD D,(HL)", "DEC HL", "LD E,(HL)", "LD (rt_w_pointer),HL",
            "POP HL", "PUSH HL", "OR A", "SBC HL,DE", "POP HL", "JP NC,rt_error_5", // 0 <= subscript < size
            "PUSH DE", "LD DE,(rt_w_multiplier)", "CALL rt_multiply", "LD DE,(rt_w_offset)", "ADD HL,DE", "LD (rt_w_offset),HL",
            "POP DE", "LD HL,(rt_w_multiplier)", "CALL rt_multiply", "LD (rt_w_multiplier),HL",
            "DJNZ rt_element_1",
            "LD HL,(rt_w_array)", "INC HL", "LD E,(HL)", "INC HL", "LD D,(HL)", "LD HL,(rt_w_offset)", "CALL rt_multiply",
            "EX DE,HL", "LD HL,(rt_w_pointer)", "LD B,0", "ADD HL,BC", "ADD HL,BC", "ADD HL,DE",
            "PUSH HL", "LD HL,(rt_w_return)", "EX (SP),HL", "RET");
    }
}
