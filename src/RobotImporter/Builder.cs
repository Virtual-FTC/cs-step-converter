using System.Globalization;
using System.Text;

namespace RobotImporter;

public sealed class BuiltLink
{
    public string Name = "";        // name from the config (base, arm…)
    public string UrdfName = "";    // unitycomp_N: the name the game expects
    public Vec3 Origin;             // robot frame, mm
    public Mesh Mesh = new();       // robot frame, mm (not yet moved to the link origin)
    public List<CadPart> Parts = new();
    public WheelConfig? Wheel;
    public double MassKg;
    public Vec3 CenterOfMass;       // robot frame, mm
    public bool IsWheel => Wheel != null;
}

public sealed class BuiltJoint
{
    public string Name = "";
    public string Type = "fixed";
    public BuiltLink Parent = null!, Child = null!;
    public Vec3 Pivot, Axis;        // robot frame (mm, unit)
    public double? Lower, Upper;    // radians or mm
    public double Effort = 5, Velocity = 3;
    public JointConfig? Config;
    public WheelConfig? Wheel;
    public double PivotRadius = 5;
}

/// <summary>Turns the config and the extracted parts into links and joints, tests them and writes the game folder.</summary>
public sealed class Builder
{
    readonly RobotConfig cfg;
    readonly ExtractResult cad;
    readonly Action<string> log;
    public RobotFrame Frame = new();
    public List<BuiltLink> Links = new();
    public List<BuiltJoint> Joints = new();
    const int Motors = 8;
    public const string NoMotor = "No motor slot left for";
    public List<string> Warnings = new();
    /// <summary>How many triangles at the end of the base's mesh are the turret, and the point it turns about (robot frame, mm).</summary>
    public int TurretTriangles;
    public Vec3 TurretPivot;
    /// <summary>The triangles just before the turret's (or the last ones) are the blocker; its solid boxes (robot frame, mm).</summary>
    public int BlockerTriangles;
    public List<Box3> BlockerBoxes = new();
    /// <summary>The flip-down bar: its triangles come just before the blocker's. null when it has none that swings.</summary>
    public BuiltBar? Bar;
    /// <summary>Pick-up and shooting boxes, worked out by Urdf().</summary>
    public Mechanisms.Plan? Mech;
    readonly Dictionary<int, Mesh> meshCache = new();

    public Builder(RobotConfig cfg, ExtractResult cad, Action<string> log) { this.cfg = cfg; this.cad = cad; this.log = log; }

    Mesh PartMesh(CadPart p)
    {
        if (!meshCache.TryGetValue(p.Id, out var m))
        {
            var path = Path.Combine(cad.Folder, p.Stl);
            m = File.Exists(path) ? Mesh.ReadStl(path) : new Mesh();
            meshCache[p.Id] = m;
        }
        return m;
    }

