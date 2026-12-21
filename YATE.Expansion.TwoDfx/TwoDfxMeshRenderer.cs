using System.Buffers.Binary;

namespace YATE.Expansion.TwoDfx;

internal record struct TwoDfxMesh(int Address, int VertexCount, int FaceCount);

/// <summary>Angles are 0 to 1023 for a whole turn.</summary>
internal record struct TwoDfxPose(int X, int Y, int Z, int Roll, int Yaw, int Pitch)
{
    public const int Length = 10;

    public static TwoDfxPose Read(ReadOnlySpan<byte> data)
    {
        uint angles = BinaryPrimitives.ReadUInt32LittleEndian(data[6..]);

        return new TwoDfxPose(
            BinaryPrimitives.ReadInt16LittleEndian(data),
            BinaryPrimitives.ReadInt16LittleEndian(data[2..]),
            BinaryPrimitives.ReadInt16LittleEndian(data[4..]),
            (int)(angles & 1023), (int)(angles >> 10 & 1023), (int)(angles >> 20 & 1023));
    }
}

internal record struct TwoDfxProjection(int FocusX, int FocusY, int Near, int Far)
{
    public static readonly TwoDfxProjection Default = new(365, 300, 96, 2490);

    public readonly bool IsValid => FocusX > 0 && FocusY > 0 && Near > 0 && Far > Near;
}

internal enum TwoDfxMeshMode
{
    Wireframe,
    Filled,
    FilledWithEdges
}

/// <summary>
/// The 3D meshes of the 2dfx: turned, seen from the camera, clipped, and drawn from the farthest face to the nearest.
/// Ported from the portable 2dfx emulator of Károly Vaczkó (MIT, see LICENSE-2dfx.txt).
/// </summary>
internal sealed class TwoDfxMeshRenderer
{
    public const int MaxVertices = 256;
    public const int MaxFaces = 512;
    public const int VertexLength = 6;
    public const int FaceLength = 4;

    private const int TwoSided = 0x80;
    private const int FirstEdge = 0x10;

    private readonly record struct Vector(double X, double Y, double Z)
    {
        public static Vector operator -(Vector a, Vector b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);

        /// <summary>Roll turns around Z, yaw around Y and pitch around X.</summary>
        public Vector Turn(TwoDfxPose pose) => TurnZ(pose.Roll).TurnY(pose.Yaw).TurnX(pose.Pitch);
        public Vector TurnBack(TwoDfxPose pose) => TurnX(-pose.Pitch).TurnY(-pose.Yaw).TurnZ(-pose.Roll);

        private Vector TurnZ(int angle)
        {
            (double sin, double cos) = Math.SinCos(angle * Math.Tau / 1024);
            return new Vector(cos * X - sin * Y, sin * X + cos * Y, Z);
        }

        private Vector TurnY(int angle)
        {
            (double sin, double cos) = Math.SinCos(angle * Math.Tau / 1024);
            return new Vector(cos * X + sin * Z, Y, -sin * X + cos * Z);
        }

        private Vector TurnX(int angle)
        {
            (double sin, double cos) = Math.SinCos(angle * Math.Tau / 1024);
            return new Vector(X, cos * Y - sin * Z, sin * Y + cos * Z);
        }

        public Vector MoveTo(Vector other, double part) =>
            new(X + (other.X - X) * part, Y + (other.Y - Y) * part, Z + (other.Z - Z) * part);
    }

    private readonly Vector[] _points = new Vector[MaxVertices];
    private readonly (double Depth, int Face)[] _order = new (double, int)[MaxFaces];
    private List<Vector> _polygon = [];
    private List<Vector> _clipped = [];

    private TwoDfxRaster _raster = null!;
    private TwoDfxProjection _projection;
    private double _centerX;
    private double _centerY;

    public void Draw(
        ReadOnlySpan<byte> ram, TwoDfxRaster raster, TwoDfxMesh mesh, TwoDfxPose pose, TwoDfxPose camera, TwoDfxProjection projection,
        TwoDfxMeshMode mode, int edgeColour, int centerX, int centerY)
    {
        int length = mesh.VertexCount * VertexLength + mesh.FaceCount * FaceLength;
        if (mesh.VertexCount is < 1 or > MaxVertices || mesh.FaceCount is < 1 or > MaxFaces ||
            mesh.Address < 0 || mesh.Address > ram.Length - length || !projection.IsValid)
        {
            return;
        }

        (_raster, _projection, _centerX, _centerY) = (raster, projection, centerX, centerY);
        var distance = new Vector(pose.X - camera.X, pose.Y - camera.Y, pose.Z - camera.Z);
        for (int i = 0; i < mesh.VertexCount; i++)
        {
            ReadOnlySpan<byte> data = ram.Slice(mesh.Address + i * VertexLength, VertexLength);
            Vector point = new Vector(
                BinaryPrimitives.ReadInt16LittleEndian(data),
                BinaryPrimitives.ReadInt16LittleEndian(data[2..]),
                BinaryPrimitives.ReadInt16LittleEndian(data[4..])).Turn(pose);
            _points[i] = new Vector(point.X + distance.X, point.Y + distance.Y, point.Z + distance.Z).TurnBack(camera);
        }

        ReadOnlySpan<byte> faces = ram.Slice(mesh.Address + mesh.VertexCount * VertexLength, mesh.FaceCount * FaceLength);
        int count = SortFaces(faces, mesh.VertexCount);
        for (int i = 0; i < count; i++)
        {
            ReadOnlySpan<byte> face = faces.Slice(_order[i].Face * FaceLength, FaceLength);
            if (mode != TwoDfxMeshMode.Wireframe)
            {
                FillFace(_points[face[0]], _points[face[1]], _points[face[2]], face[3] & 15);
            }

            for (int edge = 0; edge < 3 && mode != TwoDfxMeshMode.Filled; edge++)
            {
                if ((face[3] & FirstEdge << edge) != 0)
                {
                    DrawEdge(_points[face[edge]], _points[face[(edge + 1) % 3]], edgeColour);
                }
            }
        }
    }

