///////////////////////////////////////////////////////////////////////////////
// Copyright (c) 2025 YATE Emulator Project. All rights reserved.
//
// This library is free software; you can redistribute it and/or modify it 
// under the terms of the GNU Lesser General Public License as published
// by the Free Software Foundation; either version 2.1 of the License, 
// or (at your option) any later version.
///////////////////////////////////////////////////////////////////////////////

using YATE.Core.Platform;

namespace YATE.Core.Emulation;

/// <summary>
/// Settings for a single TVC joystick
/// </summary>
public sealed class PortableTvcJoystickSettings
{
    public string DeviceId { get; set; } = "none";
    public int DeviceIndex { get; set; } = -1;

    public HostJoystickChannel LeftChannel { get; set; } = HostJoystickChannel.Undefined;
    public int LeftThreshold { get; set; } = 50;

    public HostJoystickChannel RightChannel { get; set; } = HostJoystickChannel.Undefined;
    public int RightThreshold { get; set; } = 50;

    public HostJoystickChannel UpChannel { get; set; } = HostJoystickChannel.Undefined;
    public int UpThreshold { get; set; } = 50;

    public HostJoystickChannel DownChannel { get; set; } = HostJoystickChannel.Undefined;
    public int DownThreshold { get; set; } = 50;

    public HostJoystickChannel FireChannel { get; set; } = HostJoystickChannel.Undefined;
    public int FireThreshold { get; set; } = 50;

    public HostJoystickChannel AccelerationChannel { get; set; } = HostJoystickChannel.Undefined;
    public int AccelerationThreshold { get; set; } = 50;
}

/// <summary>
/// Represents a TVC joystick port with configurable channel mapping
/// </summary>
public sealed class PortableTvcJoystick : IDisposable
{
    private IHostJoystickDevice? _device;
    private PortableTvcJoystickSettings _settings = new();

    public PortableTvcJoystickSettings Settings => _settings;

    public bool IsConnected => _device != null;

    /// <summary>
    /// Configure this joystick with new settings and device
    /// </summary>
    public void Configure(PortableTvcJoystickSettings settings, IHostJoystickInput joystickInput)
    {
        _settings = settings ?? new PortableTvcJoystickSettings();

        // Close previous device
        _device?.Dispose();
        _device = null;

        // Open new device if configured
        if (_settings.DeviceIndex >= 0)
        {
            _device = joystickInput.OpenJoystick(_settings.DeviceIndex);
        }
    }

    /// <summary>
    /// Update joystick state (call each frame)
    /// </summary>
    public void Update()
    {
        _device?.Update();
    }

    /// <summary>
    /// Get the state as a TVC joystick byte
    /// Bit layout: 7:Left, 6:Right, 5:-, 4:Accel, 3:Fire, 2:Down, 1:Up, 0:-
    /// Note: bits are inverted (0 = pressed)
    /// </summary>
    public byte GetStateByte()
    {
        if (_device == null)
            return 0xFF; // All released (inverted)

        byte state = 0;

        if (GetDirection(HostJoystickChannel.Undefined, _settings.UpChannel, _settings.UpThreshold))
            state |= 0b00000010;

        if (GetDirection(HostJoystickChannel.Undefined, _settings.DownChannel, _settings.DownThreshold))
            state |= 0b00000100;

        if (GetDirection(HostJoystickChannel.Undefined, _settings.FireChannel, _settings.FireThreshold))
            state |= 0b00001000;

        if (GetDirection(HostJoystickChannel.Undefined, _settings.AccelerationChannel, _settings.AccelerationThreshold))
            state |= 0b00010000;

        if (GetDirection(HostJoystickChannel.Undefined, _settings.RightChannel, _settings.RightThreshold))
            state |= 0b00100000;

        if (GetDirection(HostJoystickChannel.Undefined, _settings.LeftChannel, _settings.LeftThreshold))
            state |= 0b01000000;

        return (byte)~state; // Invert bits (TVC uses 0 for pressed)
    }

    /// <summary>
    /// Get individual direction states for UI feedback
    /// </summary>
    public bool Left => GetDirection(HostJoystickChannel.Undefined, _settings.LeftChannel, _settings.LeftThreshold);
    public bool Right => GetDirection(HostJoystickChannel.Undefined, _settings.RightChannel, _settings.RightThreshold);
    public bool Up => GetDirection(HostJoystickChannel.Undefined, _settings.UpChannel, _settings.UpThreshold);
    public bool Down => GetDirection(HostJoystickChannel.Undefined, _settings.DownChannel, _settings.DownThreshold);
    public bool Fire => GetDirection(HostJoystickChannel.Undefined, _settings.FireChannel, _settings.FireThreshold);
    public bool Acceleration => GetDirection(HostJoystickChannel.Undefined, _settings.AccelerationChannel, _settings.AccelerationThreshold);

    private bool GetDirection(HostJoystickChannel fallback, HostJoystickChannel channel, int threshold)
    {
        if (_device == null)
            return false;

        if (channel == HostJoystickChannel.Undefined)
            channel = fallback;

        if (channel == HostJoystickChannel.Undefined)
            return false;

        return _device.GetChannelState(channel, threshold);
    }

    public void Dispose()
    {
        _device?.Dispose();
        _device = null;
    }
}
