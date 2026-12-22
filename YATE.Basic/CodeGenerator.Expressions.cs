namespace YATE.Basic;

/// <summary>Expressions: each leaves one number or one string on the BASIC stack.</summary>
internal sealed partial class CodeGenerator
{
    /// <summary>The DEF function whose body is being compiled, to find calls that would never end.</summary>
    private DefFunction? _function;

    private void Value(Expression expression)
    {
        if (expression.Type == ValueType.String)
        {
            StringValue(expression);
        }
        else
        {
            Number(expression);
        }
    }

    private void Number(Expression expression)
    {
        if (IntNumber(expression))
        {
            return;
        }

        switch (expression)
        {
            case NumberLiteral literal:
                _code.LdHl(Constant(literal.Value), literal.Value.ToString());
                _code.Call(Rom12.PushConstant, Rom12.NameOf(Rom12.PushConstant));
                break;
            case Target { Type: ValueType.Number } target:
                if (target is VariableReference variable)
                {
                    _code.LdHl(Variable(variable).DataLabel);
                }
                else
                {
                    Address(target);
                }

                _code.Call(Rom12.PushVariable, Rom12.NameOf(Rom12.PushVariable));
                break;
            case UnaryExpression { Operator: Tok.Minus } negate:
                Number(negate.Operand);
                _code.Rst18(Rom12.OpNegate);
                break;
            case UnaryExpression { Operator: Tok.Not } not:
                Number(not.Operand);
                _code.Call(Routine("rt_not"));
                break;
            case BinaryExpression { IsRelation: true } relation:
                Compare(relation);
                Truth(relation.Operator);
                break;
            case BinaryExpression { Type: ValueType.Number } binary:
                Number(binary.Left);
                Number(binary.Right);
                switch (binary.Operator)
                {
                    case Tok.Plus:
                        _code.Rst18(Rom12.OpAdd);
                        break;
                    case Tok.Minus:
                        _code.Rst18(Rom12.OpSubtract);
                        break;
                    case Tok.Multiply:
                        _code.Rst18(Rom12.OpMultiply);
                        break;
                    case Tok.Divide:
                        _code.Rst18(Rom12.OpDivide);
                        break;
                    case Tok.Power:
                        _code.Call(Rom12.RaisePower, Rom12.NameOf(Rom12.RaisePower));
                        break;
                    case Tok.And:
                        _code.Call(Routine("rt_and"));
                        break;
                    case Tok.Or:
                        _code.Call(Routine("rt_or"));
                        break;
                    case Tok.Xor:
                        _code.Call(Routine("rt_xor"));
                        break;
                    default:
                        throw new BasicCompileException($"{Tok.Name(binary.Operator)} is not compiled yet.", binary.Offset);
                }

                break;
            case FunctionCall { Type: ValueType.Number } call:
                Function(call);
                break;
            case VarPtr pointer:
                _code.LdHl(Variable(pointer.Variable).DataLabel);
                _code.Call(Rom12.PushHl, "VARPTR");
                break;
            case FnCall { Type: ValueType.Number } call:
                Fn(call);
                break;
            default:
                throw new BasicCompileException("A number is needed here, not a string: Type mismatch.", expression.Offset);
        }
    }

    private void StringValue(Expression expression)
    {
        switch (expression)
        {
            case StringLiteral literal:
                _code.A($"LD HL,{String(literal.Bytes)}-1");
                _code.Call(Rom12.PushString, Rom12.NameOf(Rom12.PushString));
                break;
            case Target { Type: ValueType.String } target:
                if (target is VariableReference variable)
                {
                    _code.LdHl(Variable(variable).DataLabel);
                }
                else
                {
                    Address(target);
                }

                _code.Call(Rom12.PushString, Rom12.NameOf(Rom12.PushString));
                break;
            case BinaryExpression { Operator: Tok.Ampersand } concatenation:
                StringValue(concatenation.Left);
                StringValue(concatenation.Right);
                _code.Call(Routine("rt_concat"));
                break;
            case Slice slice:
                StringValue(slice.Text);
                SliceBounds(slice);
                _code.Call(Routine("rt_slice"));
                break;
            case FunctionCall { Type: ValueType.String } call:
                Function(call);
                break;
            case FnCall { Type: ValueType.String } call:
                Fn(call);
                break;
            default:
                throw new BasicCompileException("A string is needed here, not a number: Type mismatch.", expression.Offset);
        }
    }

