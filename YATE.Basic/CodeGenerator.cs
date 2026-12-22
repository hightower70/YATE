using System.Text;

namespace YATE.Basic;

/// <summary>
/// Turns parsed BASIC lines into Z80 code: expressions on the ROM's BASIC stack, ROM calls for arithmetic and text,
/// native jumps for control flow (BASIC_COMPILER_PLAN.md, section 6). FOR and GOSUB keep their frames on the BASIC stack,
/// as the interpreter does, so NEXT and RETURN find them with the ROM's own frame search.
/// </summary>
internal sealed partial class CodeGenerator
{
    public const string EntryLabel = "rt_start";
    public const string EndOfImageLabel = "rt_image_end";

    /// <summary>The size byte of a FOR frame: header (5), step (9), limit (9).</summary>
    private const int ForFrame = 0x17;

    /// <summary>The size byte of a GOSUB frame: header and return address.</summary>
    private const int GosubFrame = 0x03;

    private readonly Z80Emitter _code;
    private readonly BasicCompilerOptions _options;
    private readonly Dictionary<int, BasicLine> _lines = new();
    private int _nextLabel;

    public CodeGenerator(int origin, BasicCompilerOptions options)
    {
        _code = new Z80Emitter(origin) { Peephole = options.Optimize };
        _options = options;
    }

    public Z80Emitter Code => _code;

    /// <summary>The address of each compiled BASIC line's first instruction, in program order.</summary>
    public List<(BasicLine Line, int Address)> LineAddresses { get; } = new();

    /// <summary>Where compiled statements end and the runtime routines begin.</summary>
    public int StatementsEnd { get; private set; }

    /// <summary>The first byte after the runtime routines: the data follow.</summary>
    public int RoutinesEnd { get; private set; }

    /// <summary>The first byte after the program and its variables: <c>TOP</c> while it runs, before DIM makes arrays.</summary>
    public int MemoryEnd { get; private set; }

    /// <summary>The line being compiled, for diagnostics.</summary>
    public BasicLine? CurrentLine { get; private set; }

    /// <summary>Writes the whole program. Throws <see cref="BasicCompileException"/> with the line in <see cref="CurrentLine"/>.</summary>
    public void Generate(IReadOnlyList<BasicLine> lines)
    {
        foreach (BasicLine line in lines)
        {
            _lines[line.Number] = line;
        }

        CollectNames(lines);
        if (_options.Optimize)
        {
            FindStaticLoops(lines);
        }
        else
        {
            _plain = 1;
        }

        StartUp(lines[0]);
        foreach (BasicLine line in lines)
        {
            CurrentLine = line;
            Line(line);
        }

        CurrentLine = null;
        _code.Comment("end of the program");
        _code.Jp(Rom12.End, "END");
        Functions();
        StatementsEnd = _code.Address;
        Routines();
        RoutinesEnd = _code.Address;
        Data(lines);
    }

    // ----------------------------------------------------------------------------------------------------------------
    // Start-up and RUN
    // ----------------------------------------------------------------------------------------------------------------

    private void StartUp(BasicLine first)
    {
        _code.Comment("start-up: check the ROM, mark the program as running, clear the variables");
        _code.Label(EntryLabel);
        _code.LdHl(Rom12.VersionCheckAddress, "VERNUM's code tells ROM 1.2");
        _code.LdDe("rt_rom_signature");
        _code.LdB(Rom12.VersionCheckBytes.Length);
        _code.Label("rt_check_rom");
        _code.Op("LD A,(DE)", 0x1a);
        _code.Op("CP (HL)", 0xbe);
        _code.Jr(Condition.NZ, "rt_wrong_rom");
        _code.Op("INC HL", 0x23);
        _code.Op("INC DE", 0x13);
        _code.Djnz("rt_check_rom");
        _code.Op("SET 2,(IX+0)", 0xdd, 0xcb, 0x00, 0xd6);
        _code.Comment("the bottom of the BASIC stack: the frame search of NEXT and RETURN stops at the 0");
        _code.A("DEC IY", "LD (IY+0),0", "LD (rt_w_base),IY");
        _code.LdHl(LineLabel(first.Number));

        _code.Comment("RUN: the variables as at start-up, an empty BASIC stack, then the line in HL");
        _code.Label("rt_run");
        _code.A("LD IY,(rt_w_base)", "PUSH HL");
        _code.LdHl("rt_template");
        _code.LdDe("rt_variables");
        _code.A("LD BC,rt_template_size", "LD A,B", "OR C", "JR Z,rt_run_1", "LDIR", "rt_run_1:");
        _code.LdHl("rt_chain");
        _code.StoreHl(Rom12.Chain, "CHAIN");
        _code.LdHl(EndOfImageLabel);
        _code.StoreHl(Rom12.Top, "TOP: BASIC's own variables and the arrays go after ours");
        _code.A("POP HL", "JP (HL)");

        _code.Label("rt_wrong_rom");
        _code.LdDe("rt_wrong_rom_text");
        _code.LdBc(WrongRomText.Length);
        _code.Rst30(0x22, "ED_BKOUT");
        _code.LdHl(0);
        _code.Ret();
    }

