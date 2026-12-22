namespace YATE.Basic;

/// <summary>What the parser must know about the whole program: the names of arrays (from DIM) and of DEF functions.</summary>
internal sealed class ProgramNames
{
    public HashSet<string> Arrays { get; } = new(StringComparer.Ordinal);

    public Dictionary<string, DefFunction> Functions { get; } = new(StringComparer.Ordinal);

    /// <summary>Looks through the lines for DIM and DEF, before the lines are parsed.</summary>
    public static ProgramNames Find(IEnumerable<byte[]> lines)
    {
        var names = new ProgramNames();
        foreach (byte[] text in lines)
        {
            var lexer = new BasicLexer(text);
            bool statementStart = true;
            try
            {
                while (true)
                {
                    BasicToken token = lexer.Next();
                    if (token.Kind == TokenKind.End || token.Is(Tok.Rem) || token.Is(Tok.Comment))
                    {
                        break;
                    }

                    bool start = statementStart;
                    statementStart = token.Is(Tok.Colon) || token.Is(Tok.Then) || token.Is(Tok.Else);
                    if (!start)
                    {
                        continue;
                    }

                    if (token.Is(Tok.Data))
                    {
                        lexer.RawStatement();
                    }
                    else if (token.Is(Tok.Dim))
                    {
                        FindArrays(lexer, names);
                    }
                    else if (token.Is(Tok.Def) && lexer.Peek() is { Kind: TokenKind.Name } name)
                    {
                        lexer.Next();
                        VariableReference? parameter = null;
                        if (lexer.Peek().Is(Tok.OpenParen))
                        {
                            lexer.Next();
                            if (lexer.Peek() is { Kind: TokenKind.Name } p)
                            {
                                parameter = BasicParser.Variable(p);
                            }
                        }

                        VariableReference function = BasicParser.Variable(name);
                        names.Functions.TryAdd(function.Name, new DefFunction(function.Name, function.Bytes, parameter) { Index = names.Functions.Count });
                    }
                }
            }
            catch (BasicCompileException)
            {
                // the parser reports it
            }
        }

        return names;
    }

    private static void FindArrays(BasicLexer lexer, ProgramNames names)
    {
        int depth = 0;
        BasicToken previous = default;
        while (true)
        {
            BasicToken token = lexer.Peek();
            if (token.Kind == TokenKind.End || token.Is(Tok.Colon) || token.Is(Tok.Comment) || token.Is(Tok.Else))
            {
                return;
            }

            lexer.Next();
            if (token.Is(Tok.OpenParen))
            {
                if (depth == 0 && previous.Kind == TokenKind.Name)
                {
                    names.Arrays.Add(BasicParser.Variable(previous).Name);
                }

                depth++;
            }
            else if (token.Is(Tok.CloseParen))
            {
                depth--;
            }

            previous = token;
        }
    }
}

/// <summary>Parses the statements of one tokenised BASIC line, with the operator priorities of the ROM.</summary>
internal sealed class BasicParser
{
    private static readonly HashSet<byte> NotInCompiledPrograms =
    [
        0xea, // LIST
        0xe9, // LLIST
        0xf6, // DELETE
        0xe6, // NEW
        0xf8, // CONTINUE
        0xd3, // TRACE
        0xe4, // OK
        0xe8, // LOAD
        0xd7, // SAVE
        0xd2, // VERIFY
        0xe7, // LOMEM
    ];

    private readonly BasicLexer _lexer;
    private readonly ProgramNames _names;
    private readonly HashSet<Expression> _parenthesized = new(ReferenceEqualityComparer.Instance);
    private readonly int _line;
    private DefFunction? _function;

    private BasicParser(byte[] text, ProgramNames names, int line)
    {
        _lexer = new BasicLexer(text);
        _names = names;
        _line = line;
    }

    /// <summary>The statements of a line. <paramref name="text"/> is the line's text after the line number, with FFh.</summary>
    /// <exception cref="BasicCompileException">The line has an error or something not compiled yet.</exception>
    public static IReadOnlyList<Statement> ParseLine(byte[] text, ProgramNames names, int line) => new BasicParser(text, names, line).Statements();

    private List<Statement> Statements()
    {
        var statements = new List<Statement>();
        bool seenIf = false;
        while (true)
        {
            BasicToken token = _lexer.Peek();
            if (token.Kind == TokenKind.End)
            {
                return statements;
            }

            if (token.Is(Tok.Colon))
            {
                _lexer.Next();
                continue;
            }

            if (token.Is(Tok.Rem) || token.Is(Tok.Comment))
            {
                _lexer.SkipToEnd();
                return statements;
            }

            if (token.Is(Tok.Else))
            {
                _lexer.Next();
                if (!seenIf)
                {
                    // the ROM accepts ELSE only on a line where IF or ON ran
                    throw new BasicCompileException("ELSE without IF or ON before it on the line: Not understood.", token.Offset);
                }

                statements.Add(new ElseStatement(token.Offset));
                if (_lexer.Peek().Kind == TokenKind.Number)
                {
                    statements.Add(new GotoStatement(LineNumber(), token.Offset));
                    EndOfStatement();
                }

                continue;
            }

            Statement statement = Statement();
            if (statement is CompoundStatement compound)
            {
                statements.AddRange(compound.Statements);
            }
            else
            {
                statements.Add(statement);
            }

            if (statement is IfStatement or OnStatement)
            {
                seenIf = true;
            }

            if (statement is IfStatement { ThenLine: null })
            {
                continue; // the statements after THEN follow
            }

            EndOfStatement();
        }
    }

