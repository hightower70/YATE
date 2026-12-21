using YATE.Core.Platform;

namespace YATE.Tests;

/// <summary>A joystick with all its channels pressed or none.</summary>
internal sealed class FakeJoystick : IHostJoystickInput, IHostJoystickDevice
{
    public bool Pressed { get; set; }
    public HostJoystickInfo Info => HostJoystickInfo.CreateNull();
    public IReadOnlyList<HostJoystickInfo> GetAvailableJoysticks() => [];
    public IHostJoystickDevice OpenJoystick(int deviceIndex) => this;
    public void Update() { }
    public void GetState(HostJoystickState state) { }
    public bool GetChannelState(HostJoystickChannel channel, int threshold) => Pressed;
    public void Dispose() { }
}
