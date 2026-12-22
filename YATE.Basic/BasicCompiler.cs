using System.Globalization;
using YATE.Core.Emulation.Files;
using YATE.Ide.Contracts;

namespace YATE.Basic;

/// <summary>Compiler settings.</summary>
public sealed class BasicCompilerOptions
{
    /// <summary>
    /// Keep the BASIC line in run where the ROM looks for it, so an error or CTRL+ESC shows the line as the interpreter
    /// does. Costs 6 bytes per line and a copy of the line's text.
    /// </summary>
    public bool TrackLines { get; init; } = true;

    /// <summary>Test CTRL+ESC at the start of each line, so the program can be stopped as in the interpreter (3 bytes a line).</summary>
    public bool StopKey { get; init; } = true;

    /// <summary>
    /// Phase 6's optimisations: folded constants, 16-bit integer paths with the ROM's arithmetic as their fallback, and
    /// static FOR loops. The program prints the same either way; off, the code is smaller and slower.
    /// </summary>
    public bool Optimize { get; init; } = true;
}

/// <summary>What the compiler made of a BASIC program.</summary>
public sealed class BasicCompilation
{
    public bool Success => Diagnostics.All(d => d.Severity != DiagnosticSeverity.Error);

    public IReadOnlyList<Diagnostic> Diagnostics { get; init; } = [];

    /// <summary>The machine code. It starts at <see cref="EntryAddress"/> and can be started there with <c>PRINT USR</c>.</summary>
    public byte[] Code { get; init; } = [];

    public int EntryAddress { get; init; }

    /// <summary>The code as one segment, for the debugger and the emulator.</summary>
    public IReadOnlyList<LoadSegment> Segments => Success ? [new LoadSegment(EntryAddress, Code, "basic")] : [];

    /// <summary>
    /// The program as BASIC keeps it in memory from 19EFh: a loader line, <c>1 IF USR(n) THEN END</c>, then the code. It is
    /// what <c>LOAD</c> reads from a <c>.cas</c> file.
    /// </summary>
    public byte[] BasicImage { get; init; } = [];

    /// <summary>The <c>.cas</c> file: <see cref="BasicImage"/> with a header, starting by itself after <c>LOAD</c>.</summary>
    public byte[] CasFile => PortableTvcCasWriter.Wrap(BasicImage, autoStart: true);

    /// <summary>The listing in the layout of sjasmplus <c>--lst</c>, with each BASIC line as a comment.</summary>
    public string Listing { get; init; } = string.Empty;

    public BasicDebugInfo? DebugInfo { get; init; }

    /// <summary>The first byte after the code and its variables, where <c>TOP</c> points while the program runs.</summary>
    public int MemoryEnd { get; init; }

    /// <summary>The program for <c>PortableTvcMemory.LoadProgram</c>: the loader line and the code.</summary>
    public PortableProgramStorage ToStorage()
    {
        var storage = new PortableProgramStorage
        {
            FileType = PortableProgramStorage.ProgramType.Program,
            Length = (ushort)BasicImage.Length,
            AutoStart = true,
        };
        BasicImage.CopyTo(storage.Data, 0);
        return storage;
    }
}

/// <summary>
/// Compiles a TVC BASIC 1.2 program into Z80 code that calls the ROM for arithmetic and text (BASIC_COMPILER_PLAN.md).
/// </summary>
public static class BasicCompiler
{
    /// <summary>Highest address the code may reach: video memory is paged in at 8000h while the ROM draws.</summary>
    private const int CodeLimit = 0x8000;

    /// <summary>Compiles plain BASIC text, as in the BASIC editor.</summary>
    /// <param name="file">The file the text came from, for diagnostics and debug info; null for text without a file.</param>
    public static BasicCompilation Compile(string text, string? file = null, BasicCompilerOptions? options = null)
    {
        var sourceLines = new List<int>();
        PortableProgramStorage storage;
        try
        {
            storage = PortableTvcBasicProgram.Tokenize(text, sourceLines);
        }
        catch (TvcBasicException ex)
        {
            return Failed(new Diagnostic(DiagnosticSeverity.Error, ex.Message, file));
        }

        return Compile(storage.Data.AsSpan(0, storage.Length), sourceLines, file, options ?? new BasicCompilerOptions());
    }

    /// <summary>Compiles a tokenised program, as BASIC keeps it in memory or in a <c>.cas</c> file.</summary>
    public static BasicCompilation Compile(ReadOnlySpan<byte> program, BasicCompilerOptions? options = null) =>
        Compile(program, null, null, options ?? new BasicCompilerOptions());

    private static BasicCompilation Compile(ReadOnlySpan<byte> program, IReadOnlyList<int>? sourceLines, string? file, BasicCompilerOptions options)
    {
        var diagnostics = new List<Diagnostic>();
        List<BasicLine> lines = ReadLines(program, sourceLines, file, diagnostics, out int tailOffset);
        if (diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error))
        {
            return new BasicCompilation { Diagnostics = diagnostics };
        }

