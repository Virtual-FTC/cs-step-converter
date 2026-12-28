using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace RobotImporter;

/// <summary>
/// Reads a general URDF: the robot description that ROS uses, and that the ACDC4Robot add-in exports from Fusion.
/// Unlike a STEP file it says which parts move, about which line and how far. Its shapes are triangle meshes.
/// The game's own robotfile.vrsbot looks alike but is another format (see docs/reference.md).
/// </summary>
public sealed class UrdfFile
{
    /// <summary>Change this when the reader gives other results, so that robots read by an older version are read again.</summary>
    const string ReaderVersion = "urdf-1";

    public sealed class Link
    {
        public string Name = "";
        public Joint? By; // the joint it hangs from
        public Place At = Place.None;
        public List<Shape> Shapes = new();
        public double MassKg;
        /// <summary>The links above it, and itself. The links that hang from an arm count as parts of the arm. The base isn't in the paths of the others.</summary>
        public List<string> Path = new();
    }
    public sealed class Joint { public string Name = "", Type = "", Parent = "", Child = ""; public Place At = Place.None; public Vec3 Axis; public double? Lower, Upper; }
    /// <summary>A mesh file, or a simple shape that is already a mesh. In metres once it is scaled.</summary>
    public sealed class Shape { public string File = ""; public Mesh? Made; public Vec3 Scale = new(1, 1, 1); public Place At = Place.None; }

    public string Path { get; private init; } = "";
    public string Name = "";
    public string MadeBy = "";
    public List<Link> Links = new(); // parents before children
    public List<Joint> Joints = new();
    public List<string> Notes = new();

    public static bool Is(string path) => path.EndsWith(".urdf", StringComparison.OrdinalIgnoreCase);

    // ------------------------------------------------------------------ the file

