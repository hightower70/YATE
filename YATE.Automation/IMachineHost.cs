namespace YATE.Automation;

/// <summary>A window whose machine the tools share with its user. It is told what the tools do, and can object.</summary>
public interface IMachineHost
{
    /// <summary>For the model: which machine this is, and its cards.</summary>
    string Description { get; }

    /// <summary>
    /// Calls <paramref name="action"/> and its continuations on the thread on which the user's commands run, so the two
    /// cannot come between each other. It returns to that thread while the machine runs in real time.
    /// </summary>
    /// <exception cref="InvalidOperationException">The machine cannot be used now; the message tells why.</exception>
    Task<T> InvokeAsync<T>(Func<Task<T>> action);

    /// <summary>A tool has changed the machine or its breakpoints.</summary>
    /// <param name="hasMoved">It has executed something or was stopped, so there is another next instruction.</param>
    void OnMachineChanged(bool hasMoved);

    /// <exception cref="InvalidOperationException">The user has changes in this file that would be lost.</exception>
    void CheckCanWrite(string file);

    void OnFileWritten(string file);

    /// <summary>Connects the user's joysticks again.</summary>
    void RestoreJoysticks();
}