    private void EndOfStatement()
    {
        BasicToken after = _lexer.Peek();
        if (after.Kind != TokenKind.End && !after.Is(Tok.Colon) && !after.Is(Tok.Comment))
        {
            throw new BasicCompileException($"{after} is not expected here: Not understood.", after.Offset);
        }
    }

    private Statement Statement()
    {
        BasicToken token = _lexer.Next();
        switch (token.Kind)
        {
            case TokenKind.Name:
                return Let(token, token.Offset);
            case TokenKind.Keyword:
                break;
            default:
                throw new BasicCompileException($"A statement cannot start with {token}: Not understood.", token.Offset);
        }

        int offset = token.Offset;
        switch (token.Code)
        {
            case Tok.Let:
                return Let(_lexer.Next(), offset);
            case Tok.Print:
                return Print(offset, printer: false);
            case Tok.Lprint:
                return Print(offset, printer: true);
            case Tok.Cls:
                return new ClsStatement(offset);
            case Tok.Graphics:
                return new GraphicsStatement(NumberExpression(), offset);
            case Tok.Plot:
                return Plot(offset);
            case Tok.Set:
                return Set(offset);
            case Tok.Sound:
                return Sound(offset);
            case Tok.Goto:
                return new GotoStatement(LineNumber(), offset);
            case Tok.Gosub:
                return new GosubStatement(LineNumber(), offset);
            case Tok.Return:
                return new ReturnStatement(offset);
            case Tok.On:
                return On(offset);
            case Tok.If:
                return If(offset);
            case Tok.End:
                return new EndStatement(offset);
            case Tok.Stop:
                return new StopStatement(offset);
            case Tok.For:
                return For(offset);
            case Tok.Next:
                return Next(offset);
            case Tok.Dim:
                return Dim(offset);
            case Tok.Data:
                return new DataStatement(_lexer.RawStatement(), offset);
            case Tok.Read:
                return new ReadStatement(Targets(), offset);
            case Tok.Restore:
                return new RestoreStatement(_lexer.Peek().Kind == TokenKind.Number ? LineNumber() : null, offset);
            case Tok.Input:
                return Input(offset);
            case Tok.Get:
                return Get(offset);
            case Tok.Def:
                return Def(offset);
            case Tok.Run:
                return new RunStatement(_lexer.Peek().Kind == TokenKind.Number ? LineNumber() : null, offset);
            case Tok.Randomize:
                return new RandomizeStatement(offset);
            case Tok.Poke:
            {
                Expression address = NumberExpression();
                Expect(Tok.Comma);
                return new PokeStatement(address, NumberExpression(), offset);
            }

            case Tok.Out:
            {
                Expression port = NumberExpression();
                Expect(Tok.Comma);
                return new OutStatement(port, NumberExpression(), offset);
            }

            case Tok.Ext:
                return Ext(offset);
            case Tok.Open:
                return Open(offset);
            case Tok.Close:
            {
                Expression? channel = Channel();
                bool output = Accept(Tok.Output);
                if (!output)
                {
                    Accept(Tok.Input);
                }

                return new CloseStatement(channel, output, offset);
            }
        }

        if (Tok.IsNotIn12(token.Code))
        {
            throw new BasicCompileException($"{token.Text} is not in BASIC 1.2.", offset);
        }

        if (NotInCompiledPrograms.Contains(token.Code))
        {
            throw new BasicCompileException($"{token.Text} does not work in a compiled program.", offset);
        }

        throw new BasicCompileException($"{token.Text} is not compiled yet.", offset);
    }

    private LetStatement Let(BasicToken name, int offset)
    {
        Expression target = AssignmentTarget(name);
        Expect(Tok.Equal);
        Expression value = target.Type == ValueType.String ? StringExpression() : NumberExpression();
        return new LetStatement(target, value, offset);
    }

    /// <summary>A variable, an array element or a slice of a string one.</summary>
    private Expression AssignmentTarget(BasicToken name)
    {
        if (name.Kind != TokenKind.Name)
        {
            throw new BasicCompileException($"A variable is needed, not {name}: Not understood.", name.Offset);
        }

        Expression target = TargetOf(name);
        while (target.Type == ValueType.String && _lexer.Peek().Is(Tok.OpenParen))
        {
            target = SliceOf(target);
        }

        return target;
    }

