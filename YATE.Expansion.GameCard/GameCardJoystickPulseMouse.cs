using System;
using YATE.Core.Emulation;
using YATE.Core.Emulation.Expansions;

namespace YATE.Expansion.GameCard;

internal sealed class GameCardJoystickPulseMouse
{
    private const byte JoyUp = 0x01;
    private const byte JoyDown = 0x02;
    private const byte JoyLeft = 0x04;
    private const byte JoyRight = 0x08;
    private const byte JoyFire = 0x10;

    // Keep contact closed for this long after each directional mouse impulse.
    private const int DirectionPulseDurationMs = 30;

    private readonly object _sync = new();
    private readonly double _pixelToStepDivisor;

    private double _pendingX;
    private double _pendingY;
    private ulong _leftUntil;
    private ulong _rightUntil;
    private ulong _upUntil;
    private ulong _downUntil;
    private bool _leftButton;

    public GameCardJoystickPulseMouse(int pixelToStepDivisor)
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
                    _pendingX = 0;
                    _pendingY = 0;
                    break;
            }
        }
    }

    /// <summary>The time has changed, so the pulses that last until a moment cannot go on.</summary>
    public void EndPulses()
    {
        lock (_sync)
        {
            _leftUntil = _rightUntil = _upUntil = _downUntil = 0;
        }
    }

    public byte GetStateByte(ulong cpuTStates)
    {
        lock (_sync)
        {
            int xSteps = DrainSteps(ref _pendingX);
            int ySteps = DrainSteps(ref _pendingY);

            ulong pulseDurationTStates = (ulong)(DirectionPulseDurationMs * PortableTvcCore.CpuClock / 1000);

            if (xSteps < 0)
            {
                _leftUntil = Math.Max(_leftUntil, cpuTStates + pulseDurationTStates);
            }
            else if (xSteps > 0)
            {
                _rightUntil = Math.Max(_rightUntil, cpuTStates + pulseDurationTStates);
            }

            if (ySteps < 0)
            {
                _upUntil = Math.Max(_upUntil, cpuTStates + pulseDurationTStates);
            }
            else if (ySteps > 0)
            {
                _downUntil = Math.Max(_downUntil, cpuTStates + pulseDurationTStates);
            }

            bool up = cpuTStates <= _upUntil;
            bool down = cpuTStates <= _downUntil;
            bool left = cpuTStates <= _leftUntil;
            bool right = cpuTStates <= _rightUntil;

            byte state = 0;
            if (up) state |= JoyUp;
            if (down) state |= JoyDown;
            if (left) state |= JoyLeft;
            if (right) state |= JoyRight;
            if (_leftButton) state |= JoyFire;

            return (byte)~state;
        }
    }

    private static int DrainSteps(ref double accumulator)
    {
        int whole = (int)accumulator;
        accumulator -= whole;
        return whole;
    }
}