    public void Build()
    {
        // ---- robot axes
        var analyzer = new Analyzer(cad, log);
        if (cfg.UpAxis == "auto" || cfg.ForwardAxis == "auto")
        {
            var (f, _) = analyzer.FindDrive(cfg);
            if (cfg.UpAxis == "auto") cfg.UpAxis = Analyzer.AxisName(f.Up);
            if (cfg.ForwardAxis == "auto") cfg.ForwardAxis = Analyzer.AxisName(f.Forward);
        }
        Frame = FrameOf(cfg, cad);
        var wheels = cfg.Drive.Wheels;

        // ---- which link each part belongs to. Disabled joints keep their child fixed to the parent.
        var alias = new Dictionary<string, string>();
        foreach (var j in cfg.Joints.Where(j => !j.Enabled || j.Type == "fixed")) alias[j.Child] = j.Parent;
        // a turret turns as part of the base (see TurretLast), not on a joint: the game's joints would push the robot around
        var mc = cfg.Mechanisms ?? new();
        if (string.Equals(mc.Shoot, Mechanisms.Turret, StringComparison.OrdinalIgnoreCase) && mc.TurretAim == "auto")
            foreach (var j in cfg.Joints)
                if (cfg.Links.FirstOrDefault(l => l.Name == j.Child) is { } tl && tl.Groups.Any(g => mc.TurretGroups.Any(t => g == t || g.StartsWith(t + "/") || t.StartsWith(g + "/"))))
                    alias[j.Child] = "base";
        if (mc.Blocker) // slides as part of the base in the same way
            foreach (var j in cfg.Joints)
                if (cfg.Links.FirstOrDefault(l => l.Name == j.Child) is { } bl && bl.Groups.Any(g => mc.BlockerGroups.Any(t => g == t || g.StartsWith(t + "/") || t.StartsWith(g + "/"))))
                    alias[j.Child] = "base";
        if (mc.FlipBar)
            foreach (var j in cfg.Joints)
                if (cfg.Links.FirstOrDefault(l => l.Name == j.Child) is { } fl && fl.Groups.Any(g => mc.FlipBarGroups.Any(t => g == t || g.StartsWith(t + "/") || t.StartsWith(g + "/"))))
                    alias[j.Child] = "base";
        string Resolve(string n) { int guard = 0; while (alias.TryGetValue(n, out var p) && guard++ < 50) n = p; return n; }

        var linkByName = new Dictionary<string, BuiltLink>();
        BuiltLink GetLink(string name)
        {
            name = Resolve(name);
            if (!linkByName.TryGetValue(name, out var l)) linkByName[name] = l = new BuiltLink { Name = name };
            return l;
        }
        GetLink("base");
        var claims = new List<(string group, BuiltLink link, WheelConfig? wheel)>();
        foreach (var w in wheels)
        {
            var wl = new BuiltLink { Name = w.Position, Wheel = w };
            linkByName["wheel:" + w.Position] = wl;
            foreach (var g in w.Groups) claims.Add((g, wl, w));
        }
        foreach (var l in cfg.Links)
            foreach (var g in l.Groups.Where(g => g != "*")) claims.Add((g, GetLink(l.Name), null));
        var star = cfg.Links.FirstOrDefault(l => l.Groups.Contains("*"))?.Name ?? "base";
        foreach (var p in cad.Parts)
        {
            // the most specific (longest) group wins
            var claim = claims.Where(c => Analyzer.InGroup(p, c.group)).OrderByDescending(c => c.group.Length).FirstOrDefault();
            (claim.link ?? GetLink(star)).Parts.Add(p);
        }
        foreach (var (group, link, _) in claims)
            if (!cad.Parts.Any(p => Analyzer.InGroup(p, group)))
                Warnings.Add($"\"{group}\" (link {link.Name}) matches no part in the CAD file.");

        // ---- joints
        var ordered = new List<BuiltLink> { linkByName["base"] };
        foreach (var j in cfg.Joints.Where(j => j.Enabled && j.Type != "fixed"))
        {
            if (!linkByName.ContainsKey(Resolve(j.Child)) || Resolve(j.Child) != j.Child) { Warnings.Add($"Joint {j.Name}: child link {j.Child} has no parts or is fixed."); continue; }
            var child = linkByName[j.Child];
            var parent = GetLink(j.Parent);
            var axis = DirToRobot(Vec3.From(j.Axis)).Normalized();
            if (axis.Length < 0.5) { Warnings.Add($"Joint {j.Name}: axis is zero; it was made fixed."); continue; }
            var bj = new BuiltJoint
            {
                Name = Safe(j.Name), Type = j.Type, Parent = parent, Child = child, Pivot = Frame.ToRobot(Vec3.From(j.PivotMm)), Axis = axis,
                Lower = j.Lower is double lo ? (j.Type == "prismatic" ? lo : Num.Rad(lo)) : null,
                Upper = j.Upper is double hi ? (j.Type == "prismatic" ? hi : Num.Rad(hi)) : null,
                Effort = j.EffortNm, Velocity = j.VelocityRadS, Config = j,
            };
            child.Origin = bj.Pivot;
            Joints.Add(bj);
        }
        foreach (var w in wheels)
        {
            var wl = linkByName["wheel:" + w.Position];
            var axle = DirToRobot(Vec3.From(w.Axis)).Normalized();
            if (axle.Y < 0) axle = -axle; // positive spin rolls the robot forward
            var center = Frame.ToRobot(Vec3.From(w.CenterMm));
            wl.Origin = center;
            Joints.Add(new BuiltJoint
            {
                Name = w.Position, Type = "continuous", Parent = linkByName["base"], Child = wl, Pivot = center, Axis = axle,
                Effort = cfg.Drive.Motor.StallTorqueNm, Velocity = cfg.Drive.Motor.FreeSpeedRpm * 2 * Math.PI / 60, Wheel = w,
            });
        }
        // order: base, then joints' children in tree order
        Links = new List<BuiltLink> { linkByName["base"] };
        void AddChildren(BuiltLink parent)
        {
            foreach (var j in Joints.Where(j => j.Parent == parent && !j.Child.IsWheel)) { if (!Links.Contains(j.Child)) { Links.Add(j.Child); AddChildren(j.Child); } }
        }
        AddChildren(Links[0]);
        foreach (var l in linkByName.Values.Where(l => !l.IsWheel && !Links.Contains(l)))
        {
            if (l.Parts.Count > 0) Warnings.Add($"Link {l.Name} is not connected by any joint; its parts were added to the base.");
            Links[0].Parts.AddRange(l.Parts);
        }
        Links.AddRange(wheels.Select(w => linkByName["wheel:" + w.Position]));
        for (int i = 0; i < Links.Count; i++) Links[i].UrdfName = "unitycomp_" + i;

        // ---- meshes and masses
        double totalVol = Links.Sum(l => l.Parts.Sum(p => p.Volume));
        // a loose screw left lying beside the robot in the CAD would make the robot, and its intake, too wide
        static double Longest(CadPart p) => Math.Max(p.Box.Size.X, Math.Max(p.Box.Size.Y, p.Box.Size.Z));
        var body = Analyzer.BoxOf(cad.Parts.Where(p => Longest(p) >= 30));
        bool Beside(CadPart p) => Enumerable.Range(0, 3).Any(i => p.Box.Min[i] > body.Max[i] + 30 || p.Box.Max[i] < body.Min[i] - 30);
        var strays = cad.Parts.Any(p => Longest(p) >= 30) ? cad.Parts.Where(p => Longest(p) < 15 && Beside(p)).ToHashSet() : new();
        if (strays.Count > 0)
        {
            var note = $"Left out {strays.Count} tiny part(s) lying away from the robot in the CAD: {string.Join(", ", strays.Take(5).Select(p => p.Label))}.";
            Warnings.Add(note); log("  " + note);
        }
        foreach (var l in Links)
        {
            if (l.IsWheel)
            {
                l.MassKg = Math.Max(0.05, cfg.RobotMassKg * l.Parts.Sum(p => p.Volume) / Math.Max(totalVol, 1));
                l.CenterOfMass = l.Origin;
                continue; // the game draws its own wheels
            }
            var m = new Mesh();
            foreach (var p in l.Parts.Where(p => !strays.Contains(p))) m.Append(PartMesh(p).Transformed(Frame.ToRobot));
            int before = m.Triangles;
            double grid = cfg.SimplifyGridMm;
            var simple = m.Simplified(grid);
            while (simple.Triangles > cfg.MaxTrianglesPerLink && grid < 50) { grid *= 1.5; simple = m.Simplified(grid); }
            if (grid > cfg.SimplifyGridMm && cfg.SimplifyGridMm > 0) Warnings.Add($"{l.Name}: mesh simplified on a {grid:0.#} mm grid to stay under {cfg.MaxTrianglesPerLink} triangles.");
            l.Mesh = simple;
            if (l == Links[0]) MovingLast(l, strays, grid);
            double vol = l.Parts.Sum(p => p.Volume);
            l.MassKg = Math.Max(0.01, cfg.RobotMassKg * vol / Math.Max(totalVol, 1));
            l.CenterOfMass = vol > 0 ? l.Parts.Aggregate(Vec3.Zero, (a, p) => a + Frame.ToRobot(p.Center) * p.Volume) / vol : l.Mesh.Bounds().Center;
            log($"  link {l.UrdfName} ({l.Name}): {l.Parts.Count} solids, {before:N0} → {simple.Triangles:N0} triangles, {l.MassKg:0.00} kg");
        }
        foreach (var j in Joints.Where(j => j.Config != null))
        {
            // radius of the shaft, for the joint test's "touching at the pivot is fine" zone
            var cyl = j.Child.Parts.SelectMany(p => p.Cylinders).Where(c => Frame.ToRobot(c.PointV).DistanceToLine(j.Pivot, j.Axis) < 1 && Math.Abs(DirToRobot(c.AxisV).Dot(j.Axis)) > 0.999).OrderBy(c => c.Radius).FirstOrDefault();
            if (cyl != null) j.PivotRadius = cyl.Radius;
        }
    }