    private static readonly byte[] WrongRomText = Encoding.ASCII.GetBytes("This program needs TVC BASIC 1.2.\r\n");

    // ----------------------------------------------------------------------------------------------------------------
    // Lines and statements
    // ----------------------------------------------------------------------------------------------------------------

    private void Line(BasicLine line)
    {
        _code.Comment(Detokenize(line));
        _code.Label(LineLabel(line.Number));
        LineAddresses.Add((line, _code.Address));
        TrackLine();
        if (_options.StopKey)
        {
            _code.Call(Rom12.StopCheck, "CTRL+ESC");
        }

        // IF and ON go on after the first ELSE later in the line, whatever IF it belongs to, as the ROM does
        IReadOnlyList<Statement> statements = line.Statements;
        string end = $"rt_eol_{line.Number}";
        var elseLabels = statements.Select(s => s is ElseStatement ? NewLabel("else") : null).ToArray();
        for (int i = 0; i < statements.Count; i++)
        {
            string? laterElse = elseLabels.Skip(i + 1).FirstOrDefault(label => label is not null);
            Statement(statements[i], laterElse, end, elseLabels[i]);
        }

        _code.Label(end);
    }

    /// <summary>Keeps the line in run where the ROM looks for it, for errors and STOP.</summary>
    private void TrackLine()
    {
        if (_options.TrackLines && CurrentLine is { } line)
        {
            _code.LdHl($"rt_text_{line.Number}");
            _code.StoreHl(Rom12.CurrentLine, "the line for errors and STOP");
        }
    }