    private Target TargetOf(BasicToken name)
    {
        VariableReference variable = Variable(name);
        if (_function?.Parameter is { } parameter && parameter.Name == variable.Name)
        {
            return new ParameterReference(_function, name.Offset);
        }

        if (_names.Arrays.Contains(variable.Name))
        {
            if (!_lexer.Peek().Is(Tok.OpenParen))
            {
                throw new BasicCompileException($"{variable.Name} is an array: Bad subscript.", name.Offset);
            }

            _lexer.Next();
            var subscripts = new List<Expression> { NumberExpression() };
            while (Accept(Tok.Comma))
            {
                subscripts.Add(NumberExpression());
            }

            Expect(Tok.CloseParen);
            return new ArrayElement(variable.Name, variable.Bytes, subscripts, name.Offset);
        }

        if (variable.Type == ValueType.Number && _lexer.Peek().Is(Tok.OpenParen))
        {
            throw new BasicCompileException($"{variable.Name} is not an array; DIM it first: Not understood.", name.Offset);
        }

        return variable;
    }

    private List<Target> Targets()
    {
        var targets = new List<Target>();
        do
        {
            BasicToken name = _lexer.Next();
            if (name.Kind != TokenKind.Name)
            {
                throw new BasicCompileException($"A variable is needed, not {name}: Not understood.", name.Offset);
            }

            targets.Add(TargetOf(name));
        }
        while (Accept(Tok.Comma));

        return targets;
    }

    private bool AtEndOfStatement()
    {
        BasicToken token = _lexer.Peek();
        return token.Kind == TokenKind.End || token.Is(Tok.Colon) || token.Is(Tok.Comment);
    }

    /// <summary>
    /// PRINT and LPRINT [ROM E570h]: first any <c>AT row,column</c>, each followed by <c>,</c> or <c>:</c> (the colon
    /// belongs to the PRINT), then the items, where <c>TAB(n)</c> may also stand.
    /// </summary>
    private PrintStatement Print(int offset, bool printer)
    {
        var items = new List<PrintItem>();
        while (true)
        {
            BasicToken token = _lexer.Peek();
            if (token.Is(Tok.Hash))
            {
                _lexer.Next();
                items.Add(new PrintItem(NumberExpression(), PrintSeparator.None, PrintPlace.Channel));
            }
            else if (token.Is(Tok.Using))
            {
                _lexer.Next();
                items.Add(new PrintItem(StringExpression(), PrintSeparator.None, PrintPlace.Using));
            }
            else if (token.Is(Tok.At))
            {
                _lexer.Next();
                Expression row = NumberExpression();
                Expect(Tok.Comma);
                items.Add(new PrintItem(row, PrintSeparator.None, PrintPlace.At, NumberExpression()));
            }
            else
            {
                break;
            }

            BasicToken after = _lexer.Peek();
            if (after.Is(Tok.Comma))
            {
                _lexer.Next();
                continue;
            }

            if (after.Is(Tok.Colon))
            {
                _lexer.Next();
                break;
            }

            if (!AtEndOfStatement())
            {
                throw new BasicCompileException($"{after} is not expected after {token.Text}; a comma or a colon is: Not understood.", after.Offset);
            }

            break;
        }

        while (true)
        {
            BasicToken token = _lexer.Peek();
            if (AtEndOfStatement())
            {
                return new PrintStatement(items, offset, printer);
            }

            if (token.Is(Tok.Semicolon) || token.Is(Tok.Comma))
            {
                _lexer.Next();
                items.Add(new PrintItem(null, token.Is(Tok.Comma) ? PrintSeparator.Comma : PrintSeparator.Semicolon));
                continue;
            }

            if (token.Is(Tok.At) || token.Is(Tok.Hash) || token.Is(Tok.Using))
            {
                throw new BasicCompileException($"{token.Text} can only come first in PRINT: Not understood.", token.Offset);
            }

            Expression value;
            PrintPlace place = PrintPlace.None;
            if (token.Is(Tok.Tab))
            {
                _lexer.Next();
                Expect(Tok.OpenParen);
                value = NumberExpression();
                Expect(Tok.CloseParen);
                place = PrintPlace.Tab;
            }
            else
            {
                value = AnyExpression();
            }

            BasicToken separator = _lexer.Peek();
            PrintSeparator kind = PrintSeparator.None;
            if (separator.Is(Tok.Semicolon) || separator.Is(Tok.Comma))
            {
                _lexer.Next();
                kind = separator.Is(Tok.Comma) ? PrintSeparator.Comma : PrintSeparator.Semicolon;
            }

            items.Add(new PrintItem(value, kind, place));
        }
    }

