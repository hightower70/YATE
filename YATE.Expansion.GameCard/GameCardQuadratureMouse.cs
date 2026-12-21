using System;
using YATE.Core.Emulation.Expansions;

namespace YATE.Expansion.GameCard;

public enum GameCardJoystickInputMode
{
    Joystick,
    QuadratureMouse,
    JoystickPulseMouse
}

internal sealed class GameCardQuadratureMouse
{
    private const byte JoyUp = 0x01;
    private const byte JoyDown = 0x02;
    private const byte JoyLeft = 0x04;
    private const byte JoyRight = 0x08;
    private const byte JoyFire = 0x10;

    private const int MaxQueuedSteps = 128;
    private readonly object _sync = new();
    private readonly double _pixelToStepDivisor;

    private static readonly byte[] QuadratureGray = [0b00, 0b01, 0b11, 0b10];

    private int _xPhase;
    private int _yPhase;
    private int _queuedXSteps;
    private int _queuedYSteps;
    private double _pendingX;
    private double _pendingY;
    private bool _leftButton;

    public GameCardQuadratureMouse(int pixelToStepDivisor)
    {
        _pixelToStepDivisor = Math.Max(1, pixelToStepDivisor);
    }

    public void OnDisplayMouseInput(PortableTvcDisplayMouseInput input)
    {
        lock (_sync)
        {
            switch (input.Kind)
            {
                case PortableTvcDisplayMouseEventKind.Move:
                    _pendingX += input.DeltaX / _pixelToStepDivisor;
                    _pendingY += input.DeltaY / _pixelToStepDivisor;
                    _leftButton = (input.Buttons & PortableTvcDisplayMouseButtons.Left) != 0;
                    break;

                case PortableTvcDisplayMouseEventKind.ButtonDown:
                case PortableTvcDisplayMouseEventKind.ButtonUp:
                    _leftButton = (input.Buttons & PortableTvcDisplayMouseButtons.Left) != 0;
                    break;

                case PortableTvcDisplayMouseEventKind.Leave:
                case PortableTvcDisplayMouseEventKind.CaptureLost:
                    _leftButton = false;
                    break;
            }
        }
    }

    public byte GetStateByte()
    {
        lock (_sync)
        {
            int xSteps = DrainSteps(ref _pendingX);
            int ySteps = DrainSteps(ref _pendingY);

            if (xSteps != 0)
            {
                _queuedXSteps = Math.Clamp(_queuedXSteps + xSteps, -MaxQueuedSteps, MaxQueuedSteps);
            }

            if (ySteps != 0)
            {
                _queuedYSteps = Math.Clamp(_queuedYSteps + ySteps, -MaxQueuedSteps, MaxQueuedSteps);
            }

            int xStep = Math.Sign(_queuedXSteps);
            if (xStep != 0)
            {
                _xPhase = AdvancePhase(_xPhase, xStep);
                _queuedXSteps -= xStep;
            }

            int yStep = Math.Sign(_queuedYSteps);
            if (yStep != 0)
            {
                _yPhase = AdvancePhase(_yPhase, yStep);
                _queuedYSteps -= yStep;
            }

            byte xState = QuadratureGray[_xPhase & 0x03];
            byte yState = QuadratureGray[_yPhase & 0x03];

            bool ax = (xState & 0b01) != 0;
            bool bx = (xState & 0b10) != 0;
            bool ay = (yState & 0b01) != 0;
            bool by = (yState & 0b10) != 0;

            return BuildStateByte(ay, ax, by, bx, _leftButton);
        }
    }

    private static int DrainSteps(ref double accumulator)
    {
        int whole = (int)accumulator;
        accumulator -= whole;
        return whole;
    }

    private static int AdvancePhase(int phase, int steps)
    {
        int direction = Math.Sign(steps);
        int remaining = Math.Abs(steps);
        int updatedPhase = phase;

        while (remaining-- > 0)
        {
            updatedPhase = (updatedPhase + direction + 4) & 0x03;
        }

        return updatedPhase;
    }

    private static byte BuildStateByte(bool ay, bool ax, bool by, bool bx, bool fire)
    {
        byte state = 0;

        if (ay)
        {
            state |= JoyUp;
        }

        if (ax)
        {
            state |= JoyDown;
        }

        if (fire)
        {
            state |= JoyFire;
        }

        if (by)
        {
            state |= JoyLeft;
        }

        if (bx)
        {
            state |= JoyRight;
        }

        return (byte)~state;
    }
}