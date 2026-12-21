namespace YATE.Automation.Debugging;

/// <summary>What the times of the profiler are added up for.</summary>
public enum ProfileGrouping
{
    /// <summary>From one label to the next; local labels belong to their routine.</summary>
    Routine,

    /// <summary>A line of the program's source.</summary>
    Line,
    Instruction
}
