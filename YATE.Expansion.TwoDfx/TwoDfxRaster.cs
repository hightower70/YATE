namespace YATE.Expansion.TwoDfx;

/// <summary>
/// The frame of the 2dfx and the shapes it can draw into it. Ported from the portable 2dfx emulator of Károly Vaczkó
/// (MIT, see LICENSE-2dfx.txt).
/// </summary>
internal sealed class TwoDfxRaster(int width, int height)
{
    /// <summary>A pixel that something was drawn to; the colour is in the low four bits.</summary>
    public const byte Covered = 0x10;

    private const int FarAway = 1_000_000;

    private readonly byte[] _pixels = new byte[width * height];
    private readonly bool[] _seen = new bool[width * height];
    private readonly int[] _queue = new int[width * height];

    public int Width => width;
    public int Height => height;

    // The clip rectangle, with its last column and row.
    public int Left { get; private set; }
    public int Top { get; private set; }
    public int Right { get; private set; } = width - 1;
    public int Bottom { get; private set; } = height - 1;

    public ReadOnlySpan<byte> GetRow(int y) => _pixels.AsSpan(y * width, width);

    public void Clear(byte colour)
    {
        Array.Fill(_pixels, colour);
        ClipToFrame();
    }

    public void ClipToFrame() => Clip(0, 0, width - 1, height - 1);

    public void Clip(int left, int top, int right, int bottom) =>
        (Left, Top, Right, Bottom) = (Math.Max(left, 0), Math.Max(top, 0), Math.Min(right, width - 1), Math.Min(bottom, height - 1));

    public bool IsInside(int x, int y) => x >= Left && x <= Right && y >= Top && y <= Bottom;

    public void Plot(int x, int y, int colour)
    {
        if (IsInside(x, y))
        {
            _pixels[y * width + x] = (byte)(Covered | colour & 15);
        }
    }

    public void FillRectangle(int x0, int y0, int x1, int y1, int colour)
    {
        (x0, x1) = (Math.Max(Math.Min(x0, x1), Left), Math.Min(Math.Max(x0, x1), Right));
        (y0, y1) = (Math.Max(Math.Min(y0, y1), Top), Math.Min(Math.Max(y0, y1), Bottom));
        for (int y = y0; y <= y1 && x0 <= x1; y++)
        {
            _pixels.AsSpan(y * width + x0, x1 - x0 + 1).Fill((byte)(Covered | colour & 15));
        }
    }

    public void DrawRectangle(int x, int y, int w, int h, int stroke, int colour, int? background)
    {
        if (w == 0 || h == 0)
        {
            return;
        }

        int right = x + w - 1;
        int bottom = y + h - 1;
        if (background is { } fill)
        {
            FillRectangle(x, y, right, bottom, fill);
        }

        stroke = Math.Min(stroke, h);
        int vertical = Math.Min(stroke * 2, w);
        FillRectangle(x, y, right, y + stroke - 1, colour);
        FillRectangle(x, bottom - stroke + 1, right, bottom, colour);
        FillRectangle(x, y, x + vertical - 1, bottom, colour);
        FillRectangle(right - vertical + 1, y, right, bottom, colour);
    }

    public void DrawLine(int x0, int y0, int x1, int y1, int colour)
    {
        if (ClipLine(ref x0, ref y0, ref x1, ref y1))
        {
            WalkLine(x0, y0, x1, y1, 1, colour);
        }
    }

    public void DrawLine(int x0, int y0, int x1, int y1, int stroke, int colour)
    {
        if (stroke <= 1)
        {
            DrawLine(x0, y0, x1, y1, colour);
        }
        else
        {
            WalkLine(x0, y0, x1, y1, stroke, colour);
        }
    }

    private void WalkLine(int x0, int y0, int x1, int y1, int stroke, int colour)
    {
        int dx = Math.Abs(x1 - x0);
        int dy = Math.Abs(y1 - y0);
        int stepX = x0 < x1 ? 1 : -1;
        int stepY = y0 < y1 ? 1 : -1;
        int error = dx - dy;
        while (true)
        {
            if (stroke == 1)
            {
                Plot(x0, y0, colour);
            }
            else
            {
                FillRectangle(x0 - (stroke - 1), y0, x0 + stroke, y0 + stroke - 1, colour); // the pixels are twice as high as wide
            }

            if (x0 == x1 && y0 == y1)
            {
                return;
            }

            int doubled = error * 2;
            if (doubled > -dy)
            {
                error -= dy;
                x0 += stepX;
            }

            if (doubled < dx)
            {
                error += dx;
                y0 += stepY;
            }
        }
    }

