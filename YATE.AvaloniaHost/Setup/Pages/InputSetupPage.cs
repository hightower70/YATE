using System;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using YATE.AvaloniaHost.Configuration;
using YATE.AvaloniaHost.Platform;
using YATE.AvaloniaHost.ViewModels;
using YATE.AvaloniaExpansion;
using YATE.Core.Platform;

namespace YATE.AvaloniaHost.Setup.Pages;

public sealed partial class InputSetupPage : AvaloniaSetupPageBase
{
    private readonly AvaloniaWindowPlacementSettings _settings;
    private readonly IHostJoystickInput _joystickInput;
    private IHostJoystickDevice? _joystick1Device;
    private IHostJoystickDevice? _joystick2Device;
    private CancellationTokenSource? _updateCancellation;
    private Task? _updateTask;
    private InputSetupViewModel? _viewModel;

    public InputSetupPage()
    {
        _settings = new AvaloniaWindowPlacementSettings(AvaloniaSettingsPathProvider.GetConfigFileName());
        // SDL2 implementation is wrapped by the host joystick abstraction.
        _joystickInput = new Sdl2JoystickInput();
        InitializeComponent();
    }

    public override void OnSetupPageActivating(AvaloniaSetupPageContext context)
    {
        if (DataContext is not InputSetupViewModel)
        {
            var inputConfig = _settings.LoadInputConfiguration();
            var viewModel = CreateViewModel(inputConfig);
            _viewModel = viewModel;
            _viewModel.PropertyChanged += OnViewModelPropertyChanged;
            DataContext = viewModel;

            // Start joystick update loop for live feedback
            StartJoystickUpdate();
        }
    }

    public override void OnSetupPageDeactivating(AvaloniaSetupPageContext context)
    {
        // Stop joystick update loop
        StopJoystickUpdate();

        // Close joystick devices
        ResetJoystickDevice(1, null);
        ResetJoystickDevice(2, null);

        if (_viewModel != null)
        {
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
            _viewModel = null;
        }

        if (context.CommitChanges && DataContext is InputSetupViewModel viewModel)
        {
            var joystick1Settings = CreateJoystickSettings(
                viewModel.Joystick1Controller,
                viewModel.Joystick1LeftChannel, viewModel.Joystick1LeftThreshold,
                viewModel.Joystick1RightChannel, viewModel.Joystick1RightThreshold,
                viewModel.Joystick1UpChannel, viewModel.Joystick1UpThreshold,
                viewModel.Joystick1DownChannel, viewModel.Joystick1DownThreshold,
                viewModel.Joystick1FireChannel, viewModel.Joystick1FireThreshold,
                viewModel.Joystick1AccelerationChannel, viewModel.Joystick1AccelerationThreshold);

            var joystick2Settings = CreateJoystickSettings(
                viewModel.Joystick2Controller,
                viewModel.Joystick2LeftChannel, viewModel.Joystick2LeftThreshold,
                viewModel.Joystick2RightChannel, viewModel.Joystick2RightThreshold,
                viewModel.Joystick2UpChannel, viewModel.Joystick2UpThreshold,
                viewModel.Joystick2DownChannel, viewModel.Joystick2DownThreshold,
                viewModel.Joystick2FireChannel, viewModel.Joystick2FireThreshold,
                viewModel.Joystick2AccelerationChannel, viewModel.Joystick2AccelerationThreshold);

            _settings.SaveInputConfiguration(
                viewModel.KeyboardMapping?.Id ?? KeyMapStore.CharactersId,
                joystick1Settings,
                joystick2Settings);
        }
    }

