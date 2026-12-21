namespace YATE.Core.Emulation.Expansions;

/// <summary>
/// Describes the mouse-related state that the TVC display can forward to an expansion.
/// </summary>
[Flags]
public enum PortableTvcDisplayMouseButtons
{
    None = 0,
    Left = 1,
    Right = 2,
    Middle = 4,
    XButton1 = 8,
    XButton2 = 16
}

/// <summary>
/// Identifies the kind of mouse message forwarded from the TVC display surface.
/// </summary>
public enum PortableTvcDisplayMouseEventKind
{
    Move,
    ButtonDown,
    ButtonUp,
    Wheel,
    Enter,
    Leave,
    CaptureLost
}

/// <summary>
/// Portable mouse input message emitted by the TVC display.
/// Coordinates are expressed in display-surface space, so the expansion can choose whether
/// to interpret them as absolute position, relative motion, or both.
/// </summary>
public readonly record struct PortableTvcDisplayMouseInput(
    PortableTvcDisplayMouseEventKind Kind,
    double X,
    double Y,
    double DeltaX,
    double DeltaY,
    int WheelDelta,
    PortableTvcDisplayMouseButtons Buttons);

/// <summary>
/// Optional expansion capability for receiving mouse messages from the TVC display surface.
/// Expansions implement this interface only when they need display mouse input.
/// </summary>
public interface IPortableTvcDisplayMouseInputReceiver
{
    /// <summary>
    /// Handle one display mouse input message.
    /// </summary>
    void OnDisplayMouseInput(PortableTvcDisplayMouseInput input);
}