    /// <summary>Puts the flip-down bar's, the blocker's and then the turret's triangles at the end of the base's mesh, so that a game can tell them apart by their number.</summary>
    void MovingLast(BuiltLink body, HashSet<CadPart> strays, double grid)
    {
        var m = cfg.ForGame();
        TurretTriangles = BlockerTriangles = 0;
        BlockerBoxes.Clear();
        Bar = null;
        var turns = Turning(body, strays, m);
        var slides = m.Blocker ? body.Parts.Where(p => !strays.Contains(p) && !turns.Contains(p) && m.BlockerGroups.Any(g => Analyzer.InGroup(p, g))).ToHashSet() : new();
        if (m.Blocker && (slides.Count == 0 || m.BlockerTravelMm <= 0))
        {
            Warnings.Add("I couldn't tell which parts slide up as the blocker, so it stays still in the game. Put them in mechanisms.blockerGroups and how far they go in mechanisms.blockerTravelMm, or run this again and pick them from the list.");
            slides.Clear();
        }
        var swings = m.FlipBar ? body.Parts.Where(p => !strays.Contains(p) && !turns.Contains(p) && !slides.Contains(p) && m.FlipBarGroups.Any(g => Analyzer.InGroup(p, g))).ToHashSet() : new();
        if (m.FlipBar && (swings.Count == 0 || m.FlipBarDegrees <= 0 || m.FlipBarPivotMm is not { Length: 3 }))
        {
            Warnings.Add("I couldn't tell which parts swing down as the flip-down bar, or where its hinge is, so it stays folded in the game. Run this again and pick its arms from the list, or fill in the flipBar settings under mechanisms.");
            swings.Clear();
        }
        if (turns.Count + slides.Count + swings.Count == 0) return;
        Mesh Of(IEnumerable<CadPart> ps) { var x = new Mesh(); foreach (var p in ps) x.Append(PartMesh(p).Transformed(Frame.ToRobot)); return x.Simplified(grid); }
        body.Mesh = Of(body.Parts.Where(p => !strays.Contains(p) && !turns.Contains(p) && !slides.Contains(p) && !swings.Contains(p)));
        if (swings.Count > 0) AddBar(body, swings, m, Of(swings));
        if (slides.Count > 0)
        {
            var blocker = Of(slides);
            body.Mesh.Append(blocker);
            BlockerTriangles = blocker.Triangles;
            BlockerBoxes = slides.Select(p => { var b = Box3.None; b.Add(Frame.ToRobot(p.Box.Min)); b.Add(Frame.ToRobot(p.Box.Max)); return b; })
                .Where(b => Math.Max(b.Size.X, Math.Max(b.Size.Y, b.Size.Z)) >= 15).OrderByDescending(b => b.Size.X * b.Size.Y + b.Size.Y * b.Size.Z + b.Size.X * b.Size.Z).Take(24).ToList();
            log($"  blocker: {slides.Count} solids, {BlockerTriangles:N0} triangles, slides up {m.BlockerTravelMm:0} mm");
        }
        if (turns.Count == 0) return;
        var turret = Of(turns);
        body.Mesh.Append(turret);
        TurretTriangles = turret.Triangles;
        TurretPivot = Frame.ToRobot(Vec3.From(m.TurretPivotMm!));
        log($"  turret: {turns.Count} solids, {TurretTriangles:N0} triangles, turns about {TurretPivot} (forward, left, up)");
    }

