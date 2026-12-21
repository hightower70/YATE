using YATE.Core.Emulation;
using YATE.Core.Platform;

namespace YATE.Automation;

/// <summary>A joystick plugged into one of the TVC's ports that is moved by calls instead of by hand.</summary>
public sealed class VirtualJoystick : IHostJoystickInput, IHostJoystickDevice
{
    private static readonly string[] Names = ["up", "down", "left", "right", "fire", "acceleration"];

    private readonly bool[] _pressed = new bool[Names.Length];

    public HostJoystickInfo Info { get; } = new() { Id = "virtual", Name = "Virtual joystick", DeviceIndex = 0, ButtonCount = Names.Length };

    public void ConnectTo(PortableTvcJoystick port) => port.Configure(
        new PortableTvcJoystickSettings
        {
            DeviceId = Info.Id,
            DeviceIndex = Info.DeviceIndex,
            UpChannel = HostJoystickChannel.Button1,
            DownChannel = HostJoystickChannel.Button2,
            LeftChannel = HostJoystickChannel.Button3,
            RightChannel = HostJoystickChannel.Button4,
            FireChannel = HostJoystickChannel.Button5,
            AccelerationChannel = HostJoystickChannel.Button6,
        },
        this);

    /// <param name="directions">Any of up, down, left, right, fire and acceleration; the others are released.</param>
    /// <exception cref="FormatException">An unknown name.</exception>
    public void Set(IEnumerable<string> directions)
    {
        var pressed = new bool[Names.Length];
        foreach (string direction in directions)
        {
            int index = Array.FindIndex(Names, name => name.Equals(direction, StringComparison.OrdinalIgnoreCase));
            if (index < 0)
            {
                throw new FormatException($"Unknown direction '{direction}'. Use {string.Join(", ", Names)}.");
            }

            pressed[index] = true;
        }

        pressed.CopyTo(_pressed, 0);
    }

    public IReadOnlyList<HostJoystickInfo> GetAvailableJoysticks() => [Info];

    public IHostJoystickDevice OpenJoystick(int deviceIndex) => this;

    public bool GetChannelState(HostJoystickChannel channel, int threshold) =>
        channel >= HostJoystickChannel.Button1 && channel < HostJoystickChannel.Button1 + _pressed.Length &&
        _pressed[channel - HostJoystickChannel.Button1];

    public void GetState(HostJoystickState state) => _pressed.CopyTo(state.Buttons, 0);

    public void Update()
    {
    }

    public void Dispose()
    {
    }
}