    /// <summary>Cohen-Sutherland. False when nothing of the line is visible.</summary>
    private bool ClipLine(ref int x0, ref int y0, ref int x1, ref int y1)
    {
        if (Right < Left || Bottom < Top || IsFar(x0) || IsFar(y0) || IsFar(x1) || IsFar(y1))
        {
            return false;
        }

        long ax = x0, ay = y0, bx = x1, by = y1;
        for (int i = 0; i <= 8; i++)
        {
            int a = GetSide(ax, ay);
            int b = GetSide(bx, by);
            if ((a | b) == 0)
            {
                (x0, y0, x1, y1) = ((int)ax, (int)ay, (int)bx, (int)by);
                return true;
            }

            if ((a & b) != 0)
            {
                return false;
            }

            int side = a != 0 ? a : b;
            long x, y;
            if ((side & 12) != 0)
            {
                y = (side & 4) != 0 ? Top : Bottom;
                x = ax + (bx - ax) * (y - ay) / (by - ay);
            }
            else
            {
                x = (side & 1) != 0 ? Left : Right;
                y = ay + (by - ay) * (x - ax) / (bx - ax);
            }

            if (a != 0)
            {
                (ax, ay) = (x, y);
            }
            else
            {
                (bx, by) = (x, y);
            }
        }

        return false;
    }

    private int GetSide(long x, long y) => (x < Left ? 1 : 0) | (x > Right ? 2 : 0) | (y < Top ? 4 : 0) | (y > Bottom ? 8 : 0);

    private static bool IsFar(int value) => value is < -FarAway or > FarAway;

    public void DrawTriangle(int x0, int y0, int x1, int y1, int x2, int y2, int colour)
    {
        DrawLine(x0, y0, x1, y1, colour);
        DrawLine(x1, y1, x2, y2, colour);
        DrawLine(x2, y2, x0, y0, colour);
    }

    public void FillTriangle(int x0, int y0, int x1, int y1, int x2, int y2, int colour)
    {
        if (IsFar(x0) || IsFar(y0) || IsFar(x1) || IsFar(y1) || IsFar(x2) || IsFar(y2))
        {
            return;
        }

        long area = GetEdge(x0, y0, x1, y1, x2, y2);
        if (area == 0)
        {
            return;
        }

        if (area < 0)
        {
            (x1, y1, x2, y2) = (x2, y2, x1, y1);
        }

        int left = Math.Max(Math.Min(x0, Math.Min(x1, x2)), Left);
        int right = Math.Min(Math.Max(x0, Math.Max(x1, x2)), Right);
        int top = Math.Max(Math.Min(y0, Math.Min(y1, y2)), Top);
        int bottom = Math.Min(Math.Max(y0, Math.Max(y1, y2)), Bottom);
        for (int y = top; y <= bottom; y++)
        {
            long e0 = GetEdge(x0, y0, x1, y1, left, y);
            long e1 = GetEdge(x1, y1, x2, y2, left, y);
            long e2 = GetEdge(x2, y2, x0, y0, left, y);
            for (int x = left; x <= right; x++)
            {
                if ((e0 | e1 | e2) >= 0) // none is negative
                {
                    _pixels[y * width + x] = (byte)(Covered | colour & 15);
                }

                e0 += y1 - y0;
                e1 += y2 - y1;
                e2 += y0 - y2;
            }
        }
    }

    private static long GetEdge(long ax, long ay, long bx, long by, long x, long y) => (x - ax) * (by - ay) - (y - ay) * (bx - ax);

    /// <summary>Fills the area of the same colour around a point.</summary>
    public void Flood(int x, int y, int colour)
    {
        byte target = (byte)(Covered | colour & 15);
        if (IsInside(x, y) && _pixels[y * width + x] != target)
        {
            Flood(x, y, 0xff, (_, _) => colour);
        }
    }

    /// <summary>Like the other one, but a pixel that has been drawn to is the same as one that has not.</summary>
    public void Flood(int x, int y, Func<int, int, int> getColour)
    {
        if (IsInside(x, y))
        {
            Flood(x, y, 0x0f, getColour);
        }
    }

    private void Flood(int startX, int startY, byte mask, Func<int, int, int> getColour)
    {
        Array.Clear(_seen);
        int start = startY * width + startX;
        int target = _pixels[start] & mask;
        int head = 0;
        int tail = 0;
        Visit(start);
        while (head < tail)
        {
            int position = _queue[head++];
            int x = position % width;
            int y = position / width;
            if (x > Left)
            {
                Visit(position - 1);
            }

            if (x < Right)
            {
                Visit(position + 1);
            }

            if (y > Top)
            {
                Visit(position - width);
            }

            if (y < Bottom)
            {
                Visit(position + width);
            }

            Plot(x, y, getColour(x, y));
        }

        void Visit(int position)
        {
            if (!_seen[position] && (_pixels[position] & mask) == target)
            {
                _seen[position] = true;
                _queue[tail++] = position;
            }
        }
    }