    /// <summary>HL: where the target's value is (a string's maximum-length byte).</summary>
    private void Address(Target target)
    {
        switch (target)
        {
            case VariableReference variable:
                _code.LdHl(Variable(variable).DataLabel);
                break;
            case ParameterReference parameter:
                _code.LdHl(ParameterLabel(parameter.Function));
                break;
            case ArrayElement element:
                ArrayInfo array = _arrays[element.Name];
                if (array.Dimensions > 0 && array.Dimensions != element.Subscripts.Count)
                {
                    throw new BasicCompileException(
                        $"{element.Name} has {array.Dimensions} dimension{(array.Dimensions == 1 ? "" : "s")}, not {element.Subscripts.Count}: Not understood.",
                        element.Offset);
                }

                foreach (Expression subscript in element.Subscripts)
                {
                    NumberToHl(subscript);
                    _code.A("PUSH HL");
                }

                _code.LdHl(array.SlotLabel);
                _code.LdA(element.Subscripts.Count);
                _code.Call(Routine("rt_element"));
                break;
        }
    }

    /// <summary>HL: the first character of a slice, DE: the last, as written (the runtime routines clamp them).</summary>
    private void SliceBounds(Slice slice)
    {
        Index(slice.From, 1);
        if (slice.Single)
        {
            _code.A("LD D,H", "LD E,L");
            return;
        }

        _code.A("PUSH HL");
        Index(slice.To, 255);
        _code.A("EX DE,HL", "POP HL");

        void Index(Expression? index, int missing)
        {
            if (index is null)
            {
                _code.LdHl(missing);
            }
            else
            {
                NumberToHl(index);
            }
        }
    }

    private void Compare(BinaryExpression relation)
    {
        if (IntCompare(relation))
        {
            return;
        }

        Value(relation.Left);
        Value(relation.Right);
        if (relation.Left.Type == ValueType.String)
        {
            _code.Call(Rom12.CompareStrings, Rom12.NameOf(Rom12.CompareStrings));
        }
        else
        {
            _code.Call(Rom12.Compare, Rom12.NameOf(Rom12.Compare));
        }
    }

    /// <summary>Jumps to <paramref name="whenFalse"/> unless the condition holds.</summary>
    private void Branch(Expression condition, string whenFalse)
    {
        if (condition is BinaryExpression { IsRelation: true } relation)
        {
            Compare(relation);
            switch (relation.Operator)
            {
                case Tok.Equal:
                    _code.Jp(Condition.NZ, whenFalse);
                    break;
                case Tok.NotEqual:
                    _code.Jp(Condition.Z, whenFalse);
                    break;
                case Tok.Less:
                    _code.Jp(Condition.NC, whenFalse);
                    break;
                case Tok.GreaterEqual:
                    _code.Jp(Condition.C, whenFalse);
                    break;
                case Tok.Greater:
                    _code.Jp(Condition.C, whenFalse);
                    _code.Jp(Condition.Z, whenFalse);
                    break;
                default: // <=
                    string holds = NewLabel("true");
                    _code.Jr(Condition.C, holds);
                    _code.Jp(Condition.NZ, whenFalse);
                    _code.Label(holds);
                    break;
            }

            return;
        }

        // any other number: true unless 0
        Number(condition);
        _code.Op("LD A,(IY+6)", 0xfd, 0x7e, 0x06);
        _code.Call(Rom12.DropNumber, Rom12.NameOf(Rom12.DropNumber));
        _code.Op("OR A", 0xb7);
        _code.Jp(Condition.Z, whenFalse);
    }

    /// <summary>After a compare: pushes -1 if the relation holds, else 0.</summary>
    private void Truth(byte relation)
    {
        string push = NewLabel("truth");
        _code.LdHl(0);
        switch (relation)
        {
            case Tok.Equal:
                _code.Jr(Condition.NZ, push);
                break;
            case Tok.NotEqual:
                _code.Jr(Condition.Z, push);
                break;
            case Tok.Less:
                _code.Jr(Condition.NC, push);
                break;
            case Tok.GreaterEqual:
                _code.Jr(Condition.C, push);
                break;
            case Tok.Greater:
                _code.Jr(Condition.C, push);
                _code.Jr(Condition.Z, push);
                break;
            default: // <=
                string holds = NewLabel("true");
                _code.Jr(Condition.C, holds);
                _code.Jr(Condition.NZ, push);
                _code.Label(holds);
                break;
        }

        _code.Op("DEC HL", 0x2b);
        _code.Label(push);
        _code.Call(Rom12.PushHl, Rom12.NameOf(Rom12.PushHl));
    }