    /// <param name="laterElse">The label after the next ELSE of the line, or null.</param>
    /// <param name="end">The label at the end of the line.</param>
    /// <param name="elseLabel">For an ELSE: the label after it.</param>
    private void Statement(Statement statement, string? laterElse, string end, string? elseLabel)
    {
        switch (statement)
        {
            case LetStatement let:
                Let(let);
                break;
            case PrintStatement print:
                Print(print);
                break;
            case ClsStatement:
                _code.A("RST 30h", "DB 5", "RST 10h"); // CLS [ROM DFFCh]
                break;
            case GraphicsStatement graphics:
                Graphics(graphics);
                break;
            case PlotStatement plot:
                Plot(plot);
                break;
            case SetStatement set:
                Set(set);
                break;
            case SoundStatement sound:
                Sound(sound);
                break;
            case GotoStatement jump:
                _code.Jp(Target(jump.Line, jump.Offset));
                break;
            case GosubStatement gosub:
            {
                string back = NewLabel("return");
                _code.LdHl(back);
                _code.Call(Routine("rt_gosub"));
                _code.Jp(Target(gosub.Line, gosub.Offset));
                _code.Label(back);
                TrackLine();
                break;
            }

            case ReturnStatement:
                _code.Jp(Routine("rt_return"));
                break;
            case OnStatement on:
                On(on, laterElse);
                break;
            case IfStatement test:
                If(test, laterElse ?? end);
                break;
            case ElseStatement:
                _code.Jp(end);
                _code.Label(elseLabel!);
                break;
            case EndStatement:
                _code.Jp(Rom12.End, "END");
                break;
            case StopStatement:
                _code.LdA(0xf5);
                _code.Jp(Rom12.Error, "STOP");
                break;
            case ForStatement loop:
                For(loop);
                break;
            case NextStatement next:
                Next(next);
                break;
            case DimStatement dim:
                Dim(dim);
                break;
            case DataStatement:
                break;
            case ReadStatement read:
                foreach (Target target in read.Targets)
                {
                    Store(target, () => _code.Call(Routine(target.Type == ValueType.String ? "rt_read_string" : "rt_read_number")));
                }

                break;
            case RestoreStatement restore:
                if (restore.Line is { } line)
                {
                    Target(line, restore.Offset);
                }

                _code.LdHl(DataLabelFrom(restore.Line));
                _code.A("LD (rt_data_pointer),HL");
                break;
            case InputStatement input:
                Input(input);
                break;
            case GetStatement get:
                Store(get.Target, () =>
                {
                    // GET [#n:] [ROM E910h]: the keyboard's class unless n says otherwise, function 1 for input
                    DeviceClass(get.Channel, Rom12.KeyboardClass);
                    _code.A("OR 81h");
                    _code.Call(Routine("rt_get"));
                });
                break;
            case OpenStatement open:
                Open(open);
                break;
            case CloseStatement close:
                Close(close);
                break;
            case DefStatement def:
                Once($"rt_def_flag_{def.Function.Index}");
                break;
            case RunStatement run:
                _code.LdHl(run.Line is { } start ? Target(start, run.Offset) : LineLabel(_lines.Keys.Min()));
                _code.Jp("rt_run");
                break;
            case RandomizeStatement:
                _code.A("LD A,R", $"LD ({N(Rom12.RandomSeed)}),A", $"LD HL,({N(Rom12.Timer)})", $"LD ({N(Rom12.RandomSeed + 1)}),HL");
                _code.Call(Rom12.Random, "the next random number");
                break;
            case PokeStatement poke:
                Number(poke.Address);
                _code.Call(Rom12.PopAddress, Rom12.NameOf(Rom12.PopAddress));
                _code.A("PUSH HL");
                Number(poke.Value);
                _code.Call(Rom12.PopByte, Rom12.NameOf(Rom12.PopByte));
                _code.A("POP HL");
                _code.Call(Routine("rt_poke"));
                break;
            case OutStatement output:
                Number(output.Port);
                _code.Call(Rom12.PopByte, Rom12.NameOf(Rom12.PopByte));
                _code.A("PUSH AF");
                Number(output.Value);
                _code.Call(Rom12.PopByte, Rom12.NameOf(Rom12.PopByte));
                _code.A("POP BC", "LD C,B", "OUT (C),A");
                break;
            case ExtStatement ext:
                Ext(ext);
                break;
            default:
                throw new BasicCompileException($"{statement.GetType().Name} is not compiled yet.", statement.Offset);
        }
    }

    private void Let(LetStatement let)
    {
        if (let.Target is Slice slice)
        {
            if (slice.Text is not Target text)
            {
                throw new BasicCompileException("A slice of a slice is not compiled yet as the target of LET.", slice.Offset);
            }

            Address(text);
            _code.A("PUSH HL");
            StringValue(let.Value);
            SliceBounds(slice);
            _code.A("POP BC");
            _code.Call(Routine("rt_slice_assign"));
            return;
        }

        if (IntLet((Target)let.Target, let.Value))
        {
            return;
        }

        Store((Target)let.Target, () => Value(let.Value));
    }

    /// <summary>Works out the value with <paramref name="value"/>, which leaves it on the BASIC stack, and stores it in the target.</summary>
    private void Store(Target target, Action value)
    {
        if (target is VariableReference variable)
        {
            value();
            _code.LdHl(Variable(variable).DataLabel);
        }
        else
        {
            Address(target);
            _code.A("PUSH HL");
            value();
            _code.A("POP HL");
        }

        if (target.Type == ValueType.String)
        {
            _code.Call(Rom12.StoreString, Rom12.NameOf(Rom12.StoreString));
        }
        else
        {
            _code.Rst18(Rom12.OpStore);
        }
    }