    /// <summary>
    /// PLOT [ROM E74Dh]: <c>x,y</c> moves the pen; <c>;</c> puts it down and <c>,</c> lifts it, alone or after a point; a
    /// point with neither after it is drawn as a dot (pen down, pen up). PAINT fills, then draws a dot.
    /// </summary>
    private PlotStatement Plot(int offset)
    {
        var steps = new List<PlotStep>();
        if (AtEndOfStatement())
        {
            steps.Add(new PlotStep(PlotAction.PenDown));
            steps.Add(new PlotStep(PlotAction.PenUp));
        }

        while (!AtEndOfStatement())
        {
            BasicToken token = _lexer.Peek();
            if (token.Is(Tok.Semicolon) || token.Is(Tok.Comma))
            {
                _lexer.Next();
                steps.Add(new PlotStep(token.Is(Tok.Semicolon) ? PlotAction.PenDown : PlotAction.PenUp));
                continue;
            }

            if (token.Is(Tok.Paint))
            {
                _lexer.Next();
                steps.Add(new PlotStep(PlotAction.Paint));
                steps.Add(new PlotStep(PlotAction.PenDown));
                steps.Add(new PlotStep(PlotAction.PenUp));
                continue;
            }

            Expression x = NumberExpression();
            Expect(Tok.Comma);
            steps.Add(new PlotStep(PlotAction.Move, x, NumberExpression()));
            BasicToken after = _lexer.Peek();
            if (after.Is(Tok.Semicolon) || after.Is(Tok.Comma))
            {
                _lexer.Next();
                steps.Add(new PlotStep(after.Is(Tok.Semicolon) ? PlotAction.PenDown : PlotAction.PenUp));
                continue;
            }

            steps.Add(new PlotStep(PlotAction.PenDown));
            steps.Add(new PlotStep(PlotAction.PenUp));
            if (!AtEndOfStatement())
            {
                throw new BasicCompileException($"{after} is not expected after a point; ; or , is: Not understood.", after.Offset);
            }
        }

        return new PlotStatement(steps, offset);
    }

    private static readonly HashSet<byte> SetWords =
        [Tok.Mode, Tok.Style, Tok.Ink, Tok.Paper, Tok.Delay, Tok.Rate, Tok.Character, Tok.Palette, Tok.Border];

    /// <summary>SET [ROM E790h]: one or more settings separated by <c>;</c>.</summary>
    private SetStatement Set(int offset)
    {
        var items = new List<SetItem>();
        do
        {
            BasicToken token = _lexer.Next();
            if (token.Kind != TokenKind.Keyword || !SetWords.Contains(token.Code))
            {
                throw new BasicCompileException(
                    $"SET {token} is not compiled yet; SET takes MODE, STYLE, INK, PAPER, BORDER, DELAY, RATE, PALETTE or CHARACTER.",
                    token.Offset);
            }

            var values = new List<Expression>();
            switch (token.Code)
            {
                case Tok.Character:
                    values.Add(NumberExpression());
                    SetBytes(values, afterComma: true);
                    break;
                case Tok.Palette:
                    SetBytes(values, afterComma: false);
                    break;
                default:
                    values.Add(NumberExpression());
                    break;
            }

            items.Add(new SetItem(token.Code, values, token.Offset));
        }
        while (Accept(Tok.Semicolon));

        return new SetStatement(items, offset);
    }

    /// <summary>
    /// The bytes of SET PALETTE and SET CHARACTER, at most 127 [ROM E7A4h].
    /// </summary>
    private void SetBytes(List<Expression> values, bool afterComma)
    {
        bool first = !afterComma;
        for (int count = 0; count < 127; count++)
        {
            if (!first && !Accept(Tok.Comma))
            {
                return;
            }

            if (!first && _lexer.Peek().Kind == TokenKind.String)
            {
                // the ROM reads the string (E7B8h) but its string routine leaves C, SET CHARACTER's code, changed
                throw new BasicCompileException("A string in SET PALETTE or SET CHARACTER is not compiled; give the bytes.", _lexer.Peek().Offset);
            }

            first = false;
            values.Add(NumberExpression());
        }

        if (_lexer.Peek().Is(Tok.Comma))
        {
            throw new BasicCompileException("SET takes at most 127 bytes.", _lexer.Peek().Offset);
        }
    }

    /// <summary>
    /// SOUND [ROM E833h]: PITCH, DURATION and VOLUME separated by <c>,</c>; the tone starts at a <c>;</c> or at the end,
    /// and after a <c>;</c> more settings may follow for the next tone.
    /// </summary>
    private SoundStatement Sound(int offset)
    {
        var steps = new List<SoundStep>();
        while (true)
        {
            BasicToken token = _lexer.Peek();
            if (token.Is(Tok.Semicolon))
            {
                _lexer.Next();
                steps.Add(new SoundStep(SoundAction.Allow));
                if (AtEndOfStatement())
                {
                    break;
                }

                continue;
            }

            if (token.Kind == TokenKind.Keyword && token.Code is Tok.Pitch or Tok.Duration or Tok.Volume)
            {
                _lexer.Next();
                steps.Add(new SoundStep(SoundAction.Set, token.Code, NumberExpression()));
                token = _lexer.Peek();
            }

            if (token.Is(Tok.Comma))
            {
                _lexer.Next();
                continue;
            }

            steps.Add(new SoundStep(SoundAction.Tone));
            if (AtEndOfStatement())
            {
                break;
            }

            if (!token.Is(Tok.Semicolon))
            {
                throw new BasicCompileException($"{token} is not expected in SOUND: Not understood.", token.Offset);
            }

            _lexer.Next();
            steps.Add(new SoundStep(SoundAction.Allow));
            if (AtEndOfStatement())
            {
                break;
            }
        }

        return new SoundStatement(steps, offset);
    }

