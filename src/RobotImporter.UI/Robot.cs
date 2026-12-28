using System.Globalization;
using System.Numerics;
using System.Text.Json;
using System.Xml.Linq;

namespace RobotImporter.UI;

/// <summary>Something on the robot that can move: a joint, the turret, the blocker or the flip-down bar.</summary>
public sealed class Mover
{
    public required string Name;
    public required float Min, Max;
    public required string Unit;
    public required Func<float, Matrix4x4> Motion;
    public float Value;
}

/// <summary>Triangles that move together. Three points for each triangle, in mm.</summary>
public sealed class Part
{
    public required Vector3[] Points;
    public required Vector3 Colour;
    public Mover? Mover;
    public Part? Parent;
    public bool IsWheel;
    /// <summary>Small things in a big CAD file, left out while the view is moving.</summary>
    public bool Detail;

    public Matrix4x4 Place => (Mover?.Motion(Mover.Value) ?? Matrix4x4.Identity) * (Parent?.Place ?? Matrix4x4.Identity);
}

/// <summary>An invisible box in the game that picks up or shoots.</summary>
public sealed record PickBox(string Name, Vector3 Centre, Vector3 Size, bool Shoots, Vector3 Direction);

/// <summary>A held game piece.</summary>
public sealed record Held(Vector3 At, float Radius, bool Nectar);

/// <summary>
/// What is in a game folder (robotfile.vrsbot and its STL files), for looking at. Shapes are in mm: x = right, y = up, z = back.
/// Boxes, held pieces and the &lt;turret&gt;, &lt;blocker&gt; and &lt;flipbar&gt; tags have x = left instead (see Mechanisms.cs), so theirs is turned round here.
/// </summary>
public sealed class Robot
{
    const float WheelRadius = 48, WheelWidth = 40; // the game's own wheels (Mechanisms.cs)
    static readonly Vector3 Body = new(0.66f, 0.70f, 0.76f), Turret = new(0.20f, 0.66f, 0.62f), Blocker = new(0.93f, 0.74f, 0.25f), Bar = new(0.80f, 0.42f, 0.66f), Wheel = new(0.35f, 0.53f, 0.95f);
    static readonly Vector3[] Others = { new(0.95f, 0.55f, 0.25f), new(0.45f, 0.75f, 0.35f), new(0.62f, 0.50f, 0.88f), new(0.85f, 0.35f, 0.35f) };

    public string Name = "";
    public string Folder = "";
    public readonly List<Part> Parts = new();
    public readonly List<Mover> Movers = new();
    public readonly List<PickBox> Boxes = new();
    public readonly List<Held> Pieces = new();
    public Vector3 Low, High;
    /// <summary>The CAD file as it is, before converting.</summary>
    public bool IsPreview;
    public int Solids;
    /// <summary>What the file says, such as "v1".</summary>
    public string FileVersion = "";
    /// <summary>In a preview: the CAD axes that point up and to the front, and the front that was worked out from the CAD.</summary>
    public string UpAxis = "", FrontAxis = "", FoundFront = "";
    public int Triangles => Parts.Where(p => !p.IsWheel).Sum(p => p.Points.Length / 3);

    /// <summary>The robot in a game folder: robotfile.vrsbot, or robotfile.urdf in older ones and those for the website.</summary>
    static string? FileIn(string folder) => !Directory.Exists(folder) ? null : Directory.EnumerateFiles(folder).Where(IsGameFile).OrderBy(f => f.EndsWith(".urdf", StringComparison.OrdinalIgnoreCase)).FirstOrDefault();

    public static bool IsGameFolder(string folder) => FileIn(folder) != null;

    /// <summary>A robot for the game. A general URDF, from a CAD program, isn't one.</summary>
    public static bool IsGameFile(string file) => file.EndsWith(".vrsbot", StringComparison.OrdinalIgnoreCase) || Path.GetFileName(file).Equals("robotfile.urdf", StringComparison.OrdinalIgnoreCase);