    private void Print(PrintStatement print)
    {
        // to the screen (the editor) as PRINT does, or to the printer as LPRINT does [ROM E570h]
        _code.Op(print.Printer ? "LD (IX+5),40h" : "LD (IX+5),20h", 0xdd, 0x36, 0x05, (byte)(print.Printer ? 0x40 : 0x20));
        PrintSeparator last = PrintSeparator.None;
        bool usingFormat = print.Items.Any(item => item.Place == PrintPlace.Using);
        bool started = false; // past #, USING and AT: PRINT USING prints the format's first characters here [ROM E5DCh]
        foreach (PrintItem item in print.Items)
        {
            if (usingFormat && !started && item.Place is not (PrintPlace.Channel or PrintPlace.Using or PrintPlace.At))
            {
                started = true;
                _code.Call(Rom12.UsingLiterals, "the format up to its first field");
            }

            switch (item.Place)
            {
                case PrintPlace.Channel:
                    DeviceClass(item.Value, 0);
                    last = PrintSeparator.None;
                    continue;
                case PrintPlace.Using:
                    Using(item.Value!);
                    last = PrintSeparator.None;
                    continue;
                case PrintPlace.At:
                    // the row is checked before the column is worked out, as the ROM does
                    Number(item.Value!);
                    _code.Call(Rom12.PopByte, Rom12.NameOf(Rom12.PopByte));
                    _code.A("PUSH AF");
                    Number(item.Column!);
                    _code.Call(Rom12.PopByte, Rom12.NameOf(Rom12.PopByte));
                    _code.A("LD B,A", "POP AF", "LD C,A");
                    _code.Call(Rom12.CursorTo, Rom12.NameOf(Rom12.CursorTo));
                    last = PrintSeparator.None;
                    continue;
                case PrintPlace.Tab:
                    Number(item.Value!);
                    _code.Call(Rom12.PopByte, Rom12.NameOf(Rom12.PopByte));
                    _code.A("LD B,A", "LD C,0");
                    _code.Call(Rom12.CursorTo, Rom12.NameOf(Rom12.CursorTo));
                    break;
            }

            if (usingFormat && item.Place == PrintPlace.None && item.Value is { } formatted)
            {
                // each value takes the next field of the format, from its start again when it is used up
                _code.Call(Routine("rt_using_next"));
                if (formatted.Type == ValueType.String)
                {
                    StringValue(formatted);
                    _code.Call(Routine("rt_using_string"));
                }
                else
                {
                    Number(formatted);
                    _code.Call(Routine("rt_using_number"));
                }
            }
            else if (usingFormat && item.Place == PrintPlace.Tab)
            {
                _code.Call(Rom12.UsingLiterals, "the format up to its next field");
            }

            switch (item.Place == PrintPlace.Tab || usingFormat ? null : item.Value)
            {
                case StringLiteral text:
                    _code.LdHl(String(text.Bytes));
                    _code.Call(Rom12.PrintText, Rom12.NameOf(Rom12.PrintText));
                    break;
                case { Type: ValueType.String } text:
                    StringValue(text);
                    _code.Call(Routine("rt_print_string"));
                    break;
                case { } value:
                    Number(value);
                    _code.Call(Rom12.PrintNumber, Rom12.NameOf(Rom12.PrintNumber));
                    _code.Call(Rom12.DropNumber, Rom12.NameOf(Rom12.DropNumber));
                    break;
            }

            if (item.Separator == PrintSeparator.Comma)
            {
                _code.LdA(0x09);
                _code.Call(Rom12.PrintCharacter, "next column");
            }

            if (usingFormat && item.Separator != PrintSeparator.None)
            {
                _code.Call(Rom12.UsingLiterals, "the format up to its next field");
            }

            last = item.Separator;
        }

        if (usingFormat && !started)
        {
            _code.Call(Rom12.UsingLiterals, "the format up to its first field");
        }

        if (last == PrintSeparator.None)
        {
            _code.Call(Rom12.PrintNewLine, Rom12.NameOf(Rom12.PrintNewLine));
        }
    }

    /// <summary>PRINT USING's format into BAS_BUFFER, with its pointer and end [ROM E583h].</summary>
    private void Using(Expression format)
    {
        StringValue(format);
        _code.LdHl(Rom12.UsingBuffer);
        _code.A("LD (HL),7Fh", "PUSH HL");
        _code.Call(Rom12.StoreString, Rom12.NameOf(Rom12.StoreString));
        _code.A("POP HL", "INC HL", "LD E,(HL)", "LD D,0", "INC HL", $"LD ({N(Rom12.UsingPointer)}),HL", "ADD HL,DE", "LD (HL),D",
            $"LD ({N(Rom12.UsingEnd)}),HL");
    }

