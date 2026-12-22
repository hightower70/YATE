using System.Globalization;
using YATE.Core.Emulation.Basic;

namespace YATE.Basic;

/// <summary>
/// Phase 6 (BASIC_COMPILER_PLAN.md): constant folding, 16-bit integer code that falls back to the ROM's arithmetic
/// whenever it could differ, and static FOR loops. Every number still lives in BASIC's format in its variable, so the
/// debugger, VARPTR and the ROM see what they saw before; the integer code only skips the work in between.
/// </summary>
/// <remarks>
/// An integer path is taken only when the value of every variable in the expression is an integer from -32767 to 32767
/// and no step overflows 16 bits: then the ROM's BCD arithmetic is exact too, so both give the same number, and the
/// integer path writes the same bytes as the ROM (checked by the corpus and BasicOptimisationTests). Before it, a check
/// that the BASIC stack has the room the ROM's path would have needed (FC8Eh's 256 bytes for each push) sends a program
/// that is short of memory down the ROM's path, so "No memory" comes at the same place.
/// </remarks>
internal sealed partial class CodeGenerator
{
    /// <summary>What the optimisations did, for the build report.</summary>
    internal int FoldedConstants { get; private set; }

    internal int IntegerPaths { get; private set; }

    internal int StaticLoops => _loopVariables.Count;

    internal int DirectStores { get; private set; }

    internal int PeepholeChanges => _code.PeepholeChanges;

    /// <summary>The FOR and NEXT statements of loops that are entered only through FOR and left only through NEXT.</summary>
    private readonly Dictionary<Statement, int> _staticLoops = new(ReferenceEqualityComparer.Instance);

    /// <summary>The build report: where the bytes went and what the optimisations did.</summary>
    internal string Report(int entry)
    {
        string sizes = string.Create(CultureInfo.InvariantCulture,
            $"Size: {StatementsEnd - entry} bytes of statements, {RoutinesEnd - StatementsEnd} of runtime routines, {_code.Address - RoutinesEnd} of data.");
        return _options.Optimize
            ? sizes + string.Create(CultureInfo.InvariantCulture,
                $" Optimised: {FoldedConstants} constants folded, {IntegerPaths} integer paths, {DirectStores} direct stores, {StaticLoops} static FOR loops, {PeepholeChanges} peephole changes.")
            : sizes + " Not optimised.";
    }

    /// <summary>The variables of the static loops, by their slot.</summary>
    private readonly List<VariableReference> _loopVariables = [];

    /// <summary>Above 0 while the ROM's path of an integer region is written: it takes no integer paths of its own.</summary>
    private int _plain;

    /// <summary>Largest value of the integer code; -32768 is left to the ROM.</summary>
    private const int IntegerLimit = 32767;

    // ----------------------------------------------------------------------------------------------------------------
    // Constant folding
    // ----------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// The value of an expression made of integer literals with + - * / and unary minus, when it is an integer below
    /// 10^10: the ROM computes such values exactly, so the result does not depend on how. A division is folded only when
    /// it leaves no remainder (and never by 0, which is the ROM's error).
    /// </summary>
    private static bool TryConstant(Expression expression, out long value)
    {
        value = 0;
        switch (expression)
        {
            case NumberLiteral literal:
                if (literal.Value.IsZero)
                {
                    return true;
                }

                if (literal.Value.Exponent is < 0 or > 9)
                {
                    return false;
                }

                decimal d = literal.Value.ToDecimal();
                if (d != decimal.Truncate(d) || Math.Abs(d) >= 10_000_000_000m)
                {
                    return false;
                }

                value = (long)d;
                return true;
            case UnaryExpression { Operator: Tok.Minus } negate when TryConstant(negate.Operand, out long operand):
                value = -operand;
                return true;
            case BinaryExpression binary when binary.Type == ValueType.Number && !binary.IsRelation
                && TryConstant(binary.Left, out long left) && TryConstant(binary.Right, out long right):
                switch (binary.Operator)
                {
                    case Tok.Plus:
                        value = left + right;
                        break;
                    case Tok.Minus:
                        value = left - right;
                        break;
                    case Tok.Multiply:
                        if (Math.Abs(left) >= 100_000 && Math.Abs(right) >= 100_000)
                        {
                            return false;
                        }

                        value = left * right;
                        break;
                    case Tok.Divide when right != 0 && left % right == 0:
                        value = left / right;
                        break;
                    default:
                        return false;
                }

                return Math.Abs(value) < 10_000_000_000L;
            default:
                return false;
        }
    }