    public static Robot Load(string folder)
    {
        var file = FileIn(folder) ?? throw new InvalidDataException("This isn't a game folder: it has no robotfile.vrsbot.");
        XElement root;
        try { root = XDocument.Load(file).Root!; }
        catch (System.Xml.XmlException e) { throw new InvalidDataException(Path.GetFileName(file) + " is damaged: " + e.Message); }

        var r = new Robot { Name = (string?)root.Attribute("name") ?? "Robot", Folder = folder, FileVersion = root.Attribute("fileVersion") is { Value.Length: > 0 } v ? "v" + v.Value : "not noted" };
        var links = new Dictionary<string, Part>();
        foreach (var name in root.Elements("link").Select(l => (string?)l.Attribute("name")).OfType<string>())
        {
            // the name comes from the file, so it may not point outside the folder
            var stl = Path.Combine(folder, Path.GetFileName(name) + ".stl");
            if (!File.Exists(stl)) continue;
            links[name] = new Part { Points = ReadStl(stl), Colour = links.Count == 0 ? Body : Others[(links.Count - 1) % Others.Length] };
            r.Parts.Add(links[name]);
        }

        var servos = root.Elements().Where(e => e.Name == "servo" || e.Name == "motor")
            .Select(e => (name: (string?)e.Attribute("name") ?? "", joints: (string?)e.Element("powered")?.Attribute("joints") ?? "")).ToList();
        foreach (var j in root.Elements("joint"))
        {
            var at = Vec(j.Element("origin")?.Attribute("xyz")) * 10; // cm
            var axis = Vec(j.Element("axis")?.Attribute("xyz"));
            var parent = links.GetValueOrDefault((string?)j.Element("parent")?.Attribute("link") ?? "");
            if (j.Element("wheel") != null)
            {
                r.Parts.Add(new Part { Points = Cylinder(at, WheelRadius, WheelWidth), Colour = Wheel, Parent = parent, IsWheel = true });
                continue;
            }
            if (!links.TryGetValue((string?)j.Element("child")?.Attribute("link") ?? "", out var child) || child == parent || axis.Length() < 1e-6f) continue;
            axis = Vector3.Normalize(axis);
            bool slides = (string?)j.Attribute("type") == "prismatic";
            float? lo = Number(j.Element("limit")?.Attribute("lower")), hi = Number(j.Element("limit")?.Attribute("upper"));
            var id = (string?)j.Attribute("name") ?? "joint";
            var name = servos.FirstOrDefault(s => s.joints.Split(' ').Contains(id)).name;
            var mover = slides
                ? new Mover { Name = "", Unit = "mm", Min = (lo ?? 0) * 10, Max = (hi ?? 0) * 10, Motion = v => Matrix4x4.CreateTranslation(axis * v) }
                : new Mover { Name = "", Unit = "°", Min = Degrees(lo ?? -MathF.PI), Max = Degrees(hi ?? MathF.PI), Motion = v => About(at, axis, v) };
            r.Add(child, new Mover { Name = string.IsNullOrEmpty(name) ? id : name.Replace('_', ' '), Unit = mover.Unit, Min = mover.Min, Max = mover.Max, Motion = mover.Motion });
            if (!Above(parent, child)) child.Parent = parent;
        }
        r.CutMechanisms(root, links);

        foreach (var c in root.Elements("collider"))
        {
            var o = c.Element("origin");
            var name = (string?)c.Attribute("name") ?? "";
            var q = Numbers(o?.Attribute("rpy"));
            var turn = q.Length == 4 ? new Quaternion(q[0], q[1], q[2], q[3]) : Quaternion.Identity;
            var way = Mirrored(Vector3.Transform(Vector3.UnitZ, turn));
            r.Boxes.Add(new PickBox(name, Mirrored(Vec(o?.Attribute("xyz"))), Vec(o?.Attribute("scale")), c.Element("output") != null, way));
            bool nectar = name.StartsWith("Nectar", StringComparison.OrdinalIgnoreCase);
            if (c.Element("store") is { } store)
            {
                var places = ((string?)store.Attribute("hold_path") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries).Select(Numbers).Where(p => p.Length == 3);
                foreach (var p in places.Take((int)(Number(store.Attribute("limit")) ?? 4)))
                    r.Pieces.Add(new Held(Mirrored(new Vector3(p[0], p[1], p[2])), (nectar ? 3.6f : 2.8f) * 25.4f / 2, nectar)); // inches
            }
        }

        if (r.Parts.All(p => p.Points.Length == 0)) throw new InvalidDataException("This game folder has no shapes in it (no .stl files).");
        r.Measure();
        return r;
    }

    void Measure()
    {
        Low = new Vector3(float.MaxValue); High = new Vector3(float.MinValue);
        foreach (var part in Parts) foreach (var p in part.Points) { Low = Vector3.Min(Low, p); High = Vector3.Max(High, p); }
    }

    static Vector3 Along(string axis) => (axis[0] == '-' ? -1 : 1) * (axis[^1] switch { 'X' => Vector3.UnitX, 'Y' => Vector3.UnitY, _ => Vector3.UnitZ });

