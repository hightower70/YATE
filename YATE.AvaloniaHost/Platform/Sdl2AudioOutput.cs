using System;
using System.Runtime.InteropServices;
using SDL2;
using YATE.Core.Platform;

namespace YATE.AvaloniaHost.Platform;

internal sealed class Sdl2AudioOutput : IHostAudioOutput
{
    private readonly int _sampleRate;
    private readonly int _channelCount;
    private readonly int _bufferSampleFrames;
    private readonly string _deviceName;
    private readonly object _sync = new();
    private SDL.SDL_AudioCallback? _audioCallback;
    private HostAudioRenderCallback? _renderCallback;
    private short[] _callbackBuffer = Array.Empty<short>();
    private uint _deviceId;
    private bool _audioInitialized;

    public Sdl2AudioOutput(string deviceName, int sampleRate, int channelCount, int bufferSampleFrames)
    {
        _deviceName = deviceName;
        _sampleRate = sampleRate;
        _channelCount = channelCount;
        _bufferSampleFrames = bufferSampleFrames;
    }

    public void Start(HostAudioRenderCallback callback)
    {
        Stop();

        if (SDL.SDL_InitSubSystem(SDL.SDL_INIT_AUDIO) != 0)
        {
            throw new InvalidOperationException($"Unable to initialize SDL audio: {SDL.SDL_GetError()}");
        }

        _audioInitialized = true;
        _renderCallback = callback;
        _audioCallback = OnAudioCallback;

        var desired = new SDL.SDL_AudioSpec
        {
            freq = _sampleRate,
            format = SDL.AUDIO_S16SYS,
            channels = (byte)_channelCount,
            samples = (ushort)_bufferSampleFrames,
            callback = _audioCallback,
            userdata = IntPtr.Zero
        };

        string deviceName = ResolveDeviceName(_deviceName);
        _deviceId = SDL.SDL_OpenAudioDevice(deviceName, 0, ref desired, out SDL.SDL_AudioSpec obtained, 0);
        if (_deviceId == 0)
        {
            Stop();
            throw new InvalidOperationException($"Unable to open SDL audio device '{deviceName}': {SDL.SDL_GetError()}");
        }

        _callbackBuffer = new short[Math.Max(obtained.samples, desired.samples) * Math.Max(obtained.channels, desired.channels)];
        SDL.SDL_PauseAudioDevice(_deviceId, 0);
    }

    public void Stop()
    {
        if (_deviceId != 0)
        {
            SDL.SDL_PauseAudioDevice(_deviceId, 1);
            SDL.SDL_CloseAudioDevice(_deviceId);
            _deviceId = 0;
        }

        _renderCallback = null;
        _audioCallback = null;
        _callbackBuffer = Array.Empty<short>();

        if (_audioInitialized)
        {
            SDL.SDL_QuitSubSystem(SDL.SDL_INIT_AUDIO);
            _audioInitialized = false;
        }
    }

    public void Dispose()
    {
        Stop();
    }

    private void OnAudioCallback(IntPtr userdata, IntPtr stream, int lengthInBytes)
    {
        int requestedSamples = lengthInBytes / sizeof(short);
        int sampleFrames = requestedSamples / _channelCount;
        HostAudioRenderCallback? callback = _renderCallback;

        lock (_sync)
        {
            if (_callbackBuffer.Length < requestedSamples)
            {
                Array.Resize(ref _callbackBuffer, requestedSamples);
            }

            if (callback is null)
            {
                Array.Clear(_callbackBuffer, 0, requestedSamples);
            }
            else
            {
                callback(_callbackBuffer, sampleFrames);
            }

            Marshal.Copy(_callbackBuffer, 0, stream, requestedSamples);
        }
    }

    private static string ResolveDeviceName(string configuredDeviceName)
    {
        if (!string.IsNullOrWhiteSpace(configuredDeviceName))
        {
            return configuredDeviceName;
        }

        string[] devices = Sdl2AudioDeviceCatalog.GetOutputDeviceNames();
        if (devices.Length == 0)
        {
            throw new InvalidOperationException("SDL did not report any audio output devices.");
        }

        return devices[0];
    }
}