    private static TvcBasicNumber FromInteger(long value)
    {
        if (value == 0)
        {
            return TvcBasicNumber.Zero;
        }

        string digits = Math.Abs(value).ToString(CultureInfo.InvariantCulture);
        return TvcBasicNumber.Create(digits.PadRight(TvcBasicNumber.Digits, '0'), digits.Length - 1, value < 0);
    }

    // ----------------------------------------------------------------------------------------------------------------
    // Integer expressions
    // ----------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// True if the expression can be worked out in 16 bits when its variables hold small integers: integer literals,
    /// numeric variables and array elements, + - * / and unary minus. Nothing in it has a side effect, so it can be
    /// worked out again by the ROM's path when the integer path gives up half-way.
    /// </summary>
    private bool IntCandidate(Expression expression) => expression switch
    {
        _ when TryConstant(expression, out long c) => Math.Abs(c) <= IntegerLimit,
        VariableReference { Type: ValueType.Number } => true,
        ArrayElement { Type: ValueType.Number } element => _arrays.TryGetValue(element.Name, out ArrayInfo? array)
            && (array.Dimensions == 0 || array.Dimensions == element.Subscripts.Count) && element.Subscripts.All(IntCandidate),
        UnaryExpression { Operator: Tok.Minus } negate => IntCandidate(negate.Operand),
        BinaryExpression { Operator: Tok.Plus or Tok.Minus or Tok.Multiply or Tok.Divide, Type: ValueType.Number } binary =>
            IntCandidate(binary.Left) && IntCandidate(binary.Right),
        _ => false,
    };

    /// <summary>How many numbers the ROM's path has on the BASIC stack at most while it works the expression out.</summary>
    private static int Depth(Expression expression) => expression switch
    {
        _ when TryConstant(expression, out long _) => 1,
        ArrayElement element => Math.Max(1, element.Subscripts.Select(Depth).DefaultIfEmpty(0).Max()),
        UnaryExpression unary => Depth(unary.Operand),
        BinaryExpression binary => Math.Max(Depth(binary.Left), 1 + Depth(binary.Right)),
        _ => 1,
    };

    /// <summary>HL: the value of an <see cref="IntCandidate"/> expression; jumps to <paramref name="bail"/> when it is not a small integer.</summary>
    private void IntCode(Expression expression, string bail)
    {
        if (TryConstant(expression, out long constant))
        {
            _code.LdHl((int)constant & 0xffff, constant.ToString(CultureInfo.InvariantCulture));
            return;
        }

        switch (expression)
        {
            case VariableReference variable:
                _code.LdHl(Variable(variable).DataLabel);
                _code.Call(Routine("rt_ivar"));
                _code.Jp(Condition.C, bail);
                break;
            case ArrayElement element:
                ArrayInfo array = _arrays[element.Name];
                foreach (Expression subscript in element.Subscripts)
                {
                    IntCode(subscript, bail);
                    _code.A("PUSH HL");
                }

                _code.LdHl(array.SlotLabel);
                _code.LdA(element.Subscripts.Count);
                _code.Call(Routine("rt_element"));
                _code.Call(Routine("rt_ivar"));
                _code.Jp(Condition.C, bail);
                break;
            case UnaryExpression negate:
                IntCode(negate.Operand, bail);
                _code.A("EX DE,HL", "LD HL,0", "OR A", "SBC HL,DE");
                _code.Jp(Condition.PE, bail);
                break;
            case BinaryExpression binary:
                bool constantRight = TryConstant(binary.Right, out long right);
                IntCode(binary.Left, bail);
                if (constantRight)
                {
                    _code.LdDe((int)right & 0xffff);
                }
                else
                {
                    _code.A("PUSH HL");
                    IntCode(binary.Right, bail);
                    _code.A("EX DE,HL", "POP HL");
                }

                switch (binary.Operator)
                {
                    case Tok.Plus:
                        _code.A("OR A", "ADC HL,DE");
                        _code.Jp(Condition.PE, bail);
                        break;
                    case Tok.Minus:
                        _code.A("OR A", "SBC HL,DE");
                        _code.Jp(Condition.PE, bail);
                        break;
                    case Tok.Multiply:
                        _code.Call(Routine("rt_imul"));
                        _code.Jp(Condition.C, bail);
                        break;
                    default:
                        _code.Call(Routine("rt_idiv"));
                        _code.Jp(Condition.C, bail);
                        break;
                }

                break;
        }
    }

