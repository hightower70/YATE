///////////////////////////////////////////////////////////////////////////////
// Copyright (c) 2025 YATE Emulator Project. All rights reserved.
//
// This library is free software; you can redistribute it and/or modify it 
// under the terms of the GNU Lesser General Public License as published
// by the Free Software Foundation; either version 2.1 of the License, 
// or (at your option) any later version.
///////////////////////////////////////////////////////////////////////////////

namespace YATE.Core.Platform;

/// <summary>
/// Joystick channel types for mapping physical inputs to TVC functions
/// </summary>
public enum HostJoystickChannel
{
    Undefined,

    // Axis directions (positive/negative)
    XP,  // X+
    XM,  // X-
    YP,  // Y+
    YM,  // Y-
    ZP,  // Z+
    ZM,  // Z-
    RP,  // R+ (rotation axis)
    RM,  // R-
    UP,  // U+ (additional axis)
    UM,  // U-
    VP,  // V+ (additional axis)
    VM,  // V-

    // Button inputs
    Button1,
    Button2,
    Button3,
    Button4,
    Button5,
    Button6,
    Button7,
    Button8,
    Button9,
    Button10,
    Button11,
    Button12,
    Button13,
    Button14,
    Button15,
    Button16
}

/// <summary>
/// Current state of a joystick device
/// </summary>
public sealed class HostJoystickState
{
    /// <summary>
    /// Axis values (normalized to -32768 to 32767, with 0 as center)
    /// </summary>
    public short X { get; set; }
    public short Y { get; set; }
    public short Z { get; set; }
    public short R { get; set; }
    public short U { get; set; }
    public short V { get; set; }

    /// <summary>
    /// Button states (true = pressed)
    /// </summary>
    public bool[] Buttons { get; } = new bool[16];

    public void Reset()
    {
        X = Y = Z = R = U = V = 0;
        Array.Fill(Buttons, false);
    }
}

/// <summary>
/// Information about an available joystick device
/// </summary>
public sealed class HostJoystickInfo
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required int DeviceIndex { get; init; }
    public int AxisCount { get; init; }
    public int ButtonCount { get; init; }

    public static HostJoystickInfo CreateNull() => new()
    {
        Id = "none",
        Name = "None",
        DeviceIndex = -1,
        AxisCount = 0,
        ButtonCount = 0
    };
}

/// <summary>
/// Interface for host platform joystick/game controller input
/// </summary>
public interface IHostJoystickInput
{
    /// <summary>
    /// Get list of available joystick devices
    /// </summary>
    IReadOnlyList<HostJoystickInfo> GetAvailableJoysticks();

    /// <summary>
    /// Open a joystick device for input
    /// </summary>
    /// <param name="deviceIndex">Index from HostJoystickInfo</param>
    /// <returns>Handle to opened device, or null if failed</returns>
    IHostJoystickDevice? OpenJoystick(int deviceIndex);
}

/// <summary>
/// Interface for an opened joystick device
/// </summary>
public interface IHostJoystickDevice : IDisposable
{
    /// <summary>
    /// Device information
    /// </summary>
    HostJoystickInfo Info { get; }

    /// <summary>
    /// Update the device state (poll for new input)
    /// </summary>
    void Update();

    /// <summary>
    /// Get current device state
    /// </summary>
    void GetState(HostJoystickState state);

    /// <summary>
    /// Test a specific channel with threshold
    /// </summary>
    /// <param name="channel">Channel to test</param>
    /// <param name="threshold">Threshold value (0-100)</param>
    /// <returns>True if channel is active</returns>
    bool GetChannelState(HostJoystickChannel channel, int threshold);
}
