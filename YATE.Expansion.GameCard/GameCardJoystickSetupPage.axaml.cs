using System;
using System.ComponentModel;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using YATE.AvaloniaExpansion;
using YATE.Core.Platform;

namespace YATE.Expansion.GameCard;

public partial class GameCardJoystickSetupPage : AvaloniaSetupPageBase
{
    private IHostJoystickInput? _joystickInput;
    private IHostJoystickDevice? _joystick3Device;
    private IHostJoystickDevice? _joystick4Device;
    private GameCardJoystickSetupViewModel? _viewModel;
    private CancellationTokenSource? _updateCancellation;
    private Task? _updateTask;
    private IDictionary<string, string>? _originalSettings;

    public GameCardJoystickSetupPage()
    {
        InitializeComponent();
    }

    public override void OnSetupPageActivating(AvaloniaSetupPageContext context)
    {
        _originalSettings = new Dictionary<string, string>(context.ModuleSettings, StringComparer.OrdinalIgnoreCase);
        _joystickInput = context.HostServices?.JoystickInput;

        if (DataContext is not GameCardJoystickSetupViewModel && _joystickInput is not null)
        {
            var viewModel = GameCardJoystickSetupViewModel.FromSettings(
                context.ModuleSettings,
                _joystickInput.GetAvailableJoysticks());

            _viewModel = viewModel;
            _viewModel.PropertyChanged += OnViewModelPropertyChanged;
            DataContext = viewModel;

            ResetJoystickDevice(3, viewModel.Joystick3Controller);
            ResetJoystickDevice(4, viewModel.Joystick4Controller);
            StartJoystickUpdate();
        }
        else if (DataContext is not GameCardJoystickSetupViewModel)
        {
            var viewModel = GameCardJoystickSetupViewModel.FromSettings(context.ModuleSettings, Array.Empty<HostJoystickInfo>());
            DataContext = viewModel;
            _viewModel = viewModel;
        }
    }

    public override void OnSetupPageDeactivating(AvaloniaSetupPageContext context)
    {
        StopJoystickUpdate();
        ResetJoystickDevice(3, null);
        ResetJoystickDevice(4, null);

        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
            _viewModel = null;
        }

        if (DataContext is GameCardJoystickSetupViewModel viewModel)
        {
            viewModel.Save(context.ModuleSettings);

            if (_originalSettings is not null && HasRestartRelevantSettingsChanged(_originalSettings, context.ModuleSettings))
            {
                context.RestartRequired = true;
            }
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is not GameCardJoystickSetupViewModel viewModel)
        {
            return;
        }

        if (e.PropertyName == nameof(GameCardJoystickSetupViewModel.Joystick3Controller))
        {
            ResetJoystickDevice(3, viewModel.Joystick3Controller);
        }
        else if (e.PropertyName == nameof(GameCardJoystickSetupViewModel.Joystick4Controller))
        {
            ResetJoystickDevice(4, viewModel.Joystick4Controller);
        }
    }

    private void StartJoystickUpdate()
    {
        _updateCancellation = new CancellationTokenSource();
        _updateTask = Task.Run(async () =>
        {
            while (!_updateCancellation.Token.IsCancellationRequested)
            {
                Dispatcher.UIThread.Post(UpdateJoystickFeedback);
                await Task.Delay(50, _updateCancellation.Token);
            }
        }, _updateCancellation.Token);
    }

    private void StopJoystickUpdate()
    {
        _updateCancellation?.Cancel();
        try
        {
            _updateTask?.Wait(TimeSpan.FromSeconds(1));
        }
        catch (AggregateException)
        {
        }

        _updateCancellation?.Dispose();
        _updateCancellation = null;
        _updateTask = null;
    }

    private void ResetJoystickDevice(int joystickNumber, JoystickDeviceInfo? controller)
    {
        if (joystickNumber == 3)
        {
            _joystick3Device?.Dispose();
            _joystick3Device = OpenJoystick(controller);
            return;
        }

        _joystick4Device?.Dispose();
        _joystick4Device = OpenJoystick(controller);
    }

    private IHostJoystickDevice? OpenJoystick(JoystickDeviceInfo? controller)
    {
        if (_joystickInput is null || controller?.DeviceIndex is not int deviceIndex || deviceIndex < 0)
        {
            return null;
        }

        return _joystickInput.OpenJoystick(deviceIndex);
    }

    private void UpdateJoystickFeedback()
    {
        if (_viewModel is null)
        {
            return;
        }

        if (_joystick3Device is not null)
        {
            _joystick3Device.Update();
            _viewModel.Joystick3Left = _joystick3Device.GetChannelState(_viewModel.Joystick3LeftChannel, _viewModel.Joystick3LeftThreshold);
            _viewModel.Joystick3Right = _joystick3Device.GetChannelState(_viewModel.Joystick3RightChannel, _viewModel.Joystick3RightThreshold);
            _viewModel.Joystick3Up = _joystick3Device.GetChannelState(_viewModel.Joystick3UpChannel, _viewModel.Joystick3UpThreshold);
            _viewModel.Joystick3Down = _joystick3Device.GetChannelState(_viewModel.Joystick3DownChannel, _viewModel.Joystick3DownThreshold);
            _viewModel.Joystick3Fire = _joystick3Device.GetChannelState(_viewModel.Joystick3FireChannel, _viewModel.Joystick3FireThreshold);
            _viewModel.Joystick3Acceleration = _joystick3Device.GetChannelState(_viewModel.Joystick3AccelerationChannel, _viewModel.Joystick3AccelerationThreshold);
        }

        if (_joystick4Device is not null)
        {
            _joystick4Device.Update();
            _viewModel.Joystick4Left = _joystick4Device.GetChannelState(_viewModel.Joystick4LeftChannel, _viewModel.Joystick4LeftThreshold);
            _viewModel.Joystick4Right = _joystick4Device.GetChannelState(_viewModel.Joystick4RightChannel, _viewModel.Joystick4RightThreshold);
            _viewModel.Joystick4Up = _joystick4Device.GetChannelState(_viewModel.Joystick4UpChannel, _viewModel.Joystick4UpThreshold);
            _viewModel.Joystick4Down = _joystick4Device.GetChannelState(_viewModel.Joystick4DownChannel, _viewModel.Joystick4DownThreshold);
            _viewModel.Joystick4Fire = _joystick4Device.GetChannelState(_viewModel.Joystick4FireChannel, _viewModel.Joystick4FireThreshold);
            _viewModel.Joystick4Acceleration = _joystick4Device.GetChannelState(_viewModel.Joystick4AccelerationChannel, _viewModel.Joystick4AccelerationThreshold);
        }
    }

    private static bool HasRestartRelevantSettingsChanged(IDictionary<string, string> original, IDictionary<string, string> updated)
    {
        HashSet<string> ignoredKeys =
        [
            GameCardExpansion.Joystick3MouseSensitivityDivisorSettingName,
            GameCardExpansion.Joystick4MouseSensitivityDivisorSettingName
        ];

        foreach (KeyValuePair<string, string> property in original)
        {
            if (ignoredKeys.Contains(property.Key))
            {
                continue;
            }

            if (!updated.TryGetValue(property.Key, out string? updatedValue) ||
                !string.Equals(property.Value, updatedValue, StringComparison.Ordinal))
            {
                return true;
            }
        }

        foreach (KeyValuePair<string, string> property in updated)
        {
            if (ignoredKeys.Contains(property.Key))
            {
                continue;
            }

            if (!original.ContainsKey(property.Key))
            {
                return true;
            }
        }

        return false;
    }
}