    /// <summary>
    /// An integer path and the ROM's path for the same work. The integer path runs only when the BASIC stack has room
    /// for <paramref name="depth"/> numbers (as the ROM's path checks), and gives up by jumping to the label it is given,
    /// where the CPU stack is put back as it was.
    /// </summary>
    private void IntRegion(int depth, Action<string> fast, Action slow)
    {
        string bail = NewLabel("islow"), done = NewLabel("ifast");
        _code.A("LD (rt_w_isp),SP");
        _code.LdDe(RoomFor(depth));
        _code.Call(Routine("rt_iroom"));
        _code.Jp(Condition.C, bail);
        fast(bail);
        _code.Jp(done);
        _code.Label(bail);
        _code.A("LD SP,(rt_w_isp)");
        _plain++;
        slow();
        _plain--;
        _code.Label(done);
        IntegerPaths++;
    }

    /// <summary>
    /// The bytes the integer path wants free above TOP for an expression the ROM works out with <paramref name="depth"/>
    /// numbers on the BASIC stack: FC8Eh wants 256 free at each push, and the ROM's arithmetic keeps its work below the
    /// numbers. It asks for more than the ROM needs, never less, so a program short of memory takes the ROM's path.
    /// </summary>
    private static int RoomFor(int depth) => 256 + 9 * (depth + 1) + 64;

    /// <summary>HL: a number as FAC3h pops it (an integer from -32768 to 32767, else "Bad argument").</summary>
    private void NumberToHl(Expression expression)
    {
        if (_plain == 0 && IntCandidate(expression) && expression is not NumberLiteral)
        {
            IntRegion(Depth(expression), bail => IntCode(expression, bail), () =>
            {
                Number(expression);
                _code.Call(Rom12.PopHl, Rom12.NameOf(Rom12.PopHl));
            });
            return;
        }

        Number(expression);
        _code.Call(Rom12.PopHl, Rom12.NameOf(Rom12.PopHl));
    }

    /// <summary>A number onto the BASIC stack through the integer path, if there is one worth taking. False if not.</summary>
    private bool IntNumber(Expression expression)
    {
        if (_plain > 0 || expression is not (UnaryExpression or BinaryExpression))
        {
            return false;
        }

        if (TryConstant(expression, out long constant))
        {
            // folded: the ROM's arithmetic on these integers is exact, so the result is this literal
            FoldedConstants++;
            Number(new NumberLiteral(FromInteger(constant), expression.Offset));
            return true;
        }

        if (!IntCandidate(expression))
        {
            return false;
        }

        IntRegion(Depth(expression), bail =>
        {
            IntCode(expression, bail);
            _code.Call(Rom12.PushHl, Rom12.NameOf(Rom12.PushHl));
        }, () => Number(expression));
        return true;
    }