    /// <summary>GRAPHICS 2, 4 or 16 [ROM E733h].</summary>
    private void Graphics(GraphicsStatement graphics)
    {
        Number(graphics.Mode);
        string set = NewLabel("vmode");
        _code.Call(Rom12.PopByte, Rom12.NameOf(Rom12.PopByte));
        _code.A("LD C,0", "CP 2", $"JR Z,{set}", "INC C", "CP 4", $"JR Z,{set}", "INC C", "CP 16", $"JP NZ,{Error(Rom12.BadArgument)}");
        _code.Label(set);
        _code.A("RST 30h", "DB 4", "RST 10h"); // VMODE
    }

    /// <summary>The system calls of PLOT, as the ROM makes them [ROM E74Dh].</summary>
    private void Plot(PlotStatement plot)
    {
        foreach (PlotStep step in plot.Steps)
        {
            switch (step.Action)
            {
                case PlotAction.Move:
                    Number(step.X!);
                    _code.Call(Rom12.PopHl, Rom12.NameOf(Rom12.PopHl));
                    _code.A("PUSH HL");
                    Number(step.Y!);
                    _code.Call(Rom12.PopHl, Rom12.NameOf(Rom12.PopHl));
                    _code.A("EX DE,HL", "POP BC", "RST 30h", "DB 6", "RST 10h"); // BABS: BC = x, DE = y
                    break;
                case PlotAction.PenDown:
                    _code.A("RST 30h", "DB 8"); // BON
                    break;
                case PlotAction.PenUp:
                    _code.A("RST 30h", "DB 9"); // BOFF
                    break;
                case PlotAction.Paint:
                    _code.A("RST 30h", "DB 0Ah", "RST 10h"); // FILL
                    break;
            }
        }
    }

    /// <summary>SET [ROM E790h]: most settings are system variables; PALETTE and CHARACTER are system calls.</summary>
    private void Set(SetStatement set)
    {
        foreach (SetItem item in set.Items)
        {
            switch (item.Token)
            {
                case Tok.Character or Tok.Palette:
                    SetBytes(item);
                    break;
                case Tok.Border:
                    Number(item.Values[0]);
                    _code.Call(Rom12.PopByte, Rom12.NameOf(Rom12.PopByte));
                    _code.A("ADD A,A", $"LD ({N(Rom12.Border)}),A");
                    break;
                default:
                    Number(item.Values[0]);
                    _code.Call(Rom12.PopByte, Rom12.NameOf(Rom12.PopByte));
                    int place = item.Token switch
                    {
                        Tok.Mode => Rom12.LineMode,
                        Tok.Style => Rom12.LineStyle,
                        Tok.Ink => Rom12.Ink,
                        Tok.Paper => Rom12.Paper,
                        Tok.Delay => Rom12.KeyDelay,
                        _ => Rom12.KeyRate,
                    };
                    _code.A($"LD ({N(place)}),A");
                    break;
            }
        }
    }

    /// <summary>
    /// SET CHARACTER code,bytes and SET PALETTE bytes: the bytes go into the buffer at 1941h, the rest of its 127 bytes
    /// zero, then DEFC or PAL is called through SYSCALL_AGAIN as the ROM does [ROM E79Bh].
    /// </summary>
    private void SetBytes(SetItem item)
    {
        bool character = item.Token == Tok.Character;
        IEnumerable<Expression> bytes = item.Values;
        if (character)
        {
            Number(item.Values[0]);
            _code.Call(Rom12.PopByte, Rom12.NameOf(Rom12.PopByte));
            _code.A("PUSH AF");
            bytes = bytes.Skip(1);
        }

        _code.A(character ? "LD A,0Bh" : "LD A,0Ch", $"LD ({N(Rom12.SyscallCode)}),A");
        int count = 0;
        foreach (Expression value in bytes)
        {
            Number(value);
            _code.Call(Rom12.PopByte, Rom12.NameOf(Rom12.PopByte));
            _code.A($"LD ({N(Rom12.SetBuffer + count)}),A");
            count++;
        }

        // the rest of the 127 bytes zero; after all 127 the ROM writes one zero more
        string fill = NewLabel("fill");
        _code.A($"LD HL,{N(Rom12.SetBuffer + count)}", $"LD B,{(count == 127 ? 1 : 127 - count)}");
        _code.Label(fill);
        _code.A("LD (HL),0", "INC HL", $"DJNZ {fill}");

        _code.A($"LD DE,{N(Rom12.SetBuffer)}");
        _code.A(character ? ["POP AF", "LD C,A"] : ["LD C,0BDh"]);
        _code.A($"CALL {N(Rom12.SyscallAgain)}", "RST 10h");
    }