    private IfStatement If(int offset)
    {
        Expression condition = NumberExpression();
        BasicToken then = _lexer.Next();
        if (!then.Is(Tok.Then))
        {
            throw new BasicCompileException($"THEN is missing before {then}: Not understood.", then.Offset);
        }

        if (_lexer.Peek().Kind == TokenKind.Number)
        {
            return new IfStatement(condition, LineNumber(), offset);
        }

        return new IfStatement(condition, null, offset);
    }

    private OnStatement On(int offset)
    {
        Expression selector = NumberExpression();
        BasicToken kind = _lexer.Next();
        if (!kind.Is(Tok.Goto) && !kind.Is(Tok.Gosub))
        {
            throw new BasicCompileException($"GOTO or GOSUB is missing before {kind}: Not understood.", kind.Offset);
        }

        var lines = new List<int> { LineNumber() };
        while (Accept(Tok.Comma))
        {
            lines.Add(LineNumber());
        }

        return new OnStatement(selector, kind.Is(Tok.Gosub), lines, offset);
    }

    private ForStatement For(int offset)
    {
        BasicToken name = _lexer.Next();
        if (name.Kind != TokenKind.Name)
        {
            throw new BasicCompileException($"A variable is needed, not {name}: Not understood.", name.Offset);
        }

        Target variable = TargetOf(name);
        if (variable.Type != ValueType.Number)
        {
            throw new BasicCompileException("FOR needs a numeric variable: Type mismatch.", name.Offset);
        }

        Expect(Tok.Equal);
        Expression start = NumberExpression();
        Expect(Tok.To);
        Expression limit = NumberExpression();
        Expression? step = Accept(Tok.Step) ? NumberExpression() : null;
        return new ForStatement(variable, start, limit, step, offset);
    }

    private Statement Next(int offset)
    {
        BasicToken token = _lexer.Peek();
        if (token.Kind != TokenKind.Name)
        {
            return new NextStatement(null, offset);
        }

        List<Target> variables = Targets();
        if (variables.Any(v => v.Type != ValueType.Number))
        {
            throw new BasicCompileException("NEXT needs a numeric variable: Type mismatch.", token.Offset);
        }

        if (variables.Count == 1)
        {
            return new NextStatement(variables[0], offset);
        }

        return new CompoundStatement(variables.Select(v => (Statement)new NextStatement(v, offset)).ToList(), offset);
    }

    private DimStatement Dim(int offset)
    {
        var declarations = new List<Declaration>();
        do
        {
            BasicToken name = _lexer.Next();
            if (name.Kind != TokenKind.Name)
            {
                throw new BasicCompileException($"A variable is needed, not {name}: Not understood.", name.Offset);
            }

            VariableReference variable = Variable(name);
            var bounds = new List<Expression>();
            if (Accept(Tok.OpenParen))
            {
                do
                {
                    bounds.Add(NumberExpression());
                }
                while (Accept(Tok.Comma));

                Expect(Tok.CloseParen);
            }

            Expression? length = null;
            if (Accept(Tok.Multiply))
            {
                if (variable.Type != ValueType.String)
                {
                    throw new BasicCompileException("Only a string has a length: Not understood.", name.Offset);
                }

                length = NumberExpression();
            }

            if (bounds.Count == 0 && length is null)
            {
                throw new BasicCompileException($"DIM {variable.Name} needs ( ) or *: Not understood.", name.Offset);
            }

            declarations.Add(new Declaration(variable.Name, variable.Bytes, bounds, length, name.Offset));
        }
        while (Accept(Tok.Comma));

        return new DimStatement(declarations, offset);
    }

    private InputStatement Input(int offset)
    {
        Expression? prompt = null;
        if (_lexer.Peek().Is(Tok.Hash))
        {
            // INPUT #n, reads from the keyboard after all [ROM E1EDh]: only the colon is compiled
            _lexer.Next();
            Expression channel = NumberExpression();
            BasicToken colon = _lexer.Peek();
            if (!colon.Is(Tok.Colon))
            {
                throw new BasicCompileException($"{colon} is not expected after INPUT #n; a colon is: Not understood.", colon.Offset);
            }

            _lexer.Next();
            return new InputStatement(null, Targets(), offset, channel);
        }

        if (Accept(Tok.Prompt))
        {
            prompt = StringExpression();
            Expect(Tok.Colon);
        }

        return new InputStatement(prompt, Targets(), offset);
    }