    /// <summary>LET of a number: a literal or a variable is copied, an integer expression stored by the integer path. False if neither.</summary>
    private bool IntLet(Target target, Expression value)
    {
        if (_plain > 0)
        {
            return false;
        }

        if (target is VariableReference { Type: ValueType.Number } variable)
        {
            string data = Variable(variable).DataLabel;
            string? source = null;
            if (TryConstant(value, out long c) || value is NumberLiteral)
            {
                // a literal has at most 10 digits, so VAR's rounding changes nothing: its 6 bytes are the variable's
                TvcBasicNumber number = value is NumberLiteral literal ? literal.Value : FromInteger(c);
                if (number.ToConstant()[0] == 0)
                {
                    source = Constant(number) + "+1";
                }
            }
            else if (value is VariableReference { Type: ValueType.Number } from)
            {
                source = Variable(from).DataLabel; // FA63h pushes it with 00 as its lowest digits: VAR stores it unchanged
            }

            if (source is not null)
            {
                IntRegion(1, _ =>
                {
                    _code.A($"LD HL,{source}");
                    _code.LdDe(data);
                    _code.A("LD BC,6", "LDIR");
                    if (TryConstant(value, out long _) && value is not NumberLiteral)
                    {
                        FoldedConstants++;
                    }
                }, () => Store(target, () => Value(value)));
                IntegerPaths--;
                DirectStores++;
                return true;
            }

            if (IntCandidate(value))
            {
                IntRegion(Depth(value), bail =>
                {
                    IntCode(value, bail);
                    _code.LdDe(data);
                    _code.Call(Routine("rt_iput"));
                }, () => Store(target, () => Value(value)));
                return true;
            }

            return false;
        }

        if (target is ArrayElement { Type: ValueType.Number } element && IntCandidate(value))
        {
            Address(element);
            _code.A("PUSH HL");
            IntRegion(Depth(value), bail =>
            {
                IntCode(value, bail);
                _code.A("POP DE");
                _code.Call(Routine("rt_iput"));
            }, () =>
            {
                Value(value);
                _code.A("POP HL");
                _code.Rst18(Rom12.OpStore);
            });
            return true;
        }

        return false;
    }

    /// <summary>A numeric relation compared by the integer path: the flags as F693h leaves them. False if there is none.</summary>
    private bool IntCompare(BinaryExpression relation)
    {
        if (_plain > 0 || relation.Left.Type != ValueType.Number || !IntCandidate(relation.Left) || !IntCandidate(relation.Right)
            || TryConstant(relation.Left, out long _) && TryConstant(relation.Right, out long _))
        {
            return false;
        }

        IntRegion(Math.Max(Depth(relation.Left), 1 + Depth(relation.Right)), bail =>
        {
            IntCode(relation.Left, bail);
            if (TryConstant(relation.Right, out long right))
            {
                _code.LdDe((int)right & 0xffff);
            }
            else
            {
                _code.A("PUSH HL");
                IntCode(relation.Right, bail);
                _code.A("EX DE,HL", "POP HL");
            }

            _code.Call(Routine("rt_icmp"));
        }, () => Compare(relation));
        return true;
    }

    // ----------------------------------------------------------------------------------------------------------------
    // Static FOR loops
    // ----------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Finds the loops whose frame is always on the top of the BASIC stack at their NEXT: the FOR's variable is a simple
    /// variable; no statement between FOR and NEXT jumps (GOTO, GOSUB, ON, RETURN, IF … THEN n, RUN); no jump anywhere
    /// lands on a line after the FOR's line up to the NEXT's; no IF, ELSE or ON comes before the FOR or the NEXT on their
    /// lines (they could skip them); and the NEXT closes this loop and no other. Such a NEXT needs no frame search, and
    /// the loop counts in 16 bits while its variable, step and limit are small integers.
    /// </summary>
    private void FindStaticLoops(IReadOnlyList<BasicLine> lines)
    {
        var targets = new HashSet<int>();
        var flat = new List<(int Line, Statement Statement, bool Skippable)>();
        foreach (BasicLine line in lines)
        {
            bool skippable = false;
            foreach (Statement statement in line.Statements)
            {
                flat.Add((line.Number, statement, skippable));
                skippable |= statement is IfStatement or ElseStatement or OnStatement;
                targets.UnionWith(JumpTargets(statement));
            }
        }

        var open = new List<(int Position, string Name)>();
        for (int position = 0; position < flat.Count; position++)
        {
            (int lineNumber, Statement statement, bool skippable) = flat[position];
            if (statement is ForStatement loop)
            {
                open.Add((position, loop.Variable is VariableReference v ? v.Name : ""));
                continue;
            }

            if (statement is not NextStatement next || open.Count == 0)
            {
                continue;
            }

            int match = next.Variable switch
            {
                null => open.Count - 1,
                VariableReference v => open.FindLastIndex(o => o.Name == v.Name),
                _ => -1,
            };

            if (match < 0)
            {
                continue;
            }

            (int start, string name) = open[match];
            int forLine = flat[start].Line;
            bool ok = name.Length > 0 && match == open.Count - 1 && !skippable && !flat[start].Skippable
                && !targets.Any(t => t > forLine && t <= lineNumber);
            for (int i = start + 1; ok && i < position; i++)
            {
                Statement inner = flat[i].Statement;
                ok = !JumpTargets(inner).Any() && inner is not (ReturnStatement or GotoStatement or GosubStatement or OnStatement or RunStatement)
                    && !(inner is ForStatement or NextStatement && flat[i].Skippable)
                    && !(inner is ForStatement { Variable: VariableReference same } && same.Name == name);
            }

            if (ok)
            {
                _staticLoops[flat[start].Statement] = _loopVariables.Count;
                _staticLoops[next] = _loopVariables.Count;
                _loopVariables.Add((VariableReference)((ForStatement)flat[start].Statement).Variable);
            }

            open.RemoveRange(match, open.Count - match);
        }
    }