    /// <summary>SOUND [ROM E833h]: each statement starts from the ROM's pitch, duration and volume.</summary>
    private void Sound(SoundStatement sound)
    {
        _code.A($"LD HL,{N(Rom12.DefaultPitch)}", $"LD ({N(Rom12.Pitch)}),HL");
        _code.A($"LD HL,{N(Rom12.DefaultVolumeDuration)}", $"LD ({N(Rom12.Volume)}),HL");
        _code.A($"LD HL,{N(Rom12.SoundIrq)}", "LD (HL),0FFh");
        foreach (SoundStep step in sound.Steps)
        {
            switch (step.Action)
            {
                case SoundAction.Set when step.Token == Tok.Pitch:
                    Number(step.Value!);
                    _code.Call(Rom12.PopHl, Rom12.NameOf(Rom12.PopHl));
                    // stored first, then a negative pitch is Bad argument
                    _code.A($"LD ({N(Rom12.Pitch)}),HL", $"JP M,{Error(Rom12.BadArgument)}");
                    break;
                case SoundAction.Set:
                    Number(step.Value!);
                    _code.Call(Rom12.PopByte, Rom12.NameOf(Rom12.PopByte));
                    _code.A($"LD ({N(step.Token == Tok.Volume ? Rom12.Volume : Rom12.Volume + 1)}),A");
                    break;
                case SoundAction.Tone:
                    _code.A($"LD DE,({N(Rom12.Pitch)})", $"LD BC,({N(Rom12.Volume)})", "RST 30h", "DB 33h"); // TONE_SET
                    _code.A("XOR A", $"LD ({N(Rom12.SoundIrq)}),A");
                    break;
                case SoundAction.Allow:
                    _code.A("XOR A", $"LD ({N(Rom12.SoundIrq)}),A");
                    break;
            }
        }
    }

    private void If(IfStatement test, string otherwise)
    {
        Branch(test.Condition, otherwise);
        if (test.ThenLine is { } line)
        {
            _code.Jp(Target(line, test.Offset));
        }
    }

    private void On(OnStatement on, string? laterElse)
    {
        Number(on.Selector);
        _code.Call(Rom12.PopHl, Rom12.NameOf(Rom12.PopHl));
        string table = NewLabel("on_table");
        _code.LdDe(table);
        _code.LdB(on.Lines.Count);
        _code.Call(Routine("rt_on"));
        _code.Jp(Condition.C, laterElse ?? Error(Rom12.BadArgument));
        string back = NewLabel("return");
        if (on.Gosub)
        {
            _code.A("PUSH HL");
            _code.LdHl(back);
            _code.Call(Routine("rt_gosub"));
            _code.A("POP HL");
        }

        _code.A("JP (HL)");
        _code.Label(table);
        foreach (int line in on.Lines)
        {
            _code.Dw(Target(line, on.Offset));
        }

        _code.Label(back);
        if (on.Gosub)
        {
            TrackLine();
        }
    }

    private void For(ForStatement loop)
    {
        string body = NewLabel("for");
        if (loop.Variable is VariableReference variable)
        {
            Number(loop.Start);
            _code.LdHl(Variable(variable).DataLabel);
            _code.Rst18(Rom12.OpStore);
            Number(loop.Limit);
            Step(loop.Step);
            _code.LdDe(Variable(variable).DataLabel);
        }
        else
        {
            Address(loop.Variable);
            _code.A("PUSH HL");
            Number(loop.Start);
            _code.A("POP HL", "PUSH HL");
            _code.Rst18(Rom12.OpStore);
            Number(loop.Limit);
            Step(loop.Step);
            _code.A("POP DE");
        }

        _code.LdHl(body);
        _code.Call(Routine("rt_for"));
        if (_staticLoops.TryGetValue(loop, out int slot))
        {
            _code.LdHl(LoopSlot(slot));
            _code.Call(Routine("rt_for_int"));
        }

        _code.Label(body);
        TrackLine();

        void Step(Expression? step)
        {
            Number(step ?? new NumberLiteral(YATE.Core.Emulation.Basic.TvcBasicNumber.Parse("1"), loop.Offset));
        }
    }

