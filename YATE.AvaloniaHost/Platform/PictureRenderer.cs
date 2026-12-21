using System;
using SkiaSharp;

namespace YATE.AvaloniaHost.Platform;

/// <summary>Draws the picture of the TVC with the pixel shaders of the graphics card, or in a simpler way without one.</summary>
public static class PictureRenderer
{
    // Both shaders get the picture with linear filtering, the frame before it and the newer one's share for blending,
    // the size of the display, the pixels of the screen per unit of that size, and strengths from 0 to 1. The frames
    // are mixed in light, which goes with the square of the colour values. A TV's picture has more samples than pixels
    // across: pictureSize counts the pixels, samples how many samples a pixel has.
    private const string Inputs = """
        uniform shader picture;
        uniform shader previous;
        uniform float share;
        uniform float samples;
        uniform float2 pictureSize;
        uniform float2 size;
        uniform float2 scale;

        float3 light(float2 p) {
            float2 at = float2(p.x * samples, p.y);
            float3 newer = picture.eval(at).rgb;
            float3 older = previous.eval(at).rgb;
            return mix(older * older, newer * newer, share);
        }
        """;

    /// <summary>Pixels with sharp edges at any size, and an even share of the dark half lines in every row of the screen.</summary>
    private const string FlatCode = Inputs + """
        uniform float scanLines;

        float darkUpTo(float y) { return floor(y) * 0.5 + max(fract(y) - 0.5, 0.0); }

        half4 main(float2 position) {
            float2 pixel = pictureSize / (size * scale);
            float2 p = position * pictureSize / size;
            float2 edge = floor(p + 0.5);
            half3 color = half3(sqrt(light(edge + clamp((p - edge) / pixel, -0.5, 0.5))));
            float dark = (darkUpTo(p.y + pixel.y / 2.0) - darkUpTo(p.y - pixel.y / 2.0)) / pixel.y;
            return half4(color * half(1.0 - scanLines * dark), 1.0);
        }
        """;

    /// <summary>
    /// A beam that is wider where it is brighter, light scattered in the glass, stripes of the three colours, and a curved
    /// screen. Light adds up in squares of the colour values.
    /// </summary>
    private const string CrtCode = Inputs + """
        uniform float scanLines;
        uniform float glow;
        uniform float stripes;
        uniform float curve;

        float3 beam(float x, float line, float y) {
            float3 color = light(float2(x - 0.3, line + 0.5)) * 0.5 + light(float2(x + 0.3, line + 0.5)) * 0.5;
            float width = mix(0.7, 0.16, scanLines) + 0.07 * dot(color, float3(0.3, 0.59, 0.11));
            float away = (y - line - 0.5) / width;
            return color * exp(-0.5 * away * away) / (width * 2.507);
        }

        float3 ring(float2 p, float radius) {
            float a = radius;
            float b = radius * 0.7;
            return light(p + float2(a, 0.0)) + light(p - float2(a, 0.0)) + light(p + float2(0.0, a / 2.0)) + light(p - float2(0.0, a / 2.0))
                + light(p + float2(b, b / 2.0)) + light(p + float2(-b, b / 2.0)) + light(p + float2(b, -b / 2.0)) + light(p - float2(b, b / 2.0));
        }

        half4 main(float2 position) {
            float2 c = position / size * 2.0 - 1.0;
            c *= 1.0 + c.yx * c.yx * curve * float2(0.06, 0.08);
            float2 inside = clamp((1.0 - abs(c)) * size * scale / 2.0 + 0.5, 0.0, 1.0);
            float2 p = (c * 0.5 + 0.5) * pictureSize;

            float line = floor(p.y);
            float3 color = beam(p.x, line, p.y) + beam(p.x, line - 1.0, p.y) + beam(p.x, line + 1.0, p.y);
            color += glow * 0.35 * (ring(p, 3.0) * 0.6 + ring(p, 8.0) * 0.4) / 8.0;

            float3 stripe = mod(floor(position.x * scale.x / max(1.0, floor(size.y * scale.y / 1000.0))) + float3(0.0, 2.0, 1.0), 3.0);
            color *= (1.0 - stripes * 0.7 * min(stripe, 1.0)) / (1.0 - stripes * 0.35);
            color *= 1.0 - curve * 0.25 * dot(c * c, c * c);

            return half4(half3(sqrt(min(color, 1.0)) * inside.x * inside.y), 1.0);
        }
        """;

    private static readonly SKSamplingOptions s_linear = new(SKFilterMode.Linear);
    private static readonly Lazy<SKRuntimeEffect?> s_flat = new(() => Compile(FlatCode));
    private static readonly Lazy<SKRuntimeEffect?> s_crt = new(() => Compile(CrtCode));

