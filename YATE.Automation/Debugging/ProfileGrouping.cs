namespace YATE.Automation.Debugging;

/// <summary>What the times of the profiler are added up for.</summary>
public enum ProfileGrouping
{
    /// <summary>From one label to the next; local labels belong to their routine. A C function is one, too.</summary>
    Routine,

    /// <summary>A line of the program's source, assembly, C or compiled BASIC.</summary>
    Line,

    /// <summary>A line of a BASIC program, interpreted or compiled, by its number.</summary>
    Basic,
    Instruction
}
