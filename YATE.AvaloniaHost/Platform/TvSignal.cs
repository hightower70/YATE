using System;
using System.Collections.Generic;
using SkiaSharp;

namespace YATE.AvaloniaHost.Platform;

/// <summary>
/// What a TV set makes of the TVC's TV output, as FreeTVC models it. The TVC encodes its pixels (12.5 MHz) into a PAL
/// signal: Y plus U and V on a 4.43361875 MHz subcarrier, V inverted every other line. A colour set demodulates U and V
/// through a narrow low-pass, takes them out of the luma (the chroma trap) and averages each line's colour with the line
/// before (the delay line); a black and white set keeps the subcarrier as fine dots in coloured areas. With the switch at
/// the back on black and white the TVC sends no subcarrier, and both sets show grey. The signal is sampled twice a pixel.
/// </summary>
public static class TvSignal
{
    public const int SamplesPerPixel = 2;

    private const double Subcarrier = 4.43361875e6;
    private const double SamplesPerSecond = 25e6;
    private const int Kept = 4;

    private const string Common = """
        uniform shader picture;
        uniform float framePhase;
        uniform float colour;
        uniform float phaseError;

        const float cyclesPerPixel = 0.3546895;
        const float cyclesPerLine = 0.7516;

        float vSwitch(float line) { return mod(line, 2.0) < 1.0 ? 1.0 : -1.0; }

        float phase(float x, float line) { return 6.2831853 * fract(framePhase + line * cyclesPerLine + x * cyclesPerPixel); }

        // x in pixels from the start of the line
        float composite(float x, float line) {
            float3 rgb = picture.eval(float2(floor(x) + 0.5, line + 0.5)).rgb;
            float y = dot(rgb, float3(0.299, 0.587, 0.114));
            float p = phase(x, line);
            return y + colour * (0.492 * (rgb.b - y) * sin(p) + vSwitch(line) * 0.877 * (rgb.r - y) * cos(p));
        }
        """;

    // U and V demodulated with the set's subcarrier and low-passed, stored as 0.5 + value / 2.
    private const string ChromaCode = Common + """
        uniform float sigma;

        half4 main(float2 position) {
            float line = floor(position.y);
            float x0 = position.x * 0.5;
            float2 sum = float2(0.0);
            float weights = 0.0;
            for (int k = -16; k <= 16; k++) {
                float x = x0 + float(k) * 0.5;
                float w = exp(-0.5 * float(k * k) / (sigma * sigma));
                float p = phase(x, line) + phaseError;
                sum += w * 2.0 * composite(x, line) * float2(sin(p), vSwitch(line) * cos(p));
                weights += w;
            }

            return half4(half2(sum / weights * 0.5 + 0.5), 0.0, 1.0);
        }
        """;

    // The luma through the set's low-pass, after the chroma trap on a colour set, and the colour through the delay line.
    private const string DecodeCode = Common + """
        uniform shader chroma;
        uniform float sigma;
        uniform float trap;
        uniform float delay;
        uniform float saturation;

        float2 uvAt(float i, float line) { return chroma.eval(float2(i + 0.5, line + 0.5)).rg * 2.0 - 1.0; }

        half4 main(float2 position) {
            float line = floor(position.y);
            float i = floor(position.x);
            float x0 = position.x * 0.5;
            float y = 0.0;
            float weights = 0.0;
            for (int k = -8; k <= 8; k++) {
                float x = x0 + float(k) * 0.5;
                float c = composite(x, line);
                if (trap > 0.5) {
                    float2 uv = uvAt(i + float(k), line);
                    float p = phase(x, line) + phaseError;
                    c -= uv.x * sin(p) + vSwitch(line) * uv.y * cos(p);
                }

                float w = exp(-0.5 * float(k * k) / (sigma * sigma));
                y += w * c;
                weights += w;
            }

            y /= weights;
            float2 uv = float2(0.0);
            if (trap > 0.5) {
                uv = uvAt(i, line);
                if (delay > 0.5 && line > 0.5) {
                    uv = 0.5 * (uv + uvAt(i, line - 1.0));
                }

                uv *= saturation;
            }

            float3 rgb = float3(y + 1.13983 * uv.y, y - 0.39465 * uv.x - 0.58060 * uv.y, y + 2.03211 * uv.x);
            return half4(half3(clamp(rgb, 0.0, 1.0)), 1.0);
        }
        """;

    private static readonly Lazy<SKRuntimeEffect?> s_chroma = new(() => SKRuntimeEffect.CreateShader(ChromaCode, out _));
    private static readonly Lazy<SKRuntimeEffect?> s_decode = new(() => SKRuntimeEffect.CreateShader(DecodeCode, out _));
    private static readonly SKSamplingOptions s_nearest = new(SKFilterMode.Nearest);

    // The newest decoded frames: the same frame is drawn at every refresh of the display, and blending draws two.
    private static readonly List<(Key Key, SKImage Image)> s_decoded = [];
    private static GRContext? s_context;

    /// <summary>The compiler's message, or null if both shaders are fine.</summary>
    public static string? FindError()
    {
        foreach (string code in new[] { ChromaCode, DecodeCode })
        {
            using SKRuntimeEffect? effect = SKRuntimeEffect.CreateShader(code, out string? error);
            if (effect is null)
            {
                return error;
            }
        }

        return null;
    }