    private static IEnumerable<int> JumpTargets(Statement statement) => statement switch
    {
        GotoStatement go => [go.Line],
        GosubStatement gosub => [gosub.Line],
        OnStatement on => on.Lines,
        IfStatement { ThenLine: { } line } => [line],
        RunStatement { Line: { } line } => [line],
        _ => [],
    };

    private static string LoopSlot(int loop) => $"rt_loop_{loop}";

    /// <summary>The slots of the static loops: a flag (step and limit are small integers), the step and the limit.</summary>
    private void LoopSlots()
    {
        for (int loop = 0; loop < StaticLoops; loop++)
        {
            _code.Label(LoopSlot(loop));
            _code.Db(new byte[5]);
        }
    }

    // ----------------------------------------------------------------------------------------------------------------
    // Runtime routines
    // ----------------------------------------------------------------------------------------------------------------

    private static readonly (string Name, string[] Uses)[] IntegerLibrary =
    [
        ("rt_ivar", ["rt_bcd"]),
        ("rt_bcd", []),
        ("rt_iput", []),
        ("rt_icmp", []),
        ("rt_imul", ["rt_multiply", "rt_ineg"]),
        ("rt_idiv", ["rt_ineg"]),
        ("rt_ineg", []),
        ("rt_iroom", []),
        ("rt_for_int", ["rt_ivar"]),
        ("rt_next_int", ["rt_next", "rt_ivar", "rt_iput", "rt_icmp", "rt_iroom"]),
    ];

