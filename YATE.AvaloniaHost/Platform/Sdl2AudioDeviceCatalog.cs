using System;
using System.Linq;
using SDL2;

namespace YATE.AvaloniaHost.Platform;

internal static class Sdl2AudioDeviceCatalog
{
    public static string[] GetOutputDeviceNames()
    {
        bool wasInitialized = (SDL.SDL_WasInit(SDL.SDL_INIT_AUDIO) & SDL.SDL_INIT_AUDIO) != 0;
        if (SDL.SDL_InitSubSystem(SDL.SDL_INIT_AUDIO) != 0)
        {
            return [];
        }

        try
        {
            int deviceCount = SDL.SDL_GetNumAudioDevices(0);
            if (deviceCount <= 0)
            {
                return [];
            }

            string[] devices = new string[deviceCount];
            for (int i = 0; i < devices.Length; i++)
            {
                devices[i] = SDL.SDL_GetAudioDeviceName(i, 0) ?? string.Empty;
            }

            return devices
                .Where(device => !string.IsNullOrWhiteSpace(device))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(device => device, StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }
        finally
        {
            if (!wasInitialized)
            {
                SDL.SDL_QuitSubSystem(SDL.SDL_INIT_AUDIO);
            }
        }
    }
}