    void AddBar(BuiltLink body, HashSet<CadPart> swings, MechanismsConfig m, Mesh mesh)
    {
        Box3 In(CadPart p) { var b = Box3.None; b.Add(Frame.ToRobot(p.Box.Min)); b.Add(Frame.ToRobot(p.Box.Max)); return b; }
        var bar = new BuiltBar { Triangles = mesh.Triangles, Pivot = Frame.ToRobot(Vec3.From(m.FlipBarPivotMm!)), Side = m.FlipBarSide, Degrees = m.FlipBarDegrees };
        var way = FlipBar.Way(bar.Side);
        foreach (var p in swings)
        {
            var b = In(p);
            double wide = Math.Abs(way.X) > 0.5 ? b.Size.Y : b.Size.X, deep = Math.Abs(way.X) > 0.5 ? b.Size.X : b.Size.Y;
            var line = p.Cylinders.OrderByDescending(c => c.Area).FirstOrDefault(c => Math.Abs((Frame.ToRobot(c.PointV + c.AxisV) - Frame.ToRobot(c.PointV)).Dot(Vec3.UnitZ.Cross(way))) > 0.995);
            var at = b.Center;
            if (line != null) { var l = Frame.ToRobot(line.PointV); at = Math.Abs(way.X) > 0.5 ? new(l.X, at.Y, l.Z) : new(at.X, l.Y, l.Z); }
            if ((FlipBar.IsRoller(p) || line != null && FlipBar.IsRound(deep, b.Size.Z, wide, (at - b.Center).Length)) && Math.Max(deep, b.Size.Z) is >= 16 and <= 160)
            {
                bar.Rollers.Add(new(at, Math.Max(deep, b.Size.Z) / 2, wide));
            }
            else if (Math.Max(b.Size.X, Math.Max(b.Size.Y, b.Size.Z)) >= 15) bar.Boxes.Add(b);
        }
        bar.Boxes = bar.Boxes.OrderByDescending(b => b.Size.X * b.Size.Y + b.Size.Y * b.Size.Z + b.Size.X * b.Size.Z).Take(16).ToList();
        var down = mesh.V.Select(v => FlipBar.Swung(v, bar.Pivot, bar.Side, bar.Degrees)).ToList();
        bar.LowWhenDown = down.Min(v => v.Z);
        bar.ReachWhenDown = down.Max(v => (v - bar.Pivot).Dot(way));
        body.Mesh.Append(mesh);
        Bar = bar;
        log($"  flip-down bar: {swings.Count} solids, {bar.Triangles:N0} triangles, {bar.Rollers.Count} roller(s), swings {bar.Degrees:0} degrees to the {bar.Side} about {bar.Pivot} (forward, left, up)");
    }