    private GetStatement Get(int offset)
    {
        Expression? channel = Channel();
        BasicToken name = _lexer.Next();
        if (name.Kind != TokenKind.Name)
        {
            throw new BasicCompileException($"A variable is needed, not {name}: Not understood.", name.Offset);
        }

        Target target = TargetOf(name);
        if (target.Type != ValueType.String)
        {
            throw new BasicCompileException("GET needs a string variable: Not understood.", name.Offset);
        }

        return new GetStatement(target, offset, channel);
    }

    /// <summary>
    /// The <c>#n</c> of OPEN, CLOSE and GET [ROM FBEEh]: after n a colon, which belongs to the statement, or its end.
    /// </summary>
    private Expression? Channel()
    {
        if (!Accept(Tok.Hash))
        {
            return null;
        }

        Expression channel = NumberExpression();
        if (!Accept(Tok.Colon) && !AtEndOfStatement())
        {
            BasicToken after = _lexer.Peek();
            throw new BasicCompileException($"{after} is not expected after #n; a colon is: Not understood.", after.Offset);
        }

        return channel;
    }

    /// <summary><c>OPEN [#n:] [INPUT|OUTPUT] [name]</c> [ROM E8C9h].</summary>
    private OpenStatement Open(int offset)
    {
        Expression? channel = Channel();
        bool output = Accept(Tok.Output);
        if (!output)
        {
            Accept(Tok.Input);
        }

        Expression? name = AtEndOfStatement() ? null : StringExpression();
        return new OpenStatement(channel, output, name, offset);
    }

    private DefStatement Def(int offset)
    {
        BasicToken name = _lexer.Next();
        if (name.Kind != TokenKind.Name)
        {
            throw new BasicCompileException($"A function name is needed, not {name}: Not understood.", name.Offset);
        }

        DefFunction function = _names.Functions[Variable(name).Name];
        if (function.Body is not null)
        {
            throw new BasicCompileException($"{function.Name} is defined twice: Variable declared twice.", name.Offset);
        }

        if (Accept(Tok.OpenParen))
        {
            BasicToken parameter = _lexer.Next();
            if (parameter.Kind != TokenKind.Name)
            {
                throw new BasicCompileException($"A parameter name is needed, not {parameter}: Not understood.", parameter.Offset);
            }

            Expect(Tok.CloseParen);
        }

        Expect(Tok.Equal);
        _function = function;
        try
        {
            function.Body = function.Name.EndsWith('$') ? StringExpression() : NumberExpression();
        }
        finally
        {
            _function = null;
        }

        function.Line = _line;
        return new DefStatement(function, offset);
    }

    private ExtStatement Ext(int offset)
    {
        Expression function = NumberExpression();
        var arguments = new List<Expression>();
        while (arguments.Count < 3 && Accept(Tok.Comma))
        {
            arguments.Add(NumberExpression());
        }

        return new ExtStatement(function, arguments, offset);
    }

    private int LineNumber()
    {
        BasicToken token = _lexer.Next();
        if (token.Kind != TokenKind.Number || token.Text.Any(c => c is < '0' or > '9') || token.Text.Length > 5 || int.Parse(token.Text) > 65535)
        {
            throw new BasicCompileException(
                token.Kind == TokenKind.End ? "The line number is missing: Not understood." : $"{token} is not a line number: Not understood.",
                token.Offset);
        }

        return int.Parse(token.Text);
    }

    // ----------------------------------------------------------------------------------------------------------------
    // Expressions, from the lowest priority: OR XOR, AND, NOT, relations, + - &, * /, sign, ^
    // ----------------------------------------------------------------------------------------------------------------

    private Expression NumberExpression()
    {
        Expression expression = Expression();
        RequireNumber(expression);
        return expression;
    }

    /// <summary>
    /// A string expression, where the ROM reads only the string: a comparison after it (<c>A$="X"="Y"</c>) is not
    /// understood unless it is in parentheses.
    /// </summary>
    private Expression StringExpression()
    {
        Expression expression = AnyExpression();
        RequireString(expression);
        return expression;
    }

    /// <summary>A number or a string, as PRINT reads it: a string expression ends before a comparison.</summary>
    private Expression AnyExpression()
    {
        Expression expression = Expression();
        if (expression is BinaryExpression { IsRelation: true } relation && relation.Left.Type == ValueType.String
            && !_parenthesized.Contains(expression))
        {
            throw new BasicCompileException(
                $"{Tok.Name(relation.Operator)} after a string is not understood here; put the comparison in ( ): Not understood.", relation.Offset);
        }

        return expression;
    }

    private Expression Expression() => OrExpression();