    public static UrdfFile Read(string path)
    {
        XDocument doc;
        try { doc = XDocument.Load(path); }
        catch (XmlException e) { throw new InvalidDataException($"{System.IO.Path.GetFileName(path)} is damaged: {e.Message}"); }
        var root = doc.Root!;
        if (root.Name.LocalName != "robot") throw new InvalidDataException($"{System.IO.Path.GetFileName(path)} isn't a URDF: it has no <robot> element.");
        if (root.Elements("link").Any(l => ((string?)l.Attribute("name") ?? "").StartsWith("unitycomp_", StringComparison.Ordinal)))
            throw new InvalidDataException("This robot has already been converted for the game. Choose the URDF or STEP file that came from your CAD program.");
        if (root.Descendants().Any(e => e.Name.NamespaceName.Contains("xacro", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("This file still has xacro macros in it. Run it through xacro first, and use the URDF that makes.");

        var f = new UrdfFile { Path = path, Name = (string?)root.Attribute("name") ?? "" };
        if (f.Name == "") f.Name = System.IO.Path.GetFileNameWithoutExtension(path);
        if (doc.DescendantNodes().OfType<XComment>().Any(c => c.Value.Contains("ACDC4Robot"))) f.MadeBy = "ACDC4Robot";

        var links = new Dictionary<string, Link>();
        foreach (var e in root.Elements("link"))
        {
            var l = new Link { Name = Named(e), MassKg = Number(e.Element("inertial")?.Element("mass")?.Attribute("value")) ?? 0 };
            if (!links.TryAdd(l.Name, l)) throw new InvalidDataException($"Two links are named \"{l.Name}\".");
            l.Shapes = Shapes(e.Elements("visual"));
            if (l.Shapes.Count == 0) l.Shapes = Shapes(e.Elements("collision"));
        }
        if (links.Count == 0) throw new InvalidDataException("This URDF has no links in it.");
        foreach (var e in root.Elements("joint"))
        {
            var limit = e.Element("limit");
            var j = new Joint
            {
                Name = Named(e), Type = ((string?)e.Attribute("type") ?? "").Trim().ToLowerInvariant(), Parent = (string?)e.Element("parent")?.Attribute("link") ?? "", Child = (string?)e.Element("child")?.Attribute("link") ?? "",
                At = Place.Of(e.Element("origin")), Axis = Vector(e.Element("axis")?.Attribute("xyz"), Vec3.UnitX).Normalized(), Lower = Number(limit?.Attribute("lower")), Upper = Number(limit?.Attribute("upper")),
            };
            if (!links.ContainsKey(j.Parent)) throw new InvalidDataException($"Joint \"{j.Name}\" hangs from \"{j.Parent}\", which isn't in the file.");
            if (!links.TryGetValue(j.Child, out var child)) throw new InvalidDataException($"Joint \"{j.Name}\" moves \"{j.Child}\", which isn't in the file.");
            if (child.By != null) throw new InvalidDataException($"\"{j.Child}\" hangs from two joints: \"{child.By.Name}\" and \"{j.Name}\".");
            child.By = j;
            // URDF says a missing limit is 0, so one of the two may be left out
            if (j.Lower != null || j.Upper != null) { j.Lower ??= 0; j.Upper ??= 0; }
            if (j.Lower > j.Upper) (j.Lower, j.Upper) = (j.Upper, j.Lower);
            if (j.Type == "continuous") j.Lower = j.Upper = null;
            if (j.Type is "planar" or "floating") { f.Notes.Add($"Joint \"{j.Name}\" is {j.Type}. The game has no such joint, so \"{j.Child}\" stays still."); j.Type = "fixed"; }
            else if (j.Type is not ("fixed" or "revolute" or "continuous" or "prismatic")) throw new InvalidDataException($"Joint \"{j.Name}\" has an unknown type: \"{j.Type}\".");
            else if (j.Type != "fixed" && j.Axis.Length < 0.5) { f.Notes.Add($"Joint \"{j.Name}\" has no direction, so \"{j.Child}\" stays still."); j.Type = "fixed"; }
            else if (j.Type != "fixed" && j.Lower != null && j.Upper - j.Lower < 1e-6)
            {
                // some exporters write 0 to 0 when no limits were set
                f.Notes.Add($"Joint \"{j.Name}\" has no range (its limits are the same), so the range was worked out from the shapes.");
                j.Lower = j.Upper = null;
            }
            if (e.Element("mimic") != null) f.Notes.Add($"Joint \"{j.Name}\" follows another joint in the CAD. The game can't do that, so it moves by itself.");
            f.Joints.Add(j);
        }
        foreach (var loop in root.Elements("loop")) f.Notes.Add($"\"{Named(loop)}\" closes a loop of joints (a linkage). The game can't do that, so it was left out.");

        // where everything is when all joints are at 0, from the base outwards
        var bases = links.Values.Where(l => l.By == null).ToList();
        if (bases.Count > 1)
        {
            int Below(Link l) => 1 + links.Values.Where(c => c.By?.Parent == l.Name).Sum(Below);
            bases = bases.OrderByDescending(Below).ToList();
            f.Notes.Add($"No joint connects these to \"{bases[0].Name}\", so they are fixed to it where they are drawn: {string.Join(", ", bases.Skip(1).Select(b => b.Name))}.");
        }
        foreach (var b in bases) { b.Path.Add(Clean(b.Name)); f.Links.Add(b); }
        for (int i = 0; i < f.Links.Count; i++)
            foreach (var j in f.Joints.Where(j => j.Parent == f.Links[i].Name))
            {
                var l = links[j.Child];
                l.At = f.Links[i].At.Then(j.At);
                if (f.Links[i] != bases[0]) l.Path.AddRange(f.Links[i].Path);
                l.Path.Add(Clean(l.Name));
                f.Links.Add(l);
            }
        if (f.Links.Count < links.Count) throw new InvalidDataException("The joints go round in a circle: " + string.Join(", ", links.Values.Except(f.Links).Select(l => l.Name)) + ".");
        return f;

        List<Shape> Shapes(IEnumerable<XElement> of)
        {
            var shapes = new List<Shape>();
            foreach (var e in of)
            {
                var g = e.Element("geometry");
                var at = Place.Of(e.Element("origin"));
                if (g?.Element("mesh") is { } mesh) shapes.Add(new() { File = (string?)mesh.Attribute("filename") ?? "", Scale = Vector(mesh.Attribute("scale"), new(1, 1, 1)), At = at });
                else if (g?.Element("box") is { } box) { var s = Vector(box.Attribute("size"), Vec3.Zero) / 2; shapes.Add(new() { Made = SelfTest.Box(-s, s), At = at }); }
                else if (g?.Element("cylinder") is { } c && Number(c.Attribute("radius")) is { } r && Number(c.Attribute("length")) is { } h) shapes.Add(new() { Made = SelfTest.Cyl(new(0, 0, -h / 2), Vec3.UnitZ, r, h, 48), At = at });
                else if (g?.Element("sphere") is { } ball && Number(ball.Attribute("radius")) is { } q) shapes.Add(new() { Made = Ball(q), At = at });
            }
            return shapes;
        }
        static string Named(XElement e) => (string?)e.Attribute("name") is { Length: > 0 } n ? n : throw new InvalidDataException($"A <{e.Name.LocalName}> has no name.");
    }

    /// <summary>A name for in a path of names, which has / between them.</summary>
    static string Clean(string name) => name.Replace('/', '_');

    static double? Number(XAttribute? a) => a == null || a.Value.Trim() == "" ? null
        : double.TryParse(a.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && double.IsFinite(d) ? d : throw new InvalidDataException($"\"{a.Value}\" isn't a number (in <{a.Parent?.Name.LocalName}>).");

    static Vec3 Vector(XAttribute? a, Vec3 otherwise)
    {
        if (a == null) return otherwise;
        var t = a.Value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var v = new double[3];
        for (int i = 0; i < 3; i++)
            if (t.Length != 3 || !double.TryParse(t[i], NumberStyles.Float, CultureInfo.InvariantCulture, out v[i]) || !double.IsFinite(v[i])) throw new InvalidDataException($"\"{a.Value}\" should be three numbers (in <{a.Parent?.Name.LocalName}>).");
        return Vec3.From(v);
    }

    static Mesh Ball(double r)
    {
        const int Round = 24, Up = 12;
        Vec3 P(int i, int k) { double a = 2 * Math.PI * (i % Round) / Round, b = Math.PI * k / Up; return k is 0 or Up ? new(0, 0, k == 0 ? -r : r) : new(r * Math.Sin(b) * Math.Cos(a), r * Math.Sin(b) * Math.Sin(a), -r * Math.Cos(b)); }
        var m = new Mesh();
        for (int k = 0; k < Up; k++)
            for (int i = 0; i < Round; i++)
            {
                if (k > 0) m.V.AddRange(new[] { P(i, k), P(i + 1, k), P(i + 1, k + 1) });
                if (k < Up - 1) m.V.AddRange(new[] { P(i, k), P(i + 1, k + 1), P(i, k + 1) });
            }
        return m;
    }

    /// <summary>A place and a direction to face.</summary>
    public readonly record struct Place(Vec3 At, Vec3 X, Vec3 Y, Vec3 Z)
    {
        public static readonly Place None = new(Vec3.Zero, Vec3.UnitX, Vec3.UnitY, Vec3.UnitZ);
        public Vec3 Turn(Vec3 v) => X * v.X + Y * v.Y + Z * v.Z;
        public Vec3 Move(Vec3 v) => At + Turn(v);
        public Place Then(Place p) => new(Move(p.At), Turn(p.X), Turn(p.Y), Turn(p.Z));
        /// <summary>From an origin tag: rpy turns about the fixed x, then y, then z axis.</summary>
        public static Place Of(XElement? origin)
        {
            var rpy = Vector(origin?.Attribute("rpy"), Vec3.Zero);
            Vec3 R(Vec3 v) => v.RotateAbout(Vec3.UnitX, rpy.X).RotateAbout(Vec3.UnitY, rpy.Y).RotateAbout(Vec3.UnitZ, rpy.Z);
            return new(Vector(origin?.Attribute("xyz"), Vec3.Zero), R(Vec3.UnitX), R(Vec3.UnitY), R(Vec3.UnitZ));
        }
    }

    // ------------------------------------------------------------------ the shapes

    /// <summary>The mesh file a URDF means. ROS writes package://name/meshes/part.stl: that folder is looked for around the URDF.</summary>
    string? Find(string name)
    {
        bool package = name.StartsWith("package://", StringComparison.OrdinalIgnoreCase);
        var rest = package ? name[10..] : name.StartsWith("file://", StringComparison.OrdinalIgnoreCase) ? name[7..] : name;
        rest = rest.Replace('\\', '/');
        var here = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(Path))!;
        if (!package) return new[] { System.IO.Path.Combine(here, rest), System.IO.Path.Combine(here, Uri.UnescapeDataString(rest)) }.FirstOrDefault(File.Exists);
        var inside = rest[(rest.IndexOf('/') + 1)..];
        for (var dir = here; dir != null && here.Length - dir.Length < 200; dir = System.IO.Path.GetDirectoryName(dir))
            foreach (var at in new[] { inside, rest })
                if (System.IO.Path.Combine(dir, at) is var file && File.Exists(file)) return file;
        return null;
    }

    IEnumerable<string> MeshFiles() => Links.SelectMany(l => l.Shapes).Where(s => s.Made == null).Select(s => Find(s.File)).OfType<string>().Distinct();

    /// <summary>Tells one robot from another: from the URDF and every mesh it uses.</summary>
    public static string Stamp(string path)
    {
        var f = Read(path);
        return ReaderVersion + "|" + string.Join("|", f.MeshFiles().Prepend(path).Select(StepGeometry.Fingerprint));
    }

    /// <summary>Writes what the STEP reader writes, one or more parts for each link, and the joints. Everything in mm, where it is when all joints are at 0.</summary>
    public static int Extract(string path, string outDir, Action<string> log)
    {
        var f = Read(path);
        var cad = new ExtractResult { Source = System.IO.Path.GetFileName(path), Joints = new(), Notes = f.Notes };
        Directory.CreateDirectory(System.IO.Path.Combine(outDir, "parts"));
        var robot = Clean(f.Name);
        var missing = new List<string>();
        foreach (var l in f.Links)
        {
            var solids = new List<Mesh>();
            foreach (var s in l.Shapes)
            {
                var mesh = s.Made;
                if (mesh == null)
                {
                    if (f.Find(s.File) is not { } file) { missing.Add(s.File); continue; }
                    if (!file.EndsWith(".stl", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException($"The shape of \"{l.Name}\" is {System.IO.Path.GetFileName(file)}. Only STL meshes can be read: export the URDF with STL meshes.");
                    mesh = Mesh.ReadStl(file);
                }
                bool mirrored = s.Scale.X * s.Scale.Y * s.Scale.Z < 0;
                var place = l.At.Then(s.At);
                foreach (var solid in Solids.Split(mesh))
                {
                    var m = solid.Transformed(p => place.Move(new(p.X * s.Scale.X, p.Y * s.Scale.Y, p.Z * s.Scale.Z)) * 1000);
                    if (mirrored) for (int i = 0; i < m.V.Count; i += 3) (m.V[i + 1], m.V[i + 2]) = (m.V[i + 2], m.V[i + 1]);
                    if (m.Triangles > 0) solids.Add(m);
                }
            }
            for (int i = 0; i < solids.Count; i++)
            {
                var m = solids[i];
                var (volume, area, centre, axes, moments) = Solids.Measure(m);
                var b = m.Bounds();
                var part = new CadPart
                {
                    Id = cad.Parts.Count, Triangles = m.Triangles, Volume = Math.Abs(volume), Area = area, BboxMin = b.Min.ToArray(), BboxMax = b.Max.ToArray(), CenterOfMass = centre.ToArray(),
                    InertiaAxes = axes.Select(a => a.ToArray(6)).ToArray(), InertiaMoments = moments, Cylinders = Solids.Cylinders(m, axes),
                    Label = solids.Count == 1 ? l.Path[^1] : $"{l.Path[^1]} #{i + 1}",
                    Path = (solids.Count == 1 ? l.Path.SkipLast(1) : l.Path).Prepend(robot).ToList(),
                };
                part.Stl = $"parts/part_{part.Id}.stl";
                m.WriteBinaryStl(System.IO.Path.Combine(outDir, part.Stl));
                cad.Parts.Add(part);
            }
        }
        if (missing.Count > 0) throw new InvalidDataException($"These shapes aren't there: {string.Join(", ", missing.Take(5))}{(missing.Count > 5 ? $" and {missing.Count - 5} more" : "")}. Keep the URDF in the folder it was exported to, with its meshes folder beside it.");
        if (cad.Parts.Count == 0) throw new InvalidDataException("This URDF has no shapes in it.");

        var byName = f.Links.ToDictionary(l => l.Name);
        string PathOf(Link l) => string.Join("/", l.Path.Prepend(robot));
        foreach (var l in f.Links)
        {
            if (l.By is not { Type: not "fixed" } j) continue;
            var parent = byName[j.Parent];
            while (parent.By is { Type: "fixed" }) parent = byName[parent.By.Parent];
            double unit = j.Type == "prismatic" ? 1000 : 180 / Math.PI;
            cad.Joints.Add(new CadJoint
            {
                Name = Clean(j.Name), Type = j.Type, Child = PathOf(l), Parent = parent.By == null ? "" : PathOf(parent),
                Point = (l.At.At * 1000).ToArray(), Axis = l.At.Turn(j.Axis).ToArray(6), Lower = Round(j.Lower * unit), Upper = Round(j.Upper * unit),
            });
        }
        double? Round(double? v) => v is { } x ? Math.Round(x, 2) : null;

        double mass = f.Links.Sum(l => l.MassKg);
        if (mass is >= 2 and <= 20) cad.MassKg = Math.Round(mass, 2);
        else if (mass > 0) f.Notes.Add($"The URDF says the robot weighs {mass:0.##} kg. That can't be right for this kind of robot, so I used the usual weight. Set the materials in the CAD, or robotMassKg in the config.");
        double size = Analyzer.BoxOf(cad.Parts).Size.Length;
        if (size is < 150 or > 3000) f.Notes.Add($"PROBLEM: the robot is {size / 1000:0.###} m from corner to corner. The scale of the meshes in the URDF is probably wrong.");
        if (cad.Joints.Count == 0) f.Notes.Add("The URDF has no moving joints. Add joints in the CAD between the parts that move, and export it again.");
        Json.Save(System.IO.Path.Combine(outDir, "parts.json"), cad);
        log($"{f.Links.Count} links, {f.Joints.Count} joints and {cad.Parts.Count} solids read.");
        return cad.Parts.Count;
    }

    public string TreeText()
    {
        var sb = new StringBuilder();
        foreach (var l in Links.Where(l => l.By == null)) Walk(l, 0);
        return sb.ToString();
        void Walk(Link l, int depth)
        {
            sb.Append(' ', depth * 2).Append("- ").Append(l.Name);
            if (l.By is { } j)
            {
                bool slides = j.Type == "prismatic";
                sb.Append($"  ({j.Type}");
                if (j.Type != "fixed" && j.Lower != null) sb.Append(slides ? $", {j.Lower * 1000:0} to {j.Upper * 1000:0} mm" : $", {Num.Deg(j.Lower.Value):0} to {Num.Deg(j.Upper!.Value):0} degrees");
                sb.Append(')');
            }
            sb.AppendLine();
            foreach (var c in Links.Where(c => c.By?.Parent == l.Name)) Walk(c, depth + 1);
        }
    }
}
