using System.Numerics;

namespace RobotImporter.UI;

public sealed class Camera
{
    public float Yaw = 145, Pitch = 25, Distance = 1500;
    public Vector3 Target;
    public const float Lens = 1.7f; // how far away the screen is, in half screen heights

    public Matrix4x4 View
    {
        get
        {
            float y = Yaw * MathF.PI / 180, p = Pitch * MathF.PI / 180;
            var back = new Vector3(MathF.Sin(y) * MathF.Cos(p), MathF.Sin(p), MathF.Cos(y) * MathF.Cos(p));
            var up = new Vector3(-MathF.Sin(y) * MathF.Sin(p), MathF.Cos(p), -MathF.Cos(y) * MathF.Sin(p)); // also right when looking straight down
            return Matrix4x4.CreateLookAt(Target + back * Distance, Target, up);
        }
    }

    public void Fit(Vector3 low, Vector3 high)
    {
        Target = (low + high) / 2;
        Distance = Math.Max(50, (high - low).Length() / 2) * 1.85f;
    }
}

/// <summary>
/// Draws triangles, see-through boxes and lines into an array of pixels. It uses only the processor, so it works on every
/// computer, whatever its graphics card and drivers. A robot is a few hundred thousand triangles at most, which takes some milliseconds.
/// </summary>
public sealed class Renderer
{
    const float Near = 5;
    public int Width { get; private set; }
    public int Height { get; private set; }
    public uint[] Pixels { get; private set; } = Array.Empty<uint>();
    float[] depth = Array.Empty<float>(); // 1 / distance: 0 is infinitely far
    Vector3[] screen = Array.Empty<Vector3>();
    uint[] shade = Array.Empty<uint>();
    Matrix4x4 view;
    float scale;

    public void Begin(int width, int height, Camera camera, uint top, uint bottom)
    {
        if (width * height != Pixels.Length) { Pixels = new uint[width * height]; depth = new float[width * height]; }
        (Width, Height) = (width, height);
        view = camera.View;
        scale = height / 2f * Camera.Lens;
        Array.Clear(depth);
        for (int y = 0; y < height; y++) Pixels.AsSpan(y * width, width).Fill(Mix(top, bottom, (float)y / height));
    }

    /// <summary>x and y on the screen, and 1 / distance (0 or less: behind the camera).</summary>
    public Vector3 Project(Vector3 p) => ToScreen(Vector3.Transform(p, view));

    Vector3 ToScreen(Vector3 v)
    {
        if (-v.Z < Near) return new(0, 0, -1);
        float w = 1 / -v.Z;
        return new(Width / 2f + v.X * w * scale, Height / 2f - v.Y * w * scale, w);
    }

    public void Triangles(Vector3[] points, Matrix4x4 place, Vector3 colour)
    {
        int n = points.Length / 3;
        if (n == 0) return;
        if (screen.Length < n * 3) { screen = new Vector3[n * 3]; shade = new uint[n]; }
        var move = place * view;
        var light = Vector3.Normalize(new Vector3(0.35f, 0.6f, 1));
        const int Chunk = 8192;
        Parallel.For(0, (n + Chunk - 1) / Chunk, c =>
        {
            for (int t = c * Chunk, end = Math.Min(n, t + Chunk); t < end; t++)
            {
                Vector3 a = Vector3.Transform(points[t * 3], move), b = Vector3.Transform(points[t * 3 + 1], move), d = Vector3.Transform(points[t * 3 + 2], move);
                screen[t * 3] = ToScreen(a); screen[t * 3 + 1] = ToScreen(b); screen[t * 3 + 2] = ToScreen(d);
                var normal = Vector3.Cross(b - a, d - a);
                float length = normal.Length();
                // CAD programs don't agree on which side is out, so both sides are lit
                float bright = length < 1e-9f ? 0.5f : MathF.Abs(Vector3.Dot(normal, light)) / length;
                shade[t] = Pack(colour * (0.28f + 0.78f * bright));
            }
        });
        // every band of rows is drawn by one thread, so two never write the same pixel
        int bands = Math.Clamp(Environment.ProcessorCount * 2, 1, 32);
        Parallel.For(0, bands, band =>
        {
            int from = Height * band / bands, to = Height * (band + 1) / bands;
            for (int t = 0; t < n; t++) Fill(screen[t * 3], screen[t * 3 + 1], screen[t * 3 + 2], shade[t], 1, from, to);
        });
    }