    private InputSetupViewModel CreateViewModel(AvaloniaInputConfigurationSettings config)
    {
        var availableJoysticks = _joystickInput.GetAvailableJoysticks()
            .Select(ji => new JoystickDeviceInfo
            {
                Id = ji.Id,
                Name = ji.Name,
                DeviceIndex = ji.DeviceIndex
            })
            .ToList();

        KeyMapChoice[] keyMaps = new KeyMapStore().GetIds().Select(id => new KeyMapChoice(id, KeyMapStore.GetName(id))).ToArray();
        var viewModel = new InputSetupViewModel
        {
            KeyboardMappings = keyMaps,
            KeyboardMapping = keyMaps.FirstOrDefault(map => map.Id == config.KeyboardMapping) ?? keyMaps[0],
            InstalledJoysticks = availableJoysticks
        };

        // Load Joystick 1 settings
        if (config.Joystick1.HasValue)
        {
            var js1 = config.Joystick1.Value;
            viewModel.Joystick1Controller = availableJoysticks.FirstOrDefault(j => j.Id == js1.DeviceId);
            viewModel.Joystick1LeftChannel = (HostJoystickChannel)js1.LeftChannel;
            viewModel.Joystick1LeftThreshold = js1.LeftThreshold;
            viewModel.Joystick1RightChannel = (HostJoystickChannel)js1.RightChannel;
            viewModel.Joystick1RightThreshold = js1.RightThreshold;
            viewModel.Joystick1UpChannel = (HostJoystickChannel)js1.UpChannel;
            viewModel.Joystick1UpThreshold = js1.UpThreshold;
            viewModel.Joystick1DownChannel = (HostJoystickChannel)js1.DownChannel;
            viewModel.Joystick1DownThreshold = js1.DownThreshold;
            viewModel.Joystick1FireChannel = (HostJoystickChannel)js1.FireChannel;
            viewModel.Joystick1FireThreshold = js1.FireThreshold;
            viewModel.Joystick1AccelerationChannel = (HostJoystickChannel)js1.AccelerationChannel;
            viewModel.Joystick1AccelerationThreshold = js1.AccelerationThreshold;

            ResetJoystickDevice(1, viewModel.Joystick1Controller);
        }

        // Load Joystick 2 settings
        if (config.Joystick2.HasValue)
        {
            var js2 = config.Joystick2.Value;
            viewModel.Joystick2Controller = availableJoysticks.FirstOrDefault(j => j.Id == js2.DeviceId);
            viewModel.Joystick2LeftChannel = (HostJoystickChannel)js2.LeftChannel;
            viewModel.Joystick2LeftThreshold = js2.LeftThreshold;
            viewModel.Joystick2RightChannel = (HostJoystickChannel)js2.RightChannel;
            viewModel.Joystick2RightThreshold = js2.RightThreshold;
            viewModel.Joystick2UpChannel = (HostJoystickChannel)js2.UpChannel;
            viewModel.Joystick2UpThreshold = js2.UpThreshold;
            viewModel.Joystick2DownChannel = (HostJoystickChannel)js2.DownChannel;
            viewModel.Joystick2DownThreshold = js2.DownThreshold;
            viewModel.Joystick2FireChannel = (HostJoystickChannel)js2.FireChannel;
            viewModel.Joystick2FireThreshold = js2.FireThreshold;
            viewModel.Joystick2AccelerationChannel = (HostJoystickChannel)js2.AccelerationChannel;
            viewModel.Joystick2AccelerationThreshold = js2.AccelerationThreshold;

            ResetJoystickDevice(2, viewModel.Joystick2Controller);
        }

        return viewModel;
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is not InputSetupViewModel viewModel)
        {
            return;
        }

