using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using SDL2;

namespace YATE.AvaloniaHost.Platform;

/// <summary>Records the computer's audio input: 16-bit mono samples, handed over on SDL's audio thread.</summary>
internal sealed class Sdl2AudioCapture : IDisposable
{
    private readonly Action<short[], int> _samples;
    private SDL.SDL_AudioCallback? _callback;
    private short[] _buffer = [];
    private uint _deviceId;
    private bool _isInitialized;

    /// <param name="samples">Called with a buffer and how many samples of it are new; it must not keep the buffer.</param>
    public Sdl2AudioCapture(string deviceName, int sampleRate, Action<short[], int> samples)
    {
        _samples = samples;
        if (SDL.SDL_InitSubSystem(SDL.SDL_INIT_AUDIO) != 0)
        {
            throw new InvalidOperationException($"The audio input cannot be used: {SDL.SDL_GetError()}");
        }

        _isInitialized = true;
        _callback = OnSamples;
        var desired = new SDL.SDL_AudioSpec
        {
            freq = sampleRate,
            format = SDL.AUDIO_S16SYS,
            channels = 1,
            samples = 1024,
            callback = _callback
        };

        // Without a name SDL takes the default input. SDL converts to what was asked for.
        _deviceId = SDL.SDL_OpenAudioDevice(string.IsNullOrEmpty(deviceName) ? null : deviceName, 1, ref desired, out _, 0);
        if (_deviceId == 0)
        {
            string error = SDL.SDL_GetError();
            Dispose();
            throw new InvalidOperationException($"The audio input cannot be opened: {error}");
        }

        SDL.SDL_PauseAudioDevice(_deviceId, 0);
    }

    /// <summary>The names of the audio inputs.</summary>
    public static IReadOnlyList<string> GetDeviceNames()
    {
        var names = new List<string>();
        if (SDL.SDL_InitSubSystem(SDL.SDL_INIT_AUDIO) != 0)
        {
            return names;
        }

        int count = SDL.SDL_GetNumAudioDevices(1);
        for (int i = 0; i < count; i++)
        {
            if (SDL.SDL_GetAudioDeviceName(i, 1) is { Length: > 0 } name)
            {
                names.Add(name);
            }
        }

        SDL.SDL_QuitSubSystem(SDL.SDL_INIT_AUDIO);

        return names;
    }

    public void Dispose()
    {
        if (_deviceId != 0)
        {
            SDL.SDL_PauseAudioDevice(_deviceId, 1);
            SDL.SDL_CloseAudioDevice(_deviceId); // waits for a callback that is running
            _deviceId = 0;
        }

        if (_isInitialized)
        {
            SDL.SDL_QuitSubSystem(SDL.SDL_INIT_AUDIO);
            _isInitialized = false;
        }

        _callback = null;
    }

    private void OnSamples(IntPtr userdata, IntPtr stream, int lengthInBytes)
    {
        int count = lengthInBytes / sizeof(short);
        if (_buffer.Length < count)
        {
            _buffer = new short[count];
        }

        Marshal.Copy(stream, _buffer, 0, count);
        _samples(_buffer, count);
    }
}