    HashSet<CadPart> Turning(BuiltLink body, HashSet<CadPart> strays, MechanismsConfig m)
    {
        if (!string.Equals(m.Shoot, Mechanisms.Turret, StringComparison.OrdinalIgnoreCase) || m.TurretAim != "auto") return new();
        var turns = body.Parts.Where(p => !strays.Contains(p) && m.TurretGroups.Any(g => Analyzer.InGroup(p, g))).ToHashSet();
        if (turns.Count == 0 || m.TurretPivotMm is not { Length: 3 })
        {
            Warnings.Add("I couldn't tell which parts are the turret, so it won't turn in the game and it shoots one way. Put their assembly in mechanisms.turretGroups and a point on the line it turns about in mechanisms.turretPivotMm, then build again.");
            return new();
        }
        return turns;
    }

    /// <summary>The middle of the shooter's wheels, or of all its parts when none is called a wheel (robot frame, mm). Null when no part is named like a shooter.</summary>
    Vec3? ShooterAt()
    {
        var names = cfg.Mechanisms.ShooterParts;
        var parts = cad.Parts.Where(p => names.Any(g => Analyzer.InGroup(p, g))).ToList();
        var round = parts.Where(p => System.Text.RegularExpressions.Regex.IsMatch(p.Label, "wheel", System.Text.RegularExpressions.RegexOptions.IgnoreCase)).ToList();
        if (round.Count > 0) parts = round;
        return parts.Count == 0 ? null : Frame.ToRobot(Analyzer.BoxOf(parts).Center);
    }