        if (e.PropertyName == nameof(InputSetupViewModel.Joystick1Controller))
        {
            ResetJoystickDevice(1, viewModel.Joystick1Controller);
        }
        else if (e.PropertyName == nameof(InputSetupViewModel.Joystick2Controller))
        {
            ResetJoystickDevice(2, viewModel.Joystick2Controller);
        }
    }

    private void ResetJoystickDevice(int joystickNumber, JoystickDeviceInfo? controller)
    {
        if (joystickNumber == 1)
        {
            _joystick1Device?.Dispose();
            _joystick1Device = OpenJoystick(controller);
            return;
        }

        _joystick2Device?.Dispose();
        _joystick2Device = OpenJoystick(controller);
    }

    private IHostJoystickDevice? OpenJoystick(JoystickDeviceInfo? controller)
    {
        if (controller?.DeviceIndex is not int deviceIndex || deviceIndex < 0)
        {
            return null;
        }

        return _joystickInput.OpenJoystick(deviceIndex);
    }

    private static AvaloniaJoystickSettings CreateJoystickSettings(
        JoystickDeviceInfo? controller,
        HostJoystickChannel leftChannel, int leftThreshold,
        HostJoystickChannel rightChannel, int rightThreshold,
        HostJoystickChannel upChannel, int upThreshold,
        HostJoystickChannel downChannel, int downThreshold,
        HostJoystickChannel fireChannel, int fireThreshold,
        HostJoystickChannel accelChannel, int accelThreshold)
    {
        return new AvaloniaJoystickSettings(
            controller?.Id ?? "none",
            controller?.DeviceIndex ?? -1,
            (int)leftChannel, leftThreshold,
            (int)rightChannel, rightThreshold,
            (int)upChannel, upThreshold,
            (int)downChannel, downThreshold,
            (int)fireChannel, fireThreshold,
            (int)accelChannel, accelThreshold);
    }

    private void StartJoystickUpdate()
    {
        _updateCancellation = new CancellationTokenSource();
        _updateTask = Task.Run(async () =>
        {
            while (!_updateCancellation.Token.IsCancellationRequested)
            {
                Avalonia.Threading.Dispatcher.UIThread.Post(UpdateJoystickFeedback);
                await Task.Delay(50, _updateCancellation.Token); // 20 Hz update rate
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
            // Ignore cancellation exceptions from the update loop.
        }
        _updateCancellation?.Dispose();
        _updateCancellation = null;
        _updateTask = null;
    }

    private void UpdateJoystickFeedback()
    {
        if (DataContext is not InputSetupViewModel viewModel)
            return;

        // Update Joystick 1
        if (_joystick1Device != null)
        {
            _joystick1Device.Update();
            viewModel.Joystick1Left = _joystick1Device.GetChannelState(viewModel.Joystick1LeftChannel, viewModel.Joystick1LeftThreshold);
            viewModel.Joystick1Right = _joystick1Device.GetChannelState(viewModel.Joystick1RightChannel, viewModel.Joystick1RightThreshold);
            viewModel.Joystick1Up = _joystick1Device.GetChannelState(viewModel.Joystick1UpChannel, viewModel.Joystick1UpThreshold);
            viewModel.Joystick1Down = _joystick1Device.GetChannelState(viewModel.Joystick1DownChannel, viewModel.Joystick1DownThreshold);
            viewModel.Joystick1Fire = _joystick1Device.GetChannelState(viewModel.Joystick1FireChannel, viewModel.Joystick1FireThreshold);
            viewModel.Joystick1Acceleration = _joystick1Device.GetChannelState(viewModel.Joystick1AccelerationChannel, viewModel.Joystick1AccelerationThreshold);
        }

        // Update Joystick 2
        if (_joystick2Device != null)
        {
            _joystick2Device.Update();
            viewModel.Joystick2Left = _joystick2Device.GetChannelState(viewModel.Joystick2LeftChannel, viewModel.Joystick2LeftThreshold);
            viewModel.Joystick2Right = _joystick2Device.GetChannelState(viewModel.Joystick2RightChannel, viewModel.Joystick2RightThreshold);
            viewModel.Joystick2Up = _joystick2Device.GetChannelState(viewModel.Joystick2UpChannel, viewModel.Joystick2UpThreshold);
            viewModel.Joystick2Down = _joystick2Device.GetChannelState(viewModel.Joystick2DownChannel, viewModel.Joystick2DownThreshold);
            viewModel.Joystick2Fire = _joystick2Device.GetChannelState(viewModel.Joystick2FireChannel, viewModel.Joystick2FireThreshold);
            viewModel.Joystick2Acceleration = _joystick2Device.GetChannelState(viewModel.Joystick2AccelerationChannel, viewModel.Joystick2AccelerationThreshold);
        }
    }
}

