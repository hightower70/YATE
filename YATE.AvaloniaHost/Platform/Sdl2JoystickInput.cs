///////////////////////////////////////////////////////////////////////////////
// Copyright (c) 2025 YATE Emulator Project. All rights reserved.
//
// This library is free software; you can redistribute it and/or modify it 
// under the terms of the GNU Lesser General Public License as published
// by the Free Software Foundation; either version 2.1 of the License, 
// or (at your option) any later version.
///////////////////////////////////////////////////////////////////////////////

using System;
using System.Collections.Generic;
using SDL2;
using YATE.Core.Platform;

namespace YATE.AvaloniaHost.Platform;

/// <summary>
/// SDL2-based joystick input implementation
/// </summary>
public sealed class Sdl2JoystickInput : IHostJoystickInput
{
    private static bool _sdlInitialized;
    private static readonly object _initLock = new();

    public Sdl2JoystickInput()
    {
        EnsureSdlInitialized();
    }

    private static void EnsureSdlInitialized()
    {
        lock (_initLock)
        {
            if (_sdlInitialized)
                return;

            // Initialize SDL joystick subsystem if not already done
            if (SDL.SDL_WasInit(SDL.SDL_INIT_JOYSTICK) == 0)
            {
                if (SDL.SDL_InitSubSystem(SDL.SDL_INIT_JOYSTICK) < 0)
                {
                    throw new InvalidOperationException(
                        $"Failed to initialize SDL joystick subsystem: {SDL.SDL_GetError()}");
                }
            }

            _sdlInitialized = true;
        }
    }

    public IReadOnlyList<HostJoystickInfo> GetAvailableJoysticks()
    {
        EnsureSdlInitialized();

        var joysticks = new List<HostJoystickInfo>();

        int numJoysticks = SDL.SDL_NumJoysticks();

        for (int i = 0; i < numJoysticks; i++)
        {
            string name = SDL.SDL_JoystickNameForIndex(i) ?? $"Joystick {i}";

            joysticks.Add(new HostJoystickInfo
            {
                Id = $"sdl_{i}",
                Name = name,
                DeviceIndex = i,
                AxisCount = 0,  // Will be determined when opened
                ButtonCount = 0
            });
        }

        // Always add "None" option
        joysticks.Add(HostJoystickInfo.CreateNull());

        return joysticks;
    }

    public IHostJoystickDevice? OpenJoystick(int deviceIndex)
    {
        if (deviceIndex < 0)
            return null;

        EnsureSdlInitialized();

        IntPtr joystick = SDL.SDL_JoystickOpen(deviceIndex);
        if (joystick == IntPtr.Zero)
        {
            // Failed to open joystick
            return null;
        }

        try
        {
            return new Sdl2JoystickDevice(joystick, deviceIndex);
        }
        catch
        {
            SDL.SDL_JoystickClose(joystick);
            throw;
        }
    }
}

/// <summary>
/// SDL2 joystick device implementation
/// </summary>
internal sealed class Sdl2JoystickDevice : IHostJoystickDevice
{
    private const short AxisCenter = 0;
    private const short AxisMax = 32767;
    private const short AxisMin = -32768;

    private IntPtr _joystick;
    private readonly int _deviceIndex;
    private readonly int _numAxes;
    private readonly int _numButtons;
    private bool _disposed;

    public HostJoystickInfo Info { get; }

    public Sdl2JoystickDevice(IntPtr joystick, int deviceIndex)
    {
        _joystick = joystick;
        _deviceIndex = deviceIndex;
        _numAxes = SDL.SDL_JoystickNumAxes(joystick);
        _numButtons = SDL.SDL_JoystickNumButtons(joystick);

        string name = SDL.SDL_JoystickName(joystick) ?? $"Joystick {deviceIndex}";

        Info = new HostJoystickInfo
        {
            Id = $"sdl_{deviceIndex}",
            Name = name,
            DeviceIndex = deviceIndex,
            AxisCount = _numAxes,
            ButtonCount = _numButtons
        };
    }

    public void Update()
    {
        if (_disposed)
            return;

        // SDL2 joystick state is automatically updated by SDL_PumpEvents()
        // which is typically called by the main event loop.
        // We'll call it here to ensure state is current.
        SDL.SDL_JoystickUpdate();
    }