    /// <summary>The visible faces, the farthest first.</summary>
    private int SortFaces(ReadOnlySpan<byte> faces, int vertexCount)
    {
        int count = 0;
        for (int i = 0; i < faces.Length / FaceLength; i++)
        {
            ReadOnlySpan<byte> face = faces.Slice(i * FaceLength, FaceLength);
            if (face[0] >= vertexCount || face[1] >= vertexCount || face[2] >= vertexCount)
            {
                continue;
            }

            Vector a = _points[face[0]];
            Vector b = _points[face[1]];
            Vector c = _points[face[2]];
            if ((face[3] & TwoSided) == 0 && !IsFront(a, b, c) ||
                Math.Max(a.Z, Math.Max(b.Z, c.Z)) < _projection.Near || Math.Min(a.Z, Math.Min(b.Z, c.Z)) > _projection.Far)
            {
                continue;
            }

            double depth = (a.Z + b.Z + c.Z) / 3;
            int place = count++;
            for (; place > 0 && _order[place - 1].Depth < depth; place--)
            {
                _order[place] = _order[place - 1];
            }

            _order[place] = (depth, i);
        }

        return count;
    }

    private static bool IsFront(Vector a, Vector b, Vector c)
    {
        Vector u = b - a;
        Vector v = c - a;

        return (u.Y * v.Z - u.Z * v.Y) * a.X + (u.Z * v.X - u.X * v.Z) * a.Y + (u.X * v.Y - u.Y * v.X) * a.Z < 0;
    }

    private void FillFace(Vector a, Vector b, Vector c, int colour)
    {
        _polygon.Clear();
        _polygon.AddRange([a, b, c]);
        ClipPolygon(p => p.Z - _projection.Near);
        ClipPolygon(p => _projection.Far - p.Z);
        for (int i = 0; i < _polygon.Count; i++)
        {
            _polygon[i] = Project(_polygon[i]);
        }

        ClipPolygon(p => p.X - _raster.Left);
        ClipPolygon(p => _raster.Right - p.X);
        ClipPolygon(p => p.Y - _raster.Top);
        ClipPolygon(p => _raster.Bottom - p.Y);
        for (int i = 1; i + 1 < _polygon.Count; i++)
        {
            _raster.FillTriangle(
                TwoDfxRaster.Round(_polygon[0].X), TwoDfxRaster.Round(_polygon[0].Y),
                TwoDfxRaster.Round(_polygon[i].X), TwoDfxRaster.Round(_polygon[i].Y),
                TwoDfxRaster.Round(_polygon[i + 1].X), TwoDfxRaster.Round(_polygon[i + 1].Y), colour);
        }
    }

    /// <summary>Sutherland-Hodgman: keeps the part where the distance is not negative.</summary>
    private void ClipPolygon(Func<Vector, double> getDistance)
    {
        _clipped.Clear();
        for (int i = 0; i < _polygon.Count; i++)
        {
            Vector a = _polygon[(i + _polygon.Count - 1) % _polygon.Count];
            Vector b = _polygon[i];
            double from = getDistance(a);
            double to = getDistance(b);
            if (from >= 0 != to >= 0)
            {
                _clipped.Add(a.MoveTo(b, from / (from - to)));
            }

            if (to >= 0)
            {
                _clipped.Add(b);
            }
        }

        (_polygon, _clipped) = (_clipped, _polygon);
    }

    private void DrawEdge(Vector a, Vector b, int colour)
    {
        if (!ClipEdge(ref a, ref b, a.Z - _projection.Near, b.Z - _projection.Near) ||
            !ClipEdge(ref a, ref b, _projection.Far - a.Z, _projection.Far - b.Z))
        {
            return;
        }

        a = Project(a);
        b = Project(b);
        if (ClipEdge(ref a, ref b, a.X - _raster.Left, b.X - _raster.Left) &&
            ClipEdge(ref a, ref b, _raster.Right - a.X, _raster.Right - b.X) &&
            ClipEdge(ref a, ref b, a.Y - _raster.Top, b.Y - _raster.Top) &&
            ClipEdge(ref a, ref b, _raster.Bottom - a.Y, _raster.Bottom - b.Y))
        {
            _raster.DrawLine(
                TwoDfxRaster.Round(a.X), TwoDfxRaster.Round(a.Y), TwoDfxRaster.Round(b.X), TwoDfxRaster.Round(b.Y), colour);
        }
    }

    private static bool ClipEdge(ref Vector a, ref Vector b, double from, double to)
    {
        if (from < 0 && to < 0)
        {
            return false;
        }

        if (from < 0)
        {
            a = a.MoveTo(b, from / (from - to));
        }
        else if (to < 0)
        {
            b = a.MoveTo(b, from / (from - to));
        }

        return true;
    }

    private Vector Project(Vector point) =>
        new(_centerX + point.X * _projection.FocusX / point.Z, _centerY - point.Y * _projection.FocusY / point.Z, 0);
}