    private void WriteInteger(string name)
    {
        switch (name)
        {
            case "rt_ivar":
                // A variable has 6 bytes: 5 mantissa bytes, lowest digit pair first, then the exponent (40h + the power of
                // ten of the first digit; bit 7 the sign). A small integer has at most 5 digits and zeros after them.
                _code.Comment("HL: the variable at HL as an integer from -32767 to 32767; CY if it is not one");
                _code.Label("rt_ivar");
                _code.A("LD A,(HL)", "INC HL", "OR (HL)", "INC HL", "JP NZ,rt_int_no",
                    "LD E,(HL)", "INC HL", "LD D,(HL)", "INC HL", "LD B,(HL)", "INC HL", "LD C,(HL)", "JR rt_int_core");
                _code.Comment("HL: the stack entry at HL (09h, 6 mantissa bytes, guard, exponent) as an integer; CY if not one");
                _code.Label("rt_istack");
                _code.A("INC HL", "LD A,(HL)", "INC HL", "OR (HL)", "INC HL", "OR (HL)", "INC HL", "JP NZ,rt_int_no",
                    "LD E,(HL)", "INC HL", "LD D,(HL)", "INC HL", "LD B,(HL)", "INC HL", "LD A,(HL)", "OR A", "JP NZ,rt_int_no",
                    "INC HL", "LD C,(HL)");
                _code.Comment("E, D, B: the mantissa's 3 upper bytes (B the first digits), C the exponent");
                _code.Label("rt_int_core");
                _code.A("LD A,C", "AND 7Fh", "JR NZ,rt_int_1", "LD A,B", "OR D", "OR E", "JP NZ,rt_int_no", "LD H,A", "LD L,A", "RET",
                    "rt_int_1:", "SUB 40h", "JP C,rt_int_no", "CP 5", "JP NC,rt_int_no",
                    "OR A", "JR Z,rt_int_e0", "DEC A", "JR Z,rt_int_e1", "DEC A", "JR Z,rt_int_e2", "DEC A", "JR Z,rt_int_e3",
                    "LD A,E", "AND 0Fh", "JP NZ,rt_int_no", "CALL rt_int_hundreds", "CALL rt_int_times10", "JP C,rt_int_no",
                    "LD A,E", "RRCA", "RRCA", "RRCA", "RRCA", "AND 0Fh", "LD E,A", "LD D,0", "ADD HL,DE", "JP C,rt_int_no", "JR rt_int_sign",
                    "rt_int_e3:", "LD A,E", "OR A", "JP NZ,rt_int_no", "CALL rt_int_hundreds", "JR rt_int_sign",
                    "rt_int_e2:", "LD A,E", "OR A", "JP NZ,rt_int_no", "LD A,D", "AND 0Fh", "JP NZ,rt_int_no",
                    "LD A,B", "CALL rt_bcd", "LD L,A", "LD H,0", "CALL rt_int_times10",
                    "LD A,D", "RRCA", "RRCA", "RRCA", "RRCA", "AND 0Fh", "LD E,A", "LD D,0", "ADD HL,DE", "JR rt_int_sign",
                    "rt_int_e1:", "LD A,E", "OR D", "JP NZ,rt_int_no", "LD A,B", "CALL rt_bcd", "LD L,A", "LD H,0", "JR rt_int_sign",
                    "rt_int_e0:", "LD A,E", "OR D", "JP NZ,rt_int_no", "LD A,B", "AND 0Fh", "JP NZ,rt_int_no",
                    "LD A,B", "RRCA", "RRCA", "RRCA", "RRCA", "AND 0Fh", "LD L,A", "LD H,0",
                    "rt_int_sign:", "BIT 7,H", "JP NZ,rt_int_no", "BIT 7,C", "RET Z",
                    "XOR A", "SUB L", "LD L,A", "SBC A,A", "SUB H", "LD H,A", "OR A", "RET",
                    "rt_int_no:", "SCF", "RET",
                    "rt_int_hundreds:", "LD A,B", "CALL rt_bcd", "LD L,A", "LD H,0", "CALL rt_int_times10", "CALL rt_int_times10",
                    "LD A,D", "CALL rt_bcd", "ADD A,L", "LD L,A", "RET NC", "INC H", "RET",
                    "rt_int_times10:", "PUSH DE", "ADD HL,HL", "JR C,rt_int_times10_1", "LD D,H", "LD E,L", "ADD HL,HL", "JR C,rt_int_times10_1",
                    "ADD HL,HL", "JR C,rt_int_times10_1", "ADD HL,DE", "rt_int_times10_1:", "POP DE", "RET");
                break;
            case "rt_bcd":
                _code.Comment("A: the BCD byte in A as a binary number (0..99); keeps BC");
                _code.Label(name);
                _code.A("PUSH BC", "LD B,A", "AND 0F0h", "RRCA", "LD C,A", "RRCA", "RRCA", "ADD A,C", "LD C,A", "LD A,B", "AND 0Fh", "ADD A,C",
                    "POP BC", "RET");
                break;
            case "rt_iput":
                // the digits from the first that is not 0, one a byte, then zeros; packed in pairs into the variable
                _code.Comment("stores HL, an integer, in the variable at DE as BASIC keeps a number");
                _code.Label(name);
                _code.A("LD A,H", "OR L", "JR NZ,rt_iput_1", "LD B,6", "rt_iput_0:", "LD (DE),A", "INC DE", "DJNZ rt_iput_0", "RET",
                    "rt_iput_1:", "PUSH DE", "LD DE,rt_iput_digits", "BIT 7,H", "LD A,44h", "JR Z,rt_iput_2",
                    "XOR A", "SUB L", "LD L,A", "SBC A,A", "SUB H", "LD H,A", "LD A,0C4h",
                    "rt_iput_2:", "LD BC,-10000", "PUSH HL", "ADD HL,BC", "POP HL", "JR C,rt_iput_d5",
                    "DEC A", "LD BC,-1000", "PUSH HL", "ADD HL,BC", "POP HL", "JR C,rt_iput_d4",
                    "DEC A", "LD BC,-100", "PUSH HL", "ADD HL,BC", "POP HL", "JR C,rt_iput_d3",
                    "DEC A", "LD (rt_iput_exponent),A", "LD A,L", "CP 10", "JR NC,rt_iput_tens", "LD HL,rt_iput_exponent", "DEC (HL)", "JR rt_iput_units",
                    "rt_iput_d5:", "LD (rt_iput_exponent),A", "CALL rt_iput_digit", "LD BC,-1000", "JR rt_iput_d4x",
                    "rt_iput_d4:", "LD (rt_iput_exponent),A",
                    "rt_iput_d4x:", "CALL rt_iput_digit", "LD BC,-100", "JR rt_iput_d3x",
                    "rt_iput_d3:", "LD (rt_iput_exponent),A",
                    "rt_iput_d3x:", "CALL rt_iput_digit", "LD A,L",
                    "rt_iput_tens:", "LD C,-1", "rt_iput_tens_1:", "INC C", "SUB 10", "JR NC,rt_iput_tens_1", "ADD A,10",
                    "EX DE,HL", "LD (HL),C", "INC HL", "EX DE,HL",
                    "rt_iput_units:", "EX DE,HL", "LD (HL),A", "XOR A", "INC HL", "LD (HL),A", "INC HL", "LD (HL),A", "INC HL", "LD (HL),A",
                    "INC HL", "LD (HL),A", "INC HL", "LD (HL),A",
                    "POP DE", "LD (DE),A", "INC DE", "LD (DE),A", "INC DE",
                    "LD HL,rt_iput_digits+4", "CALL rt_iput_pair", "LD HL,rt_iput_digits+2", "CALL rt_iput_pair",
                    "LD HL,rt_iput_digits", "CALL rt_iput_pair", "LD A,(rt_iput_exponent)", "LD (DE),A", "RET",
                    "rt_iput_pair:", "LD A,(HL)", "RLCA", "RLCA", "RLCA", "RLCA", "INC HL", "OR (HL)", "LD (DE),A", "INC DE", "RET",
                    "rt_iput_digit:", "XOR A", "rt_iput_digit_1:", "INC A", "ADD HL,BC", "JR C,rt_iput_digit_1", "SBC HL,BC",
                    "DEC A", "LD (DE),A", "INC DE", "RET");
                _code.Label("rt_iput_exponent");
                _code.Db([0]);
                _code.Label("rt_iput_digits");
                _code.Db(new byte[10]);
                break;
            case "rt_icmp":
                _code.Comment("compares HL with DE, both integers, as F693h compares: Z equal, CY if HL is smaller");
                _code.Label(name);
                _code.A("LD A,H", "XOR D", "JP M,rt_icmp_1", "OR A", "SBC HL,DE", "RET",
                    "rt_icmp_1:", "LD A,H", "OR 1", "RLA", "RET");
                break;
            case "rt_imul":
                _code.Comment("HL = HL * DE, integers; CY if the product is not from -32767 to 32767");
                _code.Label(name);
                _code.A("LD A,H", "XOR D", "PUSH AF", "BIT 7,H", "CALL NZ,rt_ineg", "EX DE,HL", "BIT 7,H", "CALL NZ,rt_ineg", "EX DE,HL",
                    "CALL rt_multiply", "JR C,rt_imul_1", "BIT 7,H", "JR NZ,rt_imul_1",
                    "POP AF", "CALL M,rt_ineg", "OR A", "RET",
                    "rt_imul_1:", "POP AF", "SCF", "RET");
                break;
            case "rt_idiv":
                _code.Comment("HL = HL / DE, integers, when it leaves no remainder; CY if it does, or DE is 0");
                _code.Label(name);
                _code.A("LD A,D", "OR E", "SCF", "RET Z", "LD A,H", "XOR D", "PUSH AF",
                    "BIT 7,H", "CALL NZ,rt_ineg", "EX DE,HL", "BIT 7,H", "CALL NZ,rt_ineg", "EX DE,HL",
                    "LD B,H", "LD C,L", "LD HL,0", "LD A,16",
                    "rt_idiv_1:", "SLA C", "RL B", "ADC HL,HL", "SBC HL,DE", "JR NC,rt_idiv_2", "ADD HL,DE", "JR rt_idiv_3",
                    "rt_idiv_2:", "INC C",
                    "rt_idiv_3:", "DEC A", "JR NZ,rt_idiv_1",
                    "LD A,H", "OR L", "JR NZ,rt_idiv_4", "LD H,B", "LD L,C", "BIT 7,H", "JR NZ,rt_idiv_4",
                    "POP AF", "CALL M,rt_ineg", "OR A", "RET",
                    "rt_idiv_4:", "POP AF", "SCF", "RET");
                break;
            case "rt_ineg":
                _code.Label(name);
                _code.A("XOR A", "SUB L", "LD L,A", "SBC A,A", "SUB H", "LD H,A", "RET");
                break;
            case "rt_iroom":
                _code.Comment("CY unless the BASIC stack has DE bytes free above TOP: the ROM's path would say No memory");
                _code.Label(name);
                _code.A($"LD HL,({N(Rom12.Top)})", "ADD HL,DE", "RET C", "EX DE,HL", "PUSH IY", "POP HL", "OR A", "SBC HL,DE", "RET");
                break;
            case "rt_for_int":
                _code.Comment("static FOR: the step and the limit of the new frame into the loop's slot at HL, if they are small integers");
                _code.Label(name);
                _code.A("PUSH HL", "PUSH IY", "POP HL", "LD DE,5", "ADD HL,DE", "CALL rt_istack", "JR C,rt_for_int_1",
                    "PUSH HL", "PUSH IY", "POP HL", "LD DE,14", "ADD HL,DE", "CALL rt_istack", "POP DE", "JR C,rt_for_int_1",
                    "EX (SP),HL", "LD (HL),1", "INC HL", "LD (HL),E", "INC HL", "LD (HL),D", "INC HL", "POP DE", "LD (HL),E", "INC HL", "LD (HL),D", "RET",
                    "rt_for_int_1:", "POP HL", "LD (HL),0", "RET");
                break;
            case "rt_next_int":
                // the frame is on the top of the BASIC stack; the ROM's path is rt_next without the search
                _code.Comment("static NEXT: HL the loop's slot, DE the variable; counts in 16 bits while that is exact");
                _code.Label(name);
                _code.A("LD A,(HL)", "OR A", "JP Z,rt_next_found", "PUSH HL", "PUSH DE", $"LD DE,{RoomFor(3)}", "CALL rt_iroom", "POP DE", "POP HL",
                    "JP C,rt_next_found",
                    "INC HL", "LD C,(HL)", "INC HL", "LD B,(HL)", "INC HL", "PUSH HL", "PUSH BC", "PUSH DE", "EX DE,HL", "CALL rt_ivar",
                    "POP DE", "POP BC", "JR C,rt_next_int_1", "OR A", "ADC HL,BC", "JP PE,rt_next_int_1",
                    "PUSH BC", "PUSH HL", "CALL rt_iput", "POP HL", "POP BC",
                    "POP DE", "EX DE,HL", "LD A,(HL)", "INC HL", "LD H,(HL)", "LD L,A", "EX DE,HL",
                    "CALL rt_icmp", "JR Z,rt_next_int_3", "BIT 7,B", "JR NZ,rt_next_int_2", "JR C,rt_next_int_3", "JR rt_next_int_4",
                    "rt_next_int_2:", "JR NC,rt_next_int_3",
                    "rt_next_int_4:", $"LD BC,{ForFrame}", "ADD IY,BC", "RET",
                    "rt_next_int_3:", "LD L,(IY+3)", "LD H,(IY+4)", "POP BC", "JP (HL)",
                    "rt_next_int_1:", "POP HL", "JP rt_next_found");
                break;
        }
    }
}