    private void Next(NextStatement next)
    {
        if (_staticLoops.TryGetValue(next, out int slot))
        {
            _code.LdHl(LoopSlot(slot));
            _code.LdDe(Variable(_loopVariables[slot]).DataLabel);
            _code.Call(Routine("rt_next_int"));
            return;
        }

        switch (next.Variable)
        {
            case null:
                _code.LdDe(0);
                break;
            case VariableReference variable:
                _code.LdDe(Variable(variable).DataLabel);
                break;
            case { } target:
                Address(target);
                _code.A("EX DE,HL");
                break;
        }

        _code.Call(Routine("rt_next"));
    }

    private void Dim(DimStatement dim)
    {
        foreach (Declaration declaration in dim.Declarations)
        {
            if (declaration.Bounds.Count == 0)
            {
                // a string's maximum length is fixed when compiling; DIM only checks it is not made twice
                if (!_stringLengths.TryGetValue(declaration.Name, out int length) || length < 0)
                {
                    _code.Jp(Error(Rom12.BadArgument));
                    continue;
                }

                Once(_dimFlags[declaration.Name]);
                continue;
            }

            ArrayInfo array = _arrays[declaration.Name];
            _code.A($"LD HL,({array.SlotLabel})", "LD A,H", "OR L");
            _code.Jp(Condition.NZ, Error(Rom12.DeclaredTwice));
            foreach (Expression bound in declaration.Bounds)
            {
                Number(bound);
                _code.Call(Rom12.PopHl, Rom12.NameOf(Rom12.PopHl));
                _code.Call(Routine("rt_bound"));
                _code.A("PUSH HL");
            }

            if (array.IsString)
            {
                if (declaration.Length is null)
                {
                    _code.LdDe(18 + 2);
                }
                else
                {
                    Number(declaration.Length);
                    _code.Call(Rom12.PopHl, Rom12.NameOf(Rom12.PopHl));
                    _code.Call(Routine("rt_length"));
                    _code.A("EX DE,HL");
                }
            }
            else
            {
                _code.LdDe(6);
            }

            _code.LdHl(array.SlotLabel);
            _code.LdA(declaration.Bounds.Count | (array.IsString ? 0x80 : 0));
            _code.Call(Routine("rt_dim"));
        }
    }

    /// <summary>A flag that DIM or DEF sets: "Variable declared twice" when it is set already.</summary>
    private void Once(string flag)
    {
        _code.A($"LD A,({flag})", "OR A");
        _code.Jp(Condition.NZ, Error(Rom12.DeclaredTwice));
        _code.A("INC A", $"LD ({flag}),A");
    }

    private void Input(InputStatement input)
    {
        if (input.Channel is not null)
        {
            // INPUT #n: reads the line from that class; the "? " only on the screen [ROM E207h]
            string quiet = NewLabel("input");
            DeviceClass(input.Channel, Rom12.ScreenClass);
            _code.A($"CP {Rom12.ScreenClass:X2}h", $"JR NZ,{quiet}");
            _code.LdHl(Rom12.InputPrompt, "\"? \"");
            _code.Call(Rom12.PrintText, Rom12.NameOf(Rom12.PrintText));
            _code.A($"{quiet}:");
        }
        else
        {
            _code.Op("LD (IX+5),20h", 0xdd, 0x36, 0x05, 0x20);
            switch (input.Prompt)
            {
                case null:
                    _code.LdHl(Rom12.InputPrompt, "\"? \"");
                    _code.Call(Rom12.PrintText, Rom12.NameOf(Rom12.PrintText));
                    break;
                case StringLiteral text:
                    _code.LdHl(String(text.Bytes));
                    _code.Call(Rom12.PrintText, Rom12.NameOf(Rom12.PrintText));
                    break;
                case { } prompt:
                    StringValue(prompt);
                    _code.Call(Routine("rt_print_string"));
                    break;
            }
        }

        _code.Call(Routine("rt_input_line"));
        foreach (Target target in input.Targets)
        {
            Store(target, () => _code.Call(Routine(target.Type == ValueType.String ? "rt_input_string" : "rt_input_number")));
        }
    }