    (Vec3 at, double radius)? Lane(double[]? flywheel) => flywheel is { Length: 4 } f ? (Frame.ToRobot(Vec3.From(f)), f[3]) : null;

    public Vec3 DirToRobot(Vec3 cadDir) => Frame.DirToRobot(cadDir);

    static string Safe(string s)
    {
        var sb = new StringBuilder();
        foreach (var ch in s) sb.Append(char.IsLetterOrDigit(ch) || ch == '_' || ch == '-' ? ch : '_');
        return sb.Length == 0 ? "joint" : sb.ToString();
    }

    /// <summary>Where the robot stands in the CAD: on the floor between its wheels.</summary>
    public static RobotFrame FrameOf(RobotConfig cfg, ExtractResult cad)
    {
        var f = new RobotFrame { Up = Analyzer.ParseAxis(cfg.UpAxis), Forward = Analyzer.ParseAxis(cfg.ForwardAxis) };
        if (Math.Abs(f.Up.Dot(f.Forward)) > 0.1) throw new InvalidDataException("upAxis and forwardAxis must be different axes");
        f.Left = f.Up.Cross(f.Forward);
        var wheels = cfg.Drive.Wheels;
        if (wheels.Count > 0)
        {
            var c = wheels.Select(w => Vec3.From(w.CenterMm)).Aggregate(Vec3.Zero, (a, b) => a + b) / wheels.Count;
            double floor = wheels.Min(w => Vec3.From(w.CenterMm).Dot(f.Up) - w.RadiusMm);
            f.Origin = c - f.Up * (c.Dot(f.Up) - floor);
        }
        else
        {
            var all = Analyzer.BoxOf(cad.Parts); var c = all.Center;
            f.Origin = c - f.Up * (c.Dot(f.Up) - Math.Min(all.Min.Dot(f.Up), all.Max.Dot(f.Up)));
        }
        return f;
    }

    // ------------------------------------------------------------------ writing

    public string GameFolderPath()
    {
        var name = GameFolder.CleanName(cfg.RobotName);
        var root = string.IsNullOrWhiteSpace(cfg.OutputFolder) ? Path.GetDirectoryName(Path.GetFullPath(cfg.StepFile))! : cfg.OutputFolder;
        return Path.Combine(root, name + " game folder");
    }

    /// <summary>
    /// Robot frame (x forward, y left, z up, mm) to the game's frame: y up, front = −z, left = −x
    /// (the game turns the robot half way round when it loads it).
    /// </summary>
    public static Vec3 ToGame(Vec3 r) => new(-r.Y, r.Z, -r.X);