        // The code goes just after the loader line, whose length depends on the address it calls. Machine code after
        // the BASIC lines (BYTES) stays where it was, for USR and CALL to find it, and the code goes after it.
        byte[] tail = program[(tailOffset == 0 ? program.Length : tailOffset)..].ToArray();
        int entry = Rom12.BasicText + 32;
        byte[] loader = [];
        for (int i = 0; i < 4; i++)
        {
            loader = Loader(entry);
            entry = Rom12.BasicText + loader.Length;
        }

        byte[] before = loader;
        if (tail.Length > 0)
        {
            entry = Rom12.BasicText + tailOffset + tail.Length;
            loader = Loader(entry);
            if (loader.Length > tailOffset)
            {
                diagnostics.Add(new Diagnostic(DiagnosticSeverity.Error,
                    $"The machine code after the BASIC lines (BYTES) starts {tailOffset} bytes in, before the end of the loader line.", file));
                return new BasicCompilation { Diagnostics = diagnostics };
            }

            before = [.. loader, .. new byte[tailOffset - loader.Length], .. tail];
        }

        var generator = new CodeGenerator(entry, options);
        try
        {
            generator.Generate(lines);
        }
        catch (BasicCompileException ex)
        {
            diagnostics.Add(At(generator.CurrentLine, file, ex.Message));
            return new BasicCompilation { Diagnostics = diagnostics };
        }

        byte[] code = generator.Code.Link();
        if (entry + code.Length > CodeLimit)
        {
            diagnostics.Add(new Diagnostic(DiagnosticSeverity.Error,
                $"The program needs {code.Length} bytes of code and would go past 7FFFh, where video memory is paged in.", file));
            return new BasicCompilation { Diagnostics = diagnostics };
        }

        diagnostics.Add(new Diagnostic(DiagnosticSeverity.Info, string.Create(CultureInfo.InvariantCulture,
            $"{lines.Count} lines compiled: {code.Length} bytes of code at {entry:X4}h, variables up to {generator.MemoryEnd - 1:X4}h."), file));
        diagnostics.Add(new Diagnostic(DiagnosticSeverity.Info, generator.Report(entry), file));

        return new BasicCompilation
        {
            Diagnostics = diagnostics,
            Code = code,
            EntryAddress = entry,
            BasicImage = [.. before, .. code],
            Listing = generator.Code.Listing(code),
            DebugInfo = new BasicDebugInfo(file, generator),
            MemoryEnd = generator.MemoryEnd,
        };
    }

    /// <summary>The loader line, <c>1 IF USR(n) THEN END</c>, with the program's end mark. <c>RUN</c> then prints nothing.</summary>
    private static byte[] Loader(int entry)
    {
        PortableProgramStorage storage = PortableTvcBasicProgram.Tokenize(string.Create(CultureInfo.InvariantCulture, $"1 IF USR({entry}) THEN END\n"));
        return storage.Data[..storage.Length];
    }

    /// <param name="tailOffset">Where machine code after the program's end mark (BYTES) starts; 0 without it.</param>
    private static List<BasicLine> ReadLines(ReadOnlySpan<byte> program, IReadOnlyList<int>? sourceLines, string? file, List<Diagnostic> diagnostics,
        out int tailOffset)
    {
        tailOffset = 0;
        var lines = new List<BasicLine>();
        var numbers = new HashSet<int>();
        int position = 0;
        while (position < program.Length && program[position] != 0)
        {
            int length = program[position];
            if (length < 4 || position + length > program.Length)
            {
                diagnostics.Add(new Diagnostic(DiagnosticSeverity.Error, "The tokenised program is damaged: BASIC corrupted.", file));
                return lines;
            }

            byte[] text = program.Slice(position, length).ToArray();
            int number = text[1] | text[2] << 8;
            int sourceLine = sourceLines is not null && lines.Count < sourceLines.Count ? sourceLines[lines.Count] : 0;
            var line = new BasicLine(number, sourceLine, text, []);
            if (!numbers.Add(number))
            {
                diagnostics.Add(At(line, file, $"Line {number} is there twice."));
            }

            lines.Add(line);
            position += length;
        }

        // the names of arrays and DEF functions decide how a line reads, wherever they are made
        ProgramNames names = ProgramNames.Find(lines.Select(line => line.Text[3..]));
        for (int i = 0; i < lines.Count; i++)
        {
            try
            {
                lines[i] = lines[i] with { Statements = BasicParser.ParseLine(lines[i].Text[3..], names, lines[i].Number) };
            }
            catch (BasicCompileException ex)
            {
                diagnostics.Add(At(lines[i], file, ex.Message));
            }
        }

        if (position + 1 < program.Length)
        {
            tailOffset = position + 1;
        }

        if (lines.Count == 0)
        {
            diagnostics.Add(new Diagnostic(DiagnosticSeverity.Error, "There is no BASIC line to compile.", file));
        }

        return lines;
    }

    private static Diagnostic At(BasicLine? line, string? file, string message) => line is null
        ? new Diagnostic(DiagnosticSeverity.Error, message, file)
        : new Diagnostic(DiagnosticSeverity.Error, $"Line {line.Number}: {message}", file, line.SourceLine);

    private static BasicCompilation Failed(Diagnostic diagnostic) => new() { Diagnostics = [diagnostic] };
}