    /// <summary>Turns a preview so another CAD axis is the front. The robot stays on the same spot, so nothing has to be read again.</summary>
    public void TurnFront(string axis)
    {
        if (axis == FrontAxis || axis[^1] == UpAxis[^1]) return;
        Vector3 forward = Along(FrontAxis), left = Vector3.Cross(Along(UpAxis), forward);
        float same = Vector3.Dot(Along(axis), forward), side = Vector3.Dot(Along(axis), left); // each -1, 0 or 1
        foreach (var part in Parts) part.Points = Array.ConvertAll(part.Points, p => new Vector3(p.X * same - p.Z * side, p.Y, p.Z * same + p.X * side));
        FrontAxis = axis;
        Measure();
    }

    /// <summary>The preview.json that `RobotImporter preview` writes (see Preview.cs there): the CAD file, standing the way it will in the game.</summary>
    public static Robot LoadPreview(string file)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(file));
        var root = doc.RootElement;
        Vector3 Get(string name) { var a = root.GetProperty(name); return new(a[0].GetSingle(), a[1].GetSingle(), a[2].GetSingle()); }
        string Axis(string name) => root.GetProperty(name).GetString()!;
        Vector3 origin = Get("origin"), left = Get("left"), up = Get("up"), forward = Get("forward");
        Vector3 Stand(Vector3 p) { p -= origin; return new(-Vector3.Dot(p, left), Vector3.Dot(p, up), -Vector3.Dot(p, forward)); }

        var solids = root.GetProperty("parts").EnumerateArray()
            .Select(p => (stl: p.GetProperty("stl").GetString()!, path: p.GetProperty("path").GetString()!, kind: p.GetProperty("kind").GetString()!, size: p.GetProperty("size").GetDouble()))
            .OrderByDescending(p => p.size).ToList();
        var folder = Path.GetDirectoryName(file)!;
        var shapes = new Vector3[solids.Count][];
        Parallel.For(0, solids.Count, i =>
        {
            shapes[i] = ReadStl(Path.Combine(folder, solids[i].stl));
            for (int k = 0; k < shapes[i].Length; k++) shapes[i][k] = Stand(shapes[i][k]);
        });

        var r = new Robot { Folder = folder, IsPreview = true, Solids = solids.Count, UpAxis = Axis("upAxis"), FrontAxis = Axis("forwardAxis"), FoundFront = Axis("foundForwardAxis") };
        // neighbouring assemblies get a slightly different grey. Everything of one colour is drawn at once, which is much faster than thousands of parts
        var assemblies = new Dictionary<string, int>();
        var batches = new Dictionary<(Vector3, bool), List<Vector3[]>>();
        int triangles = 0;
        for (int i = 0; i < solids.Count; i++)
        {
            var key = string.Join('/', solids[i].path.Split('/').Take(2));
            if (!assemblies.TryGetValue(key, out int n)) assemblies[key] = n = assemblies.Count;
            var colour = solids[i].kind switch { "wheel" => Wheel, "turret" => Turret, "blocker" => Blocker, "flipbar" => Bar, "joint" => Others[0], _ => Greys[n % Greys.Length] };
            triangles += shapes[i].Length / 3;
            var batch = (colour, triangles > QuickTriangles);
            if (!batches.TryGetValue(batch, out var l)) batches[batch] = l = new();
            l.Add(shapes[i]);
        }
        foreach (var ((colour, detail), l) in batches) r.Parts.Add(new Part { Points = l.SelectMany(p => p).ToArray(), Colour = colour, Detail = detail });
        r.Measure();
        return r;
    }

    const int QuickTriangles = 300_000; // how many are drawn while the view is moving
    static readonly Vector3[] Greys = { new(0.66f, 0.70f, 0.76f), new(0.56f, 0.60f, 0.68f), new(0.74f, 0.74f, 0.72f), new(0.60f, 0.67f, 0.68f), new(0.70f, 0.66f, 0.70f) };

    void Add(Part part, Mover m)
    {
        if (!(m.Max > m.Min)) return;
        m.Value = Math.Clamp(0, m.Min, m.Max);
        part.Mover = m;
        Movers.Add(m);
    }

    static bool Above(Part? p, Part wanted)
    {
        for (; p != null; p = p.Parent) if (p == wanted) return true;
        return false;
    }

    /// <summary>These are the last triangles of the body: first the bar's, then the blocker's, then the turret's.</summary>
    void CutMechanisms(XElement root, Dictionary<string, Part> links)
    {
        void Cut(string tag, Vector3 colour, Func<XElement, Mover?> mover)
        {
            if (root.Element(tag) is not { } e || !links.TryGetValue((string?)e.Attribute("link") ?? "", out var body)) return;
            int count = (int)(Number(e.Attribute("triangles")) ?? 0) * 3;
            if (count <= 0 || count > body.Points.Length) return;
            var part = new Part { Points = body.Points[^count..], Colour = colour, Parent = body };
            body.Points = body.Points[..^count];
            Parts.Add(part);
            if (mover(e) is { } m) Add(part, m);
        }
        Cut("turret", Turret, e =>
        {
            var at = Mirrored(Vec(e.Attribute("pivot")));
            // 0 = front, but the CAD may show it turned (rest)
            float rest = Number(e.Attribute("rest")) ?? 0;
            return new Mover { Name = "turret", Unit = "°", Min = Number(e.Attribute("lower")) - rest ?? -180, Max = Number(e.Attribute("upper")) - rest ?? 180, Motion = v => About(at, Vector3.UnitY, v) };
        });
        Cut("blocker", Blocker, e => new Mover { Name = "blocker", Unit = "mm", Min = 0, Max = Number(e.Attribute("travel")) ?? 0, Motion = v => Matrix4x4.CreateTranslation(0, v, 0) });
        Cut("flipbar", Bar, e =>
        {
            var at = Mirrored(Vec(e.Attribute("pivot")));
            var side = (string?)e.Attribute("side") switch { "back" => Vector3.UnitZ, "left" => -Vector3.UnitX, "right" => Vector3.UnitX, _ => -Vector3.UnitZ };
            var axis = Vector3.Cross(Vector3.UnitY, side);
            return new Mover { Name = "flip-down bar", Unit = "°", Min = 0, Max = Number(e.Attribute("down")) ?? 0, Motion = v => About(at, axis, v) };
        });
    }

    static Matrix4x4 About(Vector3 at, Vector3 axis, float degrees) =>
        Matrix4x4.CreateTranslation(-at) * Matrix4x4.CreateFromAxisAngle(axis, degrees * MathF.PI / 180) * Matrix4x4.CreateTranslation(at);

    static Vector3 Mirrored(Vector3 v) => new(-v.X, v.Y, v.Z);
    static float Degrees(float radians) => radians * 180 / MathF.PI;
    static float? Number(XAttribute? a) => float.TryParse((string?)a, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && float.IsFinite(v) ? v : null;
    static float[] Numbers(XAttribute? a) => Numbers((string?)a ?? "");
    static float[] Numbers(string s) => s.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(t => float.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && float.IsFinite(v) ? v : 0).ToArray();
    static Vector3 Vec(XAttribute? a) => Numbers(a) is { Length: 3 } n ? new(n[0], n[1], n[2]) : Vector3.Zero;

    static Vector3[] ReadStl(string file)
    {
        var data = File.ReadAllBytes(file);
        long count = data.Length >= 84 ? BitConverter.ToUInt32(data, 80) : 0;
        if (data.Length < 84 || 84 + count * 50 > data.Length) throw new InvalidDataException(Path.GetFileName(file) + " is damaged, or it isn't a binary STL file.");
        var points = new Vector3[count * 3];
        for (int t = 0, at = 84; t < count; t++, at += 50)
            for (int k = 0; k < 3; k++)
            {
                int p = at + 12 + k * 12;
                var v = new Vector3(BitConverter.ToSingle(data, p), BitConverter.ToSingle(data, p + 4), BitConverter.ToSingle(data, p + 8));
                points[t * 3 + k] = float.IsFinite(v.X + v.Y + v.Z) ? v : Vector3.Zero;
            }
        return points;
    }

    /// <summary>A wheel: its axle is along x.</summary>
    static Vector3[] Cylinder(Vector3 at, float radius, float width)
    {
        const int Sides = 28;
        var l = new List<Vector3>();
        var half = new Vector3(width / 2, 0, 0);
        for (int i = 0; i < Sides; i++)
        {
            Vector3 Rim(int n) => at + new Vector3(0, MathF.Cos(n * MathF.Tau / Sides), MathF.Sin(n * MathF.Tau / Sides)) * radius;
            Vector3 a = Rim(i), b = Rim(i + 1);
            l.AddRange(new[] { a - half, b - half, b + half, a - half, b + half, a + half, at - half, b - half, a - half, at + half, a + half, b + half });
        }
        return l.ToArray();
    }
}