    /// <summary>
    /// A: the device class of <c>#n</c>, 16·(n AND 7), or <paramref name="defaultClass"/> without it; stored at 1705h,
    /// where the ROM's character routines look [ROM FBFDh].
    /// </summary>
    private void DeviceClass(Expression? channel, byte defaultClass)
    {
        if (channel is null)
        {
            _code.LdA(defaultClass);
        }
        else
        {
            Number(channel);
            _code.Call(Rom12.PopByte, Rom12.NameOf(Rom12.PopByte));
            _code.A("AND 7", "ADD A,A", "ADD A,A", "ADD A,A", "ADD A,A");
        }

        _code.A($"LD ({N(Rom12.OutputClass)}),A");
    }

    /// <summary>A must be the cassette's or a card's class, else error 255 [ROM E8B2h].</summary>
    private void FileClass()
    {
        string good = NewLabel("file");
        _code.A($"CP {Rom12.CassetteClass:X2}h", $"JR Z,{good}", $"CP {Rom12.CardClass:X2}h");
        _code.Jp(Condition.NZ, Error(0xff));
        _code.A($"{good}:");
    }

    /// <summary>OPEN [ROM E8C9h]: function 3 of the class, 80h added for reading; DE the name, as a string's length byte.</summary>
    private void Open(OpenStatement open)
    {
        DeviceClass(open.Channel, Rom12.CassetteClass);
        FileClass();
        _code.A($"OR {(open.Output ? 0x03 : 0x83):X2}h", "LD C,A");
        if (open.Name is { } name)
        {
            _code.A("PUSH BC");
            StringValue(name);
            _code.A("PUSH IY");
            _code.Call(Rom12.DropString, Rom12.NameOf(Rom12.DropString));
            _code.A("POP DE", "INC DE", "POP BC");
        }
        else
        {
            _code.LdDe(Rom12.NoFileName);
        }

        _code.A("LD A,C", $"LD ({N(Rom12.FileBuffer)}),A", $"CALL {N(Rom12.Syscall)}", "RST 10h");
    }

    /// <summary>CLOSE [ROM E89Bh]: function 4 of the class, 80h added for the file being read.</summary>
    private void Close(CloseStatement close)
    {
        DeviceClass(close.Channel, Rom12.CassetteClass);
        if (!close.Output)
        {
            _code.A("OR 80h");
        }

        _code.A("LD C,A", "AND 7Fh");
        FileClass();
        _code.A("LD A,C", "OR 04h", $"CALL {N(Rom12.Syscall)}", "RST 10h");
    }

    private void Ext(ExtStatement ext)
    {
        Number(ext.Function);
        _code.Call(Rom12.PopByte, Rom12.NameOf(Rom12.PopByte));
        _code.A("CP 7");
        _code.Jp(Condition.NC, Error(Rom12.BadArgument));
        _code.A("ADD A,A", "PUSH AF");
        for (int i = 0; i < ext.Arguments.Count; i++)
        {
            Number(ext.Arguments[i]);
            _code.Call(Rom12.PopHl, Rom12.NameOf(Rom12.PopHl));
            if (i < 2)
            {
                _code.A("PUSH HL");
            }
            else
            {
                _code.A("LD B,H", "LD C,L");
            }
        }

        // HL, DE and BC: the arguments, as EXT gives them
        if (ext.Arguments.Count < 3)
        {
            _code.LdBc(0);
        }

        _code.A(ext.Arguments.Count >= 2 ? "POP DE" : "LD DE,0", ext.Arguments.Count >= 1 ? "POP HL" : "LD HL,0", "POP AF");
        _code.Call(Routine("rt_ext"));
    }

    private string Target(int line, int offset)
    {
        if (!_lines.ContainsKey(line))
        {
            throw new BasicCompileException($"There is no line {line}: Line missing.", offset);
        }

        return LineLabel(line);
    }

    private string NewLabel(string kind) => $"rt_{kind}_{_nextLabel++}";

    public static string LineLabel(int number) => $"L{number}";

    /// <summary>A number as the assembler reads it: <c>0FA7Ch</c>.</summary>
    private static string N(int value) => $"0{value & 0xffff:X4}h";

    private static string Detokenize(BasicLine line)
    {
        byte[] program = [.. line.Text, 0];
        return YATE.Core.Emulation.Files.PortableTvcBasicProgram.Detokenize(program).TrimEnd('\n');
    }
}