    private Expression OrExpression()
    {
        Expression left = AndExpression();
        while (_lexer.Peek() is { } token && (token.Is(Tok.Or) || token.Is(Tok.Xor)))
        {
            _lexer.Next();
            left = Binary(token, left, AndExpression());
        }

        return left;
    }

    private Expression AndExpression()
    {
        Expression left = NotExpression();
        while (_lexer.Peek() is { } token && token.Is(Tok.And))
        {
            _lexer.Next();
            left = Binary(token, left, NotExpression());
        }

        return left;
    }

    private Expression NotExpression()
    {
        BasicToken token = _lexer.Peek();
        if (token.Is(Tok.Not))
        {
            _lexer.Next();
            Expression operand = NotExpression();
            RequireNumber(operand);
            return new UnaryExpression(Tok.Not, operand, token.Offset);
        }

        return Relation();
    }

    private Expression Relation()
    {
        Expression left = Sum();
        BasicToken token = _lexer.Peek();
        if (token.Kind == TokenKind.Operator && token.Code is Tok.EqualLess or Tok.GreaterLess or Tok.EqualGreater)
        {
            // YATE's tokeniser writes these as one token; ROM 1.2 does not understand that token in a program
            throw new BasicCompileException(
                $"BASIC 1.2 does not understand {token.Text} as one token: Not understood. Write it as {Alternative(token.Code)}.", token.Offset);
        }

        if (token.Kind == TokenKind.Operator && token.Code is Tok.Equal or Tok.NotEqual or Tok.Less or Tok.Greater or Tok.LessEqual or Tok.GreaterEqual)
        {
            _lexer.Next();
            Expression right = Sum();
            if (left.Type != right.Type)
            {
                throw new BasicCompileException("A number is compared with a string: Type mismatch.", token.Offset);
            }

            left = new BinaryExpression(token.Code, left, right, token.Offset);
        }

        return left;
    }

    private static string Alternative(byte code) => code switch
    {
        Tok.EqualLess => "<=",
        Tok.GreaterLess => "<>",
        _ => ">=",
    };

    /// <summary>A sign is allowed only before the first term: <c>2*-3</c> and <c>--4</c> are "Not understood" in ROM 1.2.</summary>
    private Expression Sum()
    {
        BasicToken sign = _lexer.Peek();
        bool negative = sign.Is(Tok.Minus);
        bool signed = negative || sign.Is(Tok.Plus);
        if (signed)
        {
            _lexer.Next();
        }

        Expression left = Product();
        if (signed)
        {
            RequireNumber(left);
            left = negative ? new UnaryExpression(Tok.Minus, left, sign.Offset) : left;
        }

        while (_lexer.Peek() is { } token && (token.Is(Tok.Plus) || token.Is(Tok.Minus) || token.Is(Tok.Ampersand)))
        {
            _lexer.Next();
            Expression right = Product();
            if (token.Is(Tok.Ampersand))
            {
                RequireString(left);
                RequireString(right);
                left = new BinaryExpression(token.Code, left, right, token.Offset);
            }
            else
            {
                left = Binary(token, left, right);
            }
        }

        return left;
    }

    private Expression Product()
    {
        Expression left = Power();
        while (_lexer.Peek() is { } token && (token.Is(Tok.Multiply) || token.Is(Tok.Divide)))
        {
            _lexer.Next();
            left = Binary(token, left, Power());
        }

        return left;
    }

    private Expression Power()
    {
        Expression left = Postfix();
        while (_lexer.Peek() is { } token && token.Is(Tok.Power))
        {
            _lexer.Next();
            left = Binary(token, left, Postfix());
        }

        return left;
    }

    /// <summary>A primary, then slices if it is a string: <c>"HELLO"(2:3)</c>, <c>A$(2:3)(2)</c>.</summary>
    private Expression Postfix()
    {
        Expression primary = Primary();
        while (primary.Type == ValueType.String && _lexer.Peek().Is(Tok.OpenParen))
        {
            primary = SliceOf(primary);
        }

        return primary;
    }

    private Slice SliceOf(Expression text)
    {
        BasicToken open = _lexer.Next();
        Expression? from = null;
        Expression? to = null;
        bool single = false;
        if (!_lexer.Peek().Is(Tok.Colon))
        {
            from = NumberExpression();
        }

        if (Accept(Tok.Colon))
        {
            if (!_lexer.Peek().Is(Tok.CloseParen))
            {
                to = NumberExpression();
            }
        }
        else
        {
            single = true;
        }

        Expect(Tok.CloseParen);
        return new Slice(text, from, to, single, open.Offset);
    }