    private void Function(FunctionCall call)
    {
        BuiltInFunction function = call.Function;
        if (function.Kind == FunctionKind.Rom)
        {
            foreach (Expression argument in call.Arguments)
            {
                Value(argument);
            }

            _code.Call(function.Entry, function.Name);
            return;
        }

        switch (function.Name)
        {
            case "RND" when call.Arguments.Count == 0:
                _code.Call(Rom12.RndNoArgument, "RND");
                break;
            case "RND":
                Number(call.Arguments[0]);
                _code.Call(Rom12.RndOfN, "RND(n)");
                break;
            case "USR":
                Number(call.Arguments[0]);
                _code.Call(Rom12.PopAddress, Rom12.NameOf(Rom12.PopAddress));
                _code.Call(Routine("rt_usr"));
                break;
            case "STRING$":
                Number(call.Arguments[0]);
                _code.Call(Rom12.PopByte, Rom12.NameOf(Rom12.PopByte));
                _code.A("PUSH AF");
                if (call.Arguments[1].Type == ValueType.String)
                {
                    string made = NewLabel("string_of");
                    string character = NewLabel("character");
                    StringValue(call.Arguments[1]);
                    _code.Call(Routine("rt_first_character"));
                    _code.A("POP BC");
                    _code.Jr(Condition.NZ, character);
                    _code.Call(Routine("rt_push_empty"));
                    _code.Jr(made);
                    _code.Label(character);
                    _code.A("LD C,B");
                    _code.Call(Routine("rt_string_of"));
                    _code.Label(made);
                }
                else
                {
                    Number(call.Arguments[1]);
                    _code.Call(Rom12.PopByte, Rom12.NameOf(Rom12.PopByte));
                    _code.A("POP BC", "LD C,B");
                    _code.Call(Routine("rt_string_of"));
                }

                break;
            default:
                throw new BasicCompileException($"{function.Name} is not compiled yet.", call.Offset);
        }
    }

    /// <summary>A call of a DEF function: the argument goes into the parameter, then the body runs as a subroutine.</summary>
    private void Fn(FnCall call)
    {
        DefFunction function = call.Function;
        if (_function is { } caller && Reaches(function, caller))
        {
            // the interpreter calls itself until the BASIC stack is full
            _code.Comment($"FN{function.Name} calls itself without end: No memory");
            _code.Jp(Error(Rom12.NoMemory));
            return;
        }

        if (function.Body is null)
        {
            throw new BasicCompileException($"FN{function.Name} has no DEF that the compiler could read.", call.Offset);
        }

        if (call.Argument is { } argument)
        {
            Value(argument);
        }

        _code.Call($"rt_fn_{function.Index}");
    }

    /// <summary>
    /// The bodies of the DEF functions, each a subroutine that takes the argument from the BASIC stack and leaves its value
    /// there. As in the interpreter, the DEF's line is the current line meanwhile, so an error there names it.
    /// </summary>
    private void Functions()
    {
        foreach (DefFunction function in _functions.Where(f => f.Body is not null))
        {
            _code.Comment($"DEF FN{function.Name}");
            _code.Label($"rt_fn_{function.Index}");
            if (_options.TrackLines)
            {
                _code.LdHlFrom(Rom12.CurrentLine);
                _code.A("PUSH HL");
                _code.LdHl($"rt_text_{function.Line}");
                _code.StoreHl(Rom12.CurrentLine, "the DEF's line");
            }

            if (function.Parameter is { } parameter)
            {
                _code.LdHl(ParameterLabel(function));
                if (parameter.Type == ValueType.String)
                {
                    _code.Call(Rom12.StoreString, Rom12.NameOf(Rom12.StoreString));
                }
                else
                {
                    _code.Rst18(Rom12.OpStore);
                }
            }

            _function = function;
            Value(function.Body!);
            _function = null;
            if (_options.TrackLines)
            {
                _code.A("POP HL");
                _code.StoreHl(Rom12.CurrentLine);
            }

            _code.Ret();
        }
    }

    /// <summary>True if <paramref name="from"/> is <paramref name="target"/> or calls it, at any depth.</summary>
    private bool Reaches(DefFunction from, DefFunction target)
    {
        var seen = new HashSet<DefFunction>();
        var work = new Stack<DefFunction>([from]);
        while (work.TryPop(out DefFunction? function))
        {
            if (function == target)
            {
                return true;
            }

            if (seen.Add(function) && function.Body is not null)
            {
                foreach (FnCall call in Calls(function.Body))
                {
                    work.Push(call.Function);
                }
            }
        }

        return false;
    }

    private static IEnumerable<FnCall> Calls(Expression? expression)
    {
        switch (expression)
        {
            case FnCall call:
                yield return call;
                foreach (FnCall inner in Calls(call.Argument))
                {
                    yield return inner;
                }

                break;
            case ArrayElement element:
                foreach (FnCall inner in element.Subscripts.SelectMany(Calls))
                {
                    yield return inner;
                }

                break;
            case Slice slice:
                foreach (FnCall inner in Calls(slice.Text).Concat(Calls(slice.From)).Concat(Calls(slice.To)))
                {
                    yield return inner;
                }

                break;
            case UnaryExpression unary:
                foreach (FnCall inner in Calls(unary.Operand))
                {
                    yield return inner;
                }

                break;
            case BinaryExpression binary:
                foreach (FnCall inner in Calls(binary.Left).Concat(Calls(binary.Right)))
                {
                    yield return inner;
                }

                break;
            case FunctionCall function:
                foreach (FnCall inner in function.Arguments.SelectMany(Calls))
                {
                    yield return inner;
                }

                break;
        }
    }
}