    public void DrawEllipse(int cx, int cy, int rx, int ry, int stroke, int colour, int? background, bool isFilled)
    {
        int innerX = rx - 2 * stroke;
        int innerY = ry - stroke;
        DrawShape(cx - rx, cy - ry, cx + rx, cy + ry, (x, y) =>
            !IsInEllipse(x, y, cx, cy, rx, ry) ? null
            : isFilled || innerX <= 0 || innerY <= 0 || !IsInEllipse(x, y, cx, cy, innerX, innerY) ? colour
            : background);
    }

    public void DrawRoundRectangle(int x, int y, int w, int h, int rx, int ry, int stroke, int colour, int? background, bool isFilled)
    {
        if (w == 0 || h == 0)
        {
            return;
        }

        rx = Math.Min(rx, w / 2);
        ry = Math.Min(ry, h / 2);
        int innerW = w - 4 * stroke;
        int innerH = h - 2 * stroke;
        int innerRx = Math.Max(rx - 2 * stroke, 0);
        int innerRy = Math.Max(ry - stroke, 0);
        DrawShape(x, y, x + w - 1, y + h - 1, (px, py) =>
            !IsInRoundRectangle(px, py, x, y, w, h, rx, ry) ? null
            : isFilled || innerW <= 0 || innerH <= 0 ||
              !IsInRoundRectangle(px, py, x + 2 * stroke, y + stroke, innerW, innerH, innerRx, innerRy) ? colour
            : background);
    }

    /// <summary>Angles go clockwise from the top, 256 for the whole circle.</summary>
    public void DrawArc(int cx, int cy, int rx, int ry, int start, int end, int stroke, int colour, bool isPie)
    {
        if (start == end)
        {
            return;
        }

        int innerX = rx - 2 * stroke;
        int innerY = ry - stroke;
        DrawShape(cx - rx, cy - ry, cx + rx, cy + ry, (x, y) =>
            IsInEllipse(x, y, cx, cy, rx, ry) && IsInSweep(GetAngle(x, y, cx, cy), start, end) &&
            (isPie || innerX <= 0 || innerY <= 0 || !IsInEllipse(x, y, cx, cy, innerX, innerY)) ? colour : null);
        if (isPie)
        {
            DrawRadius(start);
            DrawRadius(end);
        }

        void DrawRadius(int angle)
        {
            double radians = angle * Math.Tau / 256;
            DrawLine(cx, cy, cx + Round(rx * Math.Sin(radians)), cy - Round(ry * Math.Cos(radians)), colour);
        }
    }

    public static int Round(double value) => (int)Math.Round(value, MidpointRounding.AwayFromZero);

    private void DrawShape(int left, int top, int right, int bottom, Func<int, int, int?> getColour)
    {
        for (int y = Math.Max(top, Top); y <= Math.Min(bottom, Bottom); y++)
        {
            for (int x = Math.Max(left, Left); x <= Math.Min(right, Right); x++)
            {
                if (getColour(x, y) is { } colour)
                {
                    Plot(x, y, colour);
                }
            }
        }
    }

    private static bool IsInEllipse(int x, int y, int cx, int cy, int rx, int ry)
    {
        if (rx <= 0 || ry <= 0)
        {
            return rx == 0 && x == cx && Math.Abs(y - cy) <= ry || ry == 0 && y == cy && Math.Abs(x - cx) <= rx;
        }

        double fx = (double)(x - cx) / rx;
        double fy = (double)(y - cy) / ry;

        return fx * fx + fy * fy <= 1;
    }

    private static bool IsInRoundRectangle(int x, int y, int left, int top, int w, int h, int rx, int ry)
    {
        int right = left + w - 1;
        int bottom = top + h - 1;
        if (x < left || y < top || x > right || y > bottom)
        {
            return false;
        }

        if (rx == 0 || ry == 0)
        {
            return true;
        }

        int cx = x < left + rx ? left + rx : x > right - rx ? right - rx : x;
        int cy = y < top + ry ? top + ry : y > bottom - ry ? bottom - ry : y;

        return IsInEllipse(x, y, cx, cy, rx, ry);
    }

    private static double GetAngle(int x, int y, int cx, int cy)
    {
        double angle = Math.Atan2(x - cx, cy - y);

        return (angle < 0 ? angle + Math.Tau : angle) * 256 / Math.Tau;
    }

    private static bool IsInSweep(double angle, int start, int end) =>
        end > start ? angle >= start && angle <= end : angle >= start || angle <= end;
}