    private Expression Primary()
    {
        BasicToken token = _lexer.Next();
        switch (token.Kind)
        {
            case TokenKind.Number:
                return new NumberLiteral(token.Number, token.Offset);
            case TokenKind.String:
                return new StringLiteral(token.Bytes, token.Offset);
            case TokenKind.Name:
                return Name(token);
            case TokenKind.Operator when token.Code == Tok.OpenParen:
                Expression inner = Expression();
                Expect(Tok.CloseParen);
                _parenthesized.Add(inner);
                return inner;
            case TokenKind.Keyword when token.Code == Tok.Inkey:
                return new FunctionCall(BuiltInFunction.All["INKEY$"], [], token.Offset);
            case TokenKind.Keyword when token.Code == Tok.Ord:
                return new FunctionCall(BuiltInFunction.All["ORD"], Arguments(token, ValueType.String), token.Offset);
            case TokenKind.Keyword when token.Code == Tok.Atn:
                return new FunctionCall(BuiltInFunction.All["ATN"], Arguments(token, ValueType.Number), token.Offset);
            case TokenKind.End:
                throw new BasicCompileException("An expression is missing: Argument missing.", token.Offset);
            default:
                if (token.Kind == TokenKind.Keyword && Tok.IsNotIn12(token.Code))
                {
                    throw new BasicCompileException($"{token.Text} is not in BASIC 1.2.", token.Offset);
                }

                throw new BasicCompileException(
                    token.Kind == TokenKind.Keyword ? $"{token.Text} is not compiled yet here." : $"{token} is not expected here: Not understood.",
                    token.Offset);
        }
    }

    private Expression Name(BasicToken token)
    {
        string name = Variable(token).Name;
        if (_function?.Parameter?.Name == name)
        {
            return TargetOf(token);
        }

        if (BuiltInFunction.All.TryGetValue(name, out BuiltInFunction? function))
        {
            return Function(token, function);
        }

        if (name == "VARPTR")
        {
            Expect(Tok.OpenParen);
            BasicToken variable = _lexer.Next();
            if (variable.Kind != TokenKind.Name || _names.Arrays.Contains(Variable(variable).Name) || _lexer.Peek().Is(Tok.OpenParen))
            {
                throw new BasicCompileException("VARPTR needs the name of a variable that is not an array: Not understood.", variable.Offset);
            }

            Expect(Tok.CloseParen);
            return new VarPtr(Variable(variable), token.Offset);
        }

        if (_names.Functions.TryGetValue(name, out DefFunction? def))
        {
            Expression? argument = def.Parameter is null ? null : Arguments(token, def.Parameter.Type)[0];
            return new FnCall(def, argument, token.Offset);
        }

        return TargetOf(token);
    }

    private FunctionCall Function(BasicToken token, BuiltInFunction function)
    {
        if (function.Name == "RND")
        {
            return _lexer.Peek().Is(Tok.OpenParen)
                ? new FunctionCall(function, Arguments(token, ValueType.Number), token.Offset)
                : new FunctionCall(function, [], token.Offset);
        }

        if (function.Name == "STRING$")
        {
            Expect(Tok.OpenParen);
            Expression count = NumberExpression();
            Expect(Tok.Comma);
            Expression character = Expression();
            Expect(Tok.CloseParen);
            return new FunctionCall(function, [count, character], token.Offset);
        }

        if (function.Parameters.Length == 0)
        {
            return new FunctionCall(function, [], token.Offset);
        }

        return new FunctionCall(function, Arguments(token, function.Parameters[0]), token.Offset);
    }

    private List<Expression> Arguments(BasicToken function, ValueType type)
    {
        Expect(Tok.OpenParen);
        Expression argument = Expression();
        if (argument.Type != type)
        {
            throw new BasicCompileException(
                $"{function.Text} needs a {(type == ValueType.Number ? "number" : "string")} here: Type mismatch.", argument.Offset);
        }

        Expect(Tok.CloseParen);
        return [argument];
    }

    public static VariableReference Variable(BasicToken name) =>
        new(name.Text.ToUpperInvariant(), name.Bytes.Select(b => b is >= (byte)'a' and <= (byte)'z' ? (byte)(b - 32) : b).ToArray(), name.Offset);

    private static BinaryExpression Binary(BasicToken token, Expression left, Expression right)
    {
        RequireNumber(left);
        RequireNumber(right);
        return new BinaryExpression(token.Code, left, right, token.Offset);
    }

    private static void RequireNumber(Expression expression)
    {
        if (expression.Type != ValueType.Number)
        {
            throw new BasicCompileException("A number is needed here, not a string: Type mismatch.", expression.Offset);
        }
    }

    private static void RequireString(Expression expression)
    {
        if (expression.Type != ValueType.String)
        {
            throw new BasicCompileException("A string is needed here, not a number: Type mismatch.", expression.Offset);
        }
    }

    private bool Accept(byte code)
    {
        if (_lexer.Peek().Is(code))
        {
            _lexer.Next();
            return true;
        }

        return false;
    }

    private void Expect(byte code)
    {
        BasicToken token = _lexer.Next();
        if (!token.Is(code))
        {
            throw new BasicCompileException($"{Tok.Name(code)} is missing before {token}: Not understood.", token.Offset);
        }
    }
}