    /// <param name="scale">Pixels of the screen for one unit of the size.</param>
    /// <param name="useShaders">False without a graphics card: the shaders would take too long.</param>
    /// <param name="previous">The frame before, to mix with the picture; <paramref name="share"/> is the picture's part.</param>
    /// <param name="samples">Samples a pixel across: <see cref="TvSignal.SamplesPerPixel"/> for a TV's decoded picture.</param>
    public static void Draw(SKCanvas canvas, SKImage picture, SKSize size, SKSize scale, PictureSettings settings, bool useShaders,
        SKImage? previous = null, float share = 1, int samples = 1)
    {
        bool isCrt = settings.Style == PictureStyle.Crt || settings.IsTv;
        SKRuntimeEffect? effect = !useShaders ? null : isCrt ? s_crt.Value : s_flat.Value;
        if (effect is null)
        {
            DrawSimple(canvas, picture, size, settings, previous, share);
            return;
        }

        SKShaderTileMode outside = isCrt ? SKShaderTileMode.Decal : SKShaderTileMode.Clamp;
        using SKShader pixels = picture.ToShader(outside, outside, s_linear);
        using SKShader older = (previous ?? picture).ToShader(outside, outside, s_linear);
        using var uniforms = new SKRuntimeEffectUniforms(effect)
        {
            ["pictureSize"] = new[] { (float)picture.Width / samples, picture.Height },
            ["samples"] = (float)samples,
            ["size"] = new[] { size.Width, size.Height },
            ["scale"] = new[] { scale.Width, scale.Height },
            ["scanLines"] = GetScanLines(settings) / 100f,
            ["share"] = previous is null ? 1f : share
        };
        if (isCrt)
        {
            uniforms["glow"] = settings.Glow / 100f;
            uniforms["stripes"] = settings.Style == PictureStyle.BlackAndWhiteTv ? 0f : settings.Stripes / 100f;
            uniforms["curve"] = settings.Curve / 100f;
        }

        using var children = new SKRuntimeEffectChildren(effect) { ["picture"] = pixels, ["previous"] = older };
        using SKShader shader = effect.ToShader(uniforms, children);
        using var paint = new SKPaint { Shader = shader };
        canvas.DrawRect(0, 0, size.Width, size.Height, paint);
    }

    /// <summary>The compiler's message, or null if both shaders are fine.</summary>
    public static string? FindError()
    {
        foreach (string code in new[] { FlatCode, CrtCode })
        {
            using SKRuntimeEffect? effect = SKRuntimeEffect.CreateShader(code, out string? error);
            if (effect is null)
            {
                return error;
            }
        }

        return TvSignal.FindError();
    }

    private static void DrawSimple(SKCanvas canvas, SKImage picture, SKSize size, PictureSettings settings, SKImage? previous, float share)
    {
        var area = new SKRect(0, 0, size.Width, size.Height);
        var nearest = new SKSamplingOptions(SKFilterMode.Nearest);
        // Without the signal path a black and white TV shows the brightness.
        using SKColorFilter? grey = settings.Style == PictureStyle.BlackAndWhiteTv
            ? SKColorFilter.CreateColorMatrix([0.299f, 0.587f, 0.114f, 0, 0, 0.299f, 0.587f, 0.114f, 0, 0, 0.299f, 0.587f, 0.114f, 0, 0, 0, 0, 0, 1, 0])
            : null;
        using var plain = new SKPaint { ColorFilter = grey };
        if (previous is null || share >= 1)
        {
            canvas.DrawImage(picture, area, nearest, plain);
        }
        else
        {
            canvas.DrawImage(previous, area, nearest, plain);
            using var mixed = new SKPaint { Color = SKColors.White.WithAlpha((byte)Math.Round(share * 255)), ColorFilter = grey };
            canvas.DrawImage(picture, area, nearest, mixed);
        }

        int strength = GetScanLines(settings);
        if (strength == 0)
        {
            return;
        }

        using var paint = new SKPaint { Color = new SKColor(0, 0, 0, (byte)(strength * 255 / 100)) };
        float height = size.Height / picture.Height;
        for (int line = 0; line < picture.Height; line++)
        {
            canvas.DrawRect(0, (line + 0.5f) * height, size.Width, height / 2, paint);
        }
    }

    private static int GetScanLines(PictureSettings settings) => settings.Style switch
    {
        PictureStyle.Sharp => 0,
        PictureStyle.ScanLines => settings.ScanLines,
        _ => settings.CrtScanLines
    };

    private static SKRuntimeEffect? Compile(string code) => SKRuntimeEffect.CreateShader(code, out _);
}