    public void GetState(HostJoystickState state)
    {
        if (_disposed)
        {
            state.Reset();
            return;
        }

        // Read axes (map up to 6 axes to X, Y, Z, R, U, V)
        state.X = GetAxisValue(0);
        state.Y = GetAxisValue(1);
        state.Z = GetAxisValue(2);
        state.R = GetAxisValue(3);
        state.U = GetAxisValue(4);
        state.V = GetAxisValue(5);

        // Read buttons (up to 16)
        for (int i = 0; i < Math.Min(16, _numButtons); i++)
        {
            state.Buttons[i] = SDL.SDL_JoystickGetButton(_joystick, i) != 0;
        }
    }

    public bool GetChannelState(HostJoystickChannel channel, int threshold)
    {
        if (_disposed)
            return false;

        // Convert threshold (0-100) to axis threshold (10 to 160 for 0-100 range)
        // This matches the original formula: threshold = 10 + in_threshold * 150 / 100
        int axisThreshold = 10 + threshold * 150 / 100;
        short axisThresholdShort = (short)(axisThreshold * 32767 / 100);

        switch (channel)
        {
            case HostJoystickChannel.Undefined:
                return false;

            // Axis channels
            case HostJoystickChannel.XP:
                return GetAxisValue(0) > axisThresholdShort;
            case HostJoystickChannel.XM:
                return GetAxisValue(0) < -axisThresholdShort;
            case HostJoystickChannel.YP:
                return GetAxisValue(1) > axisThresholdShort;
            case HostJoystickChannel.YM:
                return GetAxisValue(1) < -axisThresholdShort;
            case HostJoystickChannel.ZP:
                return GetAxisValue(2) > axisThresholdShort;
            case HostJoystickChannel.ZM:
                return GetAxisValue(2) < -axisThresholdShort;
            case HostJoystickChannel.RP:
                return GetAxisValue(3) > axisThresholdShort;
            case HostJoystickChannel.RM:
                return GetAxisValue(3) < -axisThresholdShort;
            case HostJoystickChannel.UP:
                return GetAxisValue(4) > axisThresholdShort;
            case HostJoystickChannel.UM:
                return GetAxisValue(4) < -axisThresholdShort;
            case HostJoystickChannel.VP:
                return GetAxisValue(5) > axisThresholdShort;
            case HostJoystickChannel.VM:
                return GetAxisValue(5) < -axisThresholdShort;

            // Button channels
            case HostJoystickChannel.Button1:
                return GetButtonValue(0);
            case HostJoystickChannel.Button2:
                return GetButtonValue(1);
            case HostJoystickChannel.Button3:
                return GetButtonValue(2);
            case HostJoystickChannel.Button4:
                return GetButtonValue(3);
            case HostJoystickChannel.Button5:
                return GetButtonValue(4);
            case HostJoystickChannel.Button6:
                return GetButtonValue(5);
            case HostJoystickChannel.Button7:
                return GetButtonValue(6);
            case HostJoystickChannel.Button8:
                return GetButtonValue(7);
            case HostJoystickChannel.Button9:
                return GetButtonValue(8);
            case HostJoystickChannel.Button10:
                return GetButtonValue(9);
            case HostJoystickChannel.Button11:
                return GetButtonValue(10);
            case HostJoystickChannel.Button12:
                return GetButtonValue(11);
            case HostJoystickChannel.Button13:
                return GetButtonValue(12);
            case HostJoystickChannel.Button14:
                return GetButtonValue(13);
            case HostJoystickChannel.Button15:
                return GetButtonValue(14);
            case HostJoystickChannel.Button16:
                return GetButtonValue(15);

            default:
                return false;
        }
    }

    private short GetAxisValue(int axisIndex)
    {
        if (axisIndex >= _numAxes)
            return AxisCenter;

        return SDL.SDL_JoystickGetAxis(_joystick, axisIndex);
    }

    private bool GetButtonValue(int buttonIndex)
    {
        if (buttonIndex >= _numButtons)
            return false;

        return SDL.SDL_JoystickGetButton(_joystick, buttonIndex) != 0;
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        if (_joystick != IntPtr.Zero)
        {
            SDL.SDL_JoystickClose(_joystick);
            _joystick = IntPtr.Zero;
        }

        _disposed = true;
    }
}