    /// <summary>The standard deviation of a Gaussian low-pass 3 dB down at the frequency, in samples.</summary>
    public static double Sigma(double megahertz) => Math.Sqrt(Math.Log(2)) / (2 * Math.PI * megahertz * 1e6) * SamplesPerSecond;

    /// <summary>The subcarrier's phase at the frame, in cycles: it runs on through the frames.</summary>
    public static double FramePhase(double machineTime)
    {
        double cycles = machineTime * Subcarrier;
        return cycles - Math.Floor(cycles);
    }

    /// <summary>
    /// The picture as the TV shows it, <see cref="SamplesPerPixel"/> times as wide, or null without a graphics card. The
    /// image stays with this class: do not dispose of it.
    /// </summary>
    /// <param name="frame">Tells the frames apart; the same frame is decoded only once.</param>
    /// <param name="colour">False with the switch at the back on black and white.</param>
    public static SKImage? Decode(GRContext? context, SKImage picture, long frame, double machineTime, PictureSettings settings, bool colour)
    {
        if (context is null)
        {
            return null;
        }

        if (!ReferenceEquals(context, s_context))
        {
            Forget();
            s_context = context;
        }

        bool isColourSet = settings.Style == PictureStyle.PalTv;
        var key = new Key(frame, isColourSet, colour, settings.LumaBandwidth, settings.ChromaBandwidth, settings.Saturation,
            settings.DelayLine, settings.PhaseError);
        foreach ((Key known, SKImage image) in s_decoded)
        {
            if (known == key)
            {
                return image;
            }
        }

        SKImage? decoded = DecodeImage(context, picture, FramePhase(machineTime), settings, colour);
        if (decoded is not null)
        {
            s_decoded.Add((key, decoded));
            if (s_decoded.Count > Kept)
            {
                s_decoded[0].Image.Dispose();
                s_decoded.RemoveAt(0);
            }
        }

        return decoded;
    }

    /// <summary>The picture as the TV shows it, on the graphics card or, without a context, on the processor.</summary>
    /// <param name="phase">The subcarrier's phase at the frame, in cycles.</param>
    public static SKImage? DecodeImage(GRContext? context, SKImage picture, double phase, PictureSettings settings, bool colour)
    {
        if (s_chroma.Value is not { } chromaEffect || s_decode.Value is not { } decodeEffect)
        {
            return null;
        }

        bool isColourSet = settings.Style == PictureStyle.PalTv;
        var info = new SKImageInfo(picture.Width * SamplesPerPixel, picture.Height, SKColorType.Rgba8888, SKAlphaType.Opaque);
        bool trap = isColourSet && colour;
        float framePhase = (float)phase;
        float phaseError = (float)(settings.PhaseError * Math.PI / 180);
        using SKShader pixels = picture.ToShader(SKShaderTileMode.Clamp, SKShaderTileMode.Clamp, s_nearest);

        SKImage? chroma = null;
        if (trap)
        {
            using var uniforms = new SKRuntimeEffectUniforms(chromaEffect)
            {
                ["framePhase"] = framePhase,
                ["colour"] = 1f,
                ["phaseError"] = phaseError,
                ["sigma"] = (float)Sigma(settings.ChromaBandwidth / 10.0)
            };
            chroma = Render(context, info, chromaEffect, uniforms, new SKRuntimeEffectChildren(chromaEffect) { ["picture"] = pixels });
        }

        try
        {
            using SKShader? chromaPixels = chroma?.ToShader(SKShaderTileMode.Clamp, SKShaderTileMode.Clamp, s_nearest);
            using var uniforms = new SKRuntimeEffectUniforms(decodeEffect)
            {
                ["framePhase"] = framePhase,
                ["colour"] = colour ? 1f : 0f,
                ["phaseError"] = phaseError,
                ["sigma"] = (float)Sigma(settings.LumaBandwidth / 10.0),
                ["trap"] = trap && chroma is not null ? 1f : 0f,
                ["delay"] = settings.DelayLine ? 1f : 0f,
                ["saturation"] = settings.Saturation / 100f
            };
            return Render(context, info, decodeEffect, uniforms,
                new SKRuntimeEffectChildren(decodeEffect) { ["picture"] = pixels, ["chroma"] = chromaPixels ?? pixels });
        }
        finally
        {
            chroma?.Dispose();
        }
    }

    private static SKImage? Render(GRContext? context, SKImageInfo info, SKRuntimeEffect effect, SKRuntimeEffectUniforms uniforms,
        SKRuntimeEffectChildren children)
    {
        using (children)
        {
            using SKSurface? surface = context is null ? SKSurface.Create(info) : SKSurface.Create(context, false, info);
            if (surface is null)
            {
                return null;
            }

            using SKShader shader = effect.ToShader(uniforms, children);
            using var paint = new SKPaint { Shader = shader, BlendMode = SKBlendMode.Src };
            surface.Canvas.DrawRect(0, 0, info.Width, info.Height, paint);
            return surface.Snapshot();
        }
    }

    private static void Forget()
    {
        foreach ((_, SKImage image) in s_decoded)
        {
            image.Dispose();
        }

        s_decoded.Clear();
    }

    private readonly record struct Key(long Frame, bool IsColourSet, bool Colour, int Luma, int Chroma, int Saturation, bool DelayLine,
        int PhaseError);
}