    public string Write()
    {
        var dir = GameFolderPath();
        if (Directory.Exists(dir))
            foreach (var f in Directory.GetFiles(dir).Where(f => f.EndsWith(".stl", StringComparison.OrdinalIgnoreCase) || GameFolder.IsRobotFile(f)))
                File.Delete(f);
        Directory.CreateDirectory(dir);
        // Every STL is in millimetres in the robot's own frame (not the link's): that is what the game reads.
        foreach (var l in Links.Where(l => !l.IsWheel))
            l.Mesh.Transformed(ToGame).WriteBinaryStl(Path.Combine(dir, l.UrdfName + ".stl"), $"STLB RobotImporter {l.Name}");
        var text = Urdf();
        foreach (var name in GameFolder.FileNames(cfg.FileVersion)) File.WriteAllText(Path.Combine(dir, name), text, new UTF8Encoding(false));
        return dir;
    }

    /// <summary>The game's drive slots. Its names are for a robot facing the other way, so "frontLeft" is the real back-right wheel.</summary>
    public static readonly Dictionary<string, int> DriveSlot = new() { ["frontLeft"] = 0, ["backLeft"] = 1, ["frontRight"] = 2, ["backRight"] = 3 };

    /// <summary>The game's name for the wheel at this corner (robot frame).</summary>
    public static string GameCorner(Vec3 robotPos)
    {
        var g = ToGame(robotPos);
        return (g.Z > 0 ? "front" : "back") + (g.X > 0 ? "Left" : "Right");
    }