    void Fill(Vector3 a, Vector3 b, Vector3 c, uint colour, float cover, int from, int to)
    {
        if (a.Z <= 0 || b.Z <= 0 || c.Z <= 0) return;
        int y0 = Math.Max(from, (int)MathF.Ceiling(Math.Max(-1f, MathF.Min(a.Y, MathF.Min(b.Y, c.Y)) - 0.5f)));
        int y1 = Math.Min(to - 1, (int)MathF.Floor(Math.Min(to, MathF.Max(a.Y, MathF.Max(b.Y, c.Y)) - 0.5f)));
        if (y0 > y1) return;
        float area = (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X);
        if (MathF.Abs(area) < 1e-6f) return;
        float dzdx = ((b.Z - a.Z) * (c.Y - a.Y) - (c.Z - a.Z) * (b.Y - a.Y)) / area;
        float dzdy = ((c.Z - a.Z) * (b.X - a.X) - (b.Z - a.Z) * (c.X - a.X)) / area;
        for (int y = y0; y <= y1; y++)
        {
            float cy = y + 0.5f, left = float.MaxValue, right = float.MinValue;
            Edge(a, b, cy, ref left, ref right); Edge(b, c, cy, ref left, ref right); Edge(c, a, cy, ref left, ref right);
            if (left > right) continue;
            int x0 = (int)MathF.Ceiling(Math.Clamp(left - 0.5f, 0, Width)), x1 = (int)MathF.Floor(Math.Clamp(right - 0.5f, -1, Width - 1));
            float z = a.Z + (x0 + 0.5f - a.X) * dzdx + (cy - a.Y) * dzdy;
            for (int i = y * Width + x0, end = y * Width + x1; i <= end; i++, z += dzdx)
            {
                if (z <= depth[i]) continue;
                if (cover >= 1) { depth[i] = z; Pixels[i] = colour; }
                else Pixels[i] = Mix(Pixels[i], colour, cover);
            }
        }
    }

    static void Edge(Vector3 a, Vector3 b, float y, ref float left, ref float right)
    {
        if (a.Y > b.Y) (a, b) = (b, a);
        if (y < a.Y || y > b.Y || b.Y - a.Y < 1e-9f) return;
        float x = a.X + (b.X - a.X) * (y - a.Y) / (b.Y - a.Y);
        left = MathF.Min(left, x); right = MathF.Max(right, x);
    }

    static readonly int[] BoxFaces = { 0, 1, 3, 0, 3, 2, 4, 6, 7, 4, 7, 5, 0, 4, 5, 0, 5, 1, 2, 3, 7, 2, 7, 6, 0, 2, 6, 0, 6, 4, 1, 5, 7, 1, 7, 3 };

    /// <summary>A see-through box with its edges. Call it after everything that isn't see-through.</summary>
    public void Box(Vector3 centre, Vector3 size, Vector3 colour, float width)
    {
        var corner = new Vector3[8];
        for (int i = 0; i < 8; i++) corner[i] = centre + size / 2 * new Vector3((i & 1) * 2 - 1, (i >> 1 & 1) * 2 - 1, (i >> 2 & 1) * 2 - 1);
        var p = corner.Select(Project).ToArray();
        for (int f = 0; f < BoxFaces.Length; f += 3) Fill(p[BoxFaces[f]], p[BoxFaces[f + 1]], p[BoxFaces[f + 2]], Pack(colour), 0.10f, 0, Height);
        for (int i = 0; i < 8; i++)
            for (int bit = 1; bit < 8; bit <<= 1)
                if ((i & bit) == 0) Line(corner[i], corner[i | bit], colour, width, 0.9f);
    }

    public void Line(Vector3 from, Vector3 to, Vector3 colour, float width, float cover)
    {
        // cut off what is behind the camera
        Vector3 a = Vector3.Transform(from, view), b = Vector3.Transform(to, view);
        if (-a.Z < Near && -b.Z < Near) return;
        if (-a.Z < Near) a = Vector3.Lerp(b, a, (-b.Z - Near) / (a.Z - b.Z) * 0.999f);
        else if (-b.Z < Near) b = Vector3.Lerp(a, b, (-a.Z - Near) / (b.Z - a.Z) * 0.999f);
        Vector3 p = ToScreen(a), q = ToScreen(b);
        if (p.Z <= 0 || q.Z <= 0) return;
        var along = new Vector2(q.X - p.X, q.Y - p.Y);
        if (along.Length() < 0.01f) return;
        var side = new Vector2(-along.Y, along.X) / along.Length() * width / 2;
        var s = new Vector3(side, 0);
        // a little nearer, so that a line on a surface shows
        p.Z *= 1.002f; q.Z *= 1.002f;
        uint c = Pack(colour);
        Fill(p - s, p + s, q + s, c, cover, 0, Height);
        Fill(p - s, q + s, q - s, c, cover, 0, Height);
    }

    /// <summary>Half the size, with every pixel the average of four: that smooths the edges.</summary>
    public static void Halve(uint[] from, int width, int height, Span<uint> to)
    {
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                int i = y * 2 * width * 2 + x * 2;
                uint a = from[i], b = from[i + 1], c = from[i + width * 2], d = from[i + width * 2 + 1];
                uint odd = ((a & 0xFF00FF) + (b & 0xFF00FF) + (c & 0xFF00FF) + (d & 0xFF00FF)) >> 2 & 0xFF00FF;
                uint even = ((a & 0xFF00) + (b & 0xFF00) + (c & 0xFF00) + (d & 0xFF00)) >> 2 & 0xFF00;
                to[y * width + x] = 0xFF000000 | odd | even;
            }
    }

    public static uint Pack(Vector3 c)
    {
        c = Vector3.Clamp(c, Vector3.Zero, Vector3.One) * 255;
        return 0xFF000000 | (uint)c.X << 16 | (uint)c.Y << 8 | (uint)c.Z;
    }

    static uint Mix(uint a, uint b, float t)
    {
        uint k = (uint)(t * 256), m = 256 - k;
        return 0xFF000000 | ((a & 0xFF00FF) * m + (b & 0xFF00FF) * k) >> 8 & 0xFF00FF | ((a & 0xFF00) * m + (b & 0xFF00) * k) >> 8 & 0xFF00;
    }
}