    public string Urdf()
    {
        string F(double v) => Num.F(v, 4);
        string V(Vec3 v) => $"{F(v.X)} {F(v.Y)} {F(v.Z)}";
        string Esc(string s) => System.Security.SecurityElement.Escape(s) ?? "";
        var sb = new StringBuilder();
        sb.Append("<?xml version=\"1.0\" ?>\n");
        // games skip attributes they don't know. "version" and "ImporterVersion" are taken: VRS's own importer uses them for something else
        sb.Append($"<robot name=\"{Esc(GameFolder.CleanName(cfg.RobotName))}\" fileVersion=\"{cfg.FileVersion}\">\n");
        foreach (var l in Links.Where(l => !l.IsWheel))
            sb.Append($"\t<link name=\"{l.UrdfName}\">\n\t\t<mass value=\"{l.MassKg:0.000}\"/>\n\t</link>\n");

        // wheels all sit at the height of the lowest one: the game's wheels are rigid
        var wheelJoints = Joints.Where(j => j.Wheel != null).ToList();
        double wheelZ = wheelJoints.Count > 0 ? wheelJoints.Min(j => j.Pivot.Z) : 0;
        var motors = new List<(int slot, string xml)>();
        var servos = new List<string>();
        var mechMotors = new List<string>();
        int n = 0;
        var gm = cfg.Drive.Motor;
        string Motor(string name, int index, string powered) =>
            $"\t<motor name=\"{Esc(name)}\" index=\"{index}\" brand=\"{gm.GameBrand}\" ratio=\"{gm.GameRatio}\"><override rpm=\"{F(gm.FreeSpeedRpm)}\" torque=\"{F(gm.GameTorque)}\" encoder=\"{F(gm.EncoderTicksPerRev)}\"/><powered joints=\"{powered}\"/></motor>\n";
        var used = new HashSet<string>();
        foreach (var j in Joints)
        {
            j.Name = "unityjoint_" + n++;
            var origin = j.Pivot;
            if (j.Wheel != null) origin = new Vec3(origin.X, origin.Y, wheelZ);
            var g = ToGame(origin) / 10; // cm
            sb.Append($"\t<joint name=\"{j.Name}\" type=\"{(j.Type == "prismatic" ? "prismatic" : "revolute")}\">\n");
            sb.Append($"\t\t<parent link=\"{j.Parent.UrdfName}\"/>\n\t\t<child link=\"{j.Child.UrdfName}\"/>\n");
            if (j.Wheel is { } w)
            {
                var axis = new Vec3(g.X > 0 ? -1 : 1, 0, 0); // points inward
                sb.Append($"\t\t<axis xyz=\"{V(axis)}\"/>\n\t\t<origin xyz=\"{V(g)}\"/>\n");
                sb.Append($"\t\t<limit lower=\"\" upper=\"\"/>\n\t\t<wheel type=\"{Esc(w.GameWheelType)}\" offset=\"+/0\" color=\"#5A88FF/#231F20\"/>\n");
                var corner = GameCorner(origin);
                if (used.Add(corner))
                    motors.Add((DriveSlot[corner], Motor(corner, DriveSlot[corner], $"{j.Name} {(corner.EndsWith("Right") ? "-" : "+")} 1")));
                else Warnings.Add($"Two wheels are at the game's {corner} corner; {w.Position} gets no motor.");
            }
            else
            {
                var axis = ToGame(j.Axis).Normalized();
                sb.Append($"\t\t<axis xyz=\"{V(axis)}\"/>\n\t\t<origin xyz=\"{V(g)}\"/>\n");
                bool limited = j.Type != "continuous" && j.Lower != null && j.Upper != null;
                // limits: radians for revolute, cm for prismatic
                string lo = limited ? F(j.Type == "prismatic" ? j.Lower!.Value / 10 : j.Lower!.Value) : "";
                string hi = limited ? F(j.Type == "prismatic" ? j.Upper!.Value / 10 : j.Upper!.Value) : "";
                sb.Append($"\t\t<limit lower=\"{lo}\" upper=\"{hi}\"/>\n");
                var label = j.Config?.Name ?? j.Child.Name;
                if (j.Type == "revolute" && limited) servos.Add($"\t<servo name=\"{Esc(label)}\" index=\"{servos.Count}\" brand=\"0\" ratio=\"0\" continuous=\"false\"><override rpm=\"0.5\" torque=\"13.5\"/><powered joints=\"{j.Name} + 1\"/></servo>\n");
                else mechMotors.Add(label + "\u0001" + j.Name);
            }
            sb.Append("\t</joint>\n");
        }
        foreach (var (_, xml) in motors.OrderBy(m => m.slot)) sb.Append(xml);

        // picking up and shooting: invisible boxes run by motors 4 (intake) and 5 (shooter)
        var shapePoints = Links.Where(l => !l.IsWheel).SelectMany(l => l.Mesh.V);
        var wheelCentres = wheelJoints.Select(j => new Vec3(j.Pivot.X, j.Pivot.Y, wheelZ));
        Mech = Mechanisms.Make(cfg.ForGame(), shapePoints, wheelCentres,
            (name, slot) => $"\t<motor name=\"{name}\" index=\"{slot}\" brand=\"3\" ratio=\"20\"><override rpm=\"300\" torque=\"297.4\" encoder=\"560\"/><powered joints=\"\"/></motor>\n",
            TurretTriangles > 0 ? (TurretPivot, TurretTriangles) : null, cfg.IsV0, (BlockerTriangles, BlockerBoxes), Lane(cfg.Mechanisms.PollenFlywheelMm), Lane(cfg.Mechanisms.NectarFlywheelMm), Bar,
            Pockets.Find(cfg.ForGame(), Frame, cad, p => cfg.Drive.Wheels.Any(w => w.Groups.Any(g => Analyzer.InGroup(p, g)))), ShooterAt());
        foreach (var pr in Mech.Problems) Warnings.Add(pr);
        foreach (var mx in Mech.Motors) sb.Append(mx);
        var taken = new HashSet<int>(Enumerable.Range(4, Mech.Motors.Count));
        int k = 4;
        foreach (var mm in mechMotors)
        {
            var parts = mm.Split('\u0001');
            while (taken.Contains(k)) k++;
            if (k >= Motors) { Warnings.Add($"{NoMotor} {parts[0]} (the game has {Motors}: the wheels use 4, and the intake, shooters and turret {Mech.Motors.Count})."); continue; }
            sb.Append(Motor(parts[0], k++, $"{parts[1]} + 1"));
        }
        foreach (var s in servos) sb.Append(s);
        sb.Append(Mechanisms.Xml(Mech));
        sb.Append("</robot>\n");
        return sb.ToString();
    }
}
