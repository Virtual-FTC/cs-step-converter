using System.Text.RegularExpressions;

namespace RobotImporter;

/// <summary>The robot's own axes, found from the wheels: X forward, Y left, Z up (the URDF convention), origin on the floor between the wheels.</summary>
public sealed class RobotFrame
{
    public Vec3 Forward = Vec3.UnitY, Left = -Vec3.UnitX, Up = Vec3.UnitZ, Origin = Vec3.Zero; // CAD mm
    public Vec3 ToRobot(Vec3 cad) { var d = cad - Origin; return new(d.Dot(Forward), d.Dot(Left), d.Dot(Up)); }
    public Vec3 DirToRobot(Vec3 cad) => new(cad.Dot(Forward), cad.Dot(Left), cad.Dot(Up));
}

/// <summary>Finds wheels, motors, the robot's axes and likely joints in the extracted CAD parts, and writes the first config file.</summary>
public sealed class Analyzer
{
    readonly ExtractResult cad;
    readonly Action<string> log;
    public readonly List<string> Findings = new();

    static readonly Regex WheelName = new(@"wheel|mecanum|omni|roller|traction|grip ?wheel", RegexOptions.IgnoreCase);
    static readonly Regex MecanumName = new(@"mecanum|roller", RegexOptions.IgnoreCase);
    static readonly Regex MotorName = new(@"motor|5202|5203|5204|yellow ?jacket|hd ?hex|core ?hex|ultra ?planetary|neverest|rev-41-|am-?\d{4}|gearmotor", RegexOptions.IgnoreCase);
    static readonly Regex MechanismName = new(@"arm|lift|slide|claw|intake|wrist|elbow|shoulder|pivot|turret|flip|bucket|grip|outtake|linkage|hinge|elevator|extension|viper|cascade|deposit|scoring", RegexOptions.IgnoreCase);
    static readonly Regex SpinName = new(@"roller|spinner|brush|flywheel", RegexOptions.IgnoreCase);
    static readonly Regex SwingName = new(@"arm|lift|slide|claw|wrist|elbow|shoulder|pivot|turret|flip|bucket|grip|linkage|hinge|elevator|extension", RegexOptions.IgnoreCase);
    static readonly Regex SlideName = new(@"slide|lift|elevator|viper|cascade|extension|linear", RegexOptions.IgnoreCase);

    public Analyzer(ExtractResult cad, Action<string> log) { this.cad = cad; this.log = log; }

    // ------------------------------------------------------------------ assembly tree helpers

    /// <summary>Every assembly node (path prefix) with the parts under it.</summary>
    public Dictionary<string, List<CadPart>> Nodes()
    {
        var nodes = new Dictionary<string, List<CadPart>>();
        foreach (var p in cad.Parts)
        {
            var parts = p.Path.Append(p.Label).ToList();
            for (int i = 1; i <= parts.Count; i++)
            {
                var key = string.Join("/", parts.Take(i));
                if (!nodes.TryGetValue(key, out var l)) nodes[key] = l = new();
                l.Add(p);
            }
        }
        return nodes;
    }

    public static bool InGroup(CadPart p, string group) =>
        group == "*" || p.FullPath == group || p.FullPath.StartsWith(group + "/", StringComparison.Ordinal);

    public static Box3 BoxOf(IEnumerable<CadPart> parts) { var b = Box3.None; foreach (var p in parts) b.Add(p.Box); return b; }

    public static Vec3 ParseAxis(string s) => s.Trim().ToUpperInvariant() switch
    {
        "+X" or "X" => Vec3.UnitX, "-X" => -Vec3.UnitX,
        "+Y" or "Y" => Vec3.UnitY, "-Y" => -Vec3.UnitY,
        "+Z" or "Z" => Vec3.UnitZ, "-Z" => -Vec3.UnitZ,
        _ => throw new FormatException($"Axis \"{s}\" must be one of +X -X +Y -Y +Z -Z or auto"),
    };
    public static string AxisName(Vec3 v)
    {
        int k = Math.Abs(v.X) >= Math.Abs(v.Y) && Math.Abs(v.X) >= Math.Abs(v.Z) ? 0 : Math.Abs(v.Y) >= Math.Abs(v.Z) ? 1 : 2;
        return (v[k] >= 0 ? "+" : "-") + "XYZ"[k];
    }
    static Vec3 Basis(int k) => k == 0 ? Vec3.UnitX : k == 1 ? Vec3.UnitY : Vec3.UnitZ;

    // ------------------------------------------------------------------ wheels

    public sealed class WheelGuess
    {
        public string Node = "";
        public List<CadPart> Parts = new();
        public int AxisIndex;          // CAD axis the wheel turns about
        public Vec3 Center;
        public double Radius, Width;
        public bool Mecanum;
        public double Score;
    }

    WheelGuess? AsWheel(string node, List<CadPart> parts)
    {
        var b = BoxOf(parts);
        var s = b.Size;
        int k = s.X <= s.Y && s.X <= s.Z ? 0 : s.Y <= s.Z ? 1 : 2;
        double w = s[k], a = s[(k + 1) % 3], c = s[(k + 2) % 3];
        double d = Math.Max(a, c);
        bool named = WheelName.IsMatch(node);
        if (d < 40 || d > 220) return null;
        if (Math.Abs(a - c) / d > 0.12) return null;
        if (w > 0.9 * d) return null;
        if (w < (named ? 0.08 : 0.15) * d) return null; // gears and sprockets are thin
        double vol = parts.Sum(p => p.Volume);
        double fill = vol / (Math.PI * d * d / 4 * w);
        if (fill > 1.05 || fill < (named ? 0.05 : 0.12)) return null; // square plates overfill a disc
        // something round about that axis: a cylinder face, many rollers, or a name
        var axis = Basis(k);
        bool round = parts.SelectMany(p => p.Cylinders).Any(cy => Math.Abs(cy.AxisV.Dot(axis)) > 0.99 && cy.Radius > d * 0.15);
        bool rollers = CountSimilar(parts) >= 6;
        if (!round && !rollers && !named) return null;
        return new WheelGuess
        {
            Node = node, Parts = parts, AxisIndex = k, Center = b.Center, Radius = d / 2, Width = w,
            Mecanum = MecanumName.IsMatch(node) || rollers || parts.Any(p => MecanumName.IsMatch(p.Label)),
            Score = (named ? 2 : 0) + (rollers ? 2 : 0) + (round ? 1 : 0),
        };
    }

    /// <summary>Named like something that swings or slides. An "intake roller" isn't: it spins on its shaft, and its frame would hit the robot if it swung.</summary>
    static readonly Regex DriveName = new(@"pinion|\bgear|pulley|sprocket|belt|chain", RegexOptions.IgnoreCase); // "Slide pinion": it drives the slide, but isn't the slide
    public static bool IsDrivenJoint(string name) => MechanismName.IsMatch(name) && !DriveName.IsMatch(name) && (!SpinName.IsMatch(name) || SwingName.IsMatch(name));

    /// <summary>Largest number of parts with nearly the same volume (rollers).</summary>
    static int CountSimilar(List<CadPart> parts)
    {
        int best = 0;
        foreach (var p in parts)
        {
            if (p.Volume <= 0) continue;
            int n = parts.Count(q => Math.Abs(q.Volume - p.Volume) / p.Volume < 0.03);
            best = Math.Max(best, n);
        }
        return best;
    }

    public List<WheelGuess> FindWheelCandidates()
    {
        var nodes = Nodes();
        var root = BoxOf(cad.Parts);
        var found = new List<WheelGuess>();
        foreach (var (node, parts) in nodes.OrderBy(n => n.Key.Count(ch => ch == '/')))
        {
            if (parts.Count == cad.Parts.Count && cad.Parts.Count > 1) continue; // the whole robot
            if (found.Any(f => node.StartsWith(f.Node + "/", StringComparison.Ordinal))) continue; // inside a wheel already
            var g = AsWheel(node, parts);
            if (g == null) continue;
            // the CAD says that it spins about its middle
            if (cad.Joints?.Any(j => j.Child == node && !j.Slides && j.Lower == null && Math.Abs(j.AxisV.Dot(Basis(g.AxisIndex))) > 0.99 && g.Center.DistanceToLine(Vec3.From(j.Point), j.AxisV) < g.Radius * 0.1) == true) g.Score += 4;
            found.Add(g);
        }
        // Loose parts (flat STEP files): pull in rollers etc. that sit inside each wheel's disc
        foreach (var g in found)
        {
            var axis = Basis(g.AxisIndex);
            foreach (var p in cad.Parts)
            {
                if (g.Parts.Contains(p) || found.Any(o => o != g && o.Parts.Contains(p))) continue;
                var c = p.Box.Center;
                double radial = c.DistanceToLine(g.Center, axis), along = Math.Abs((c - g.Center).Dot(axis));
                var ps = p.Box.Size;
                if (radial < g.Radius * 1.02 && along < g.Width / 2 + 2 && Math.Max(ps.X, Math.Max(ps.Y, ps.Z)) < g.Radius * 2.05
                    && p.Box.DistanceTo(g.Center) < g.Radius && !MotorName.IsMatch(p.FullPath))
                    g.Parts.Add(p);
            }
            var b = BoxOf(g.Parts);
            g.Center = b.Center;
            g.Mecanum |= CountSimilar(g.Parts) >= 6;
        }
        _ = root;
        return found;
    }

    // ------------------------------------------------------------------ frame + 4 drive wheels

    public (RobotFrame frame, List<WheelGuess> wheels) FindDrive(RobotConfig cfg)
    {
        var cands = FindWheelCandidates();
        log($"Found {cands.Count} round part(s) that could be wheels.");
        var all = BoxOf(cad.Parts);
        var frame = new RobotFrame();
        List<WheelGuess> drive = new();

        if (cands.Count == 0)
        {
            Findings.Add("PROBLEM: no wheels were found. Check that the wheels are in the CAD file as solids.");
            frame.Up = cfg.UpAxis == "auto" ? Vec3.UnitZ : ParseAxis(cfg.UpAxis);
            frame.Forward = cfg.ForwardAxis == "auto" ? (Math.Abs(frame.Up.Y) > 0.5 ? Vec3.UnitZ : Vec3.UnitY) : ParseAxis(cfg.ForwardAxis);
            frame.Left = frame.Up.Cross(frame.Forward);
            var cc = all.Center;
            frame.Origin = cc - frame.Up * (cc.Dot(frame.Up) - Lowest(all, frame.Up));
            return (frame, drive);
        }

        // Up: the direction in which the most wheels sit at the bottom of the robot
        var ups = new List<Vec3>();
        if (cfg.UpAxis != "auto") ups.Add(ParseAxis(cfg.UpAxis));
        else
            for (int k = 0; k < 3; k++) { ups.Add(Basis(k)); ups.Add(-Basis(k)); }
        Vec3 bestUp = ups[0]; List<WheelGuess> bestFloor = new(); double bestScore = -1;
        foreach (var up in ups)
        {
            double floor = Lowest(all, up);
            var onFloor = cands.Where(c => Math.Abs(Basis(c.AxisIndex).Dot(up)) < 0.1 &&
                                           Math.Abs(Lowest(BoxOf(c.Parts), up) - floor) < Math.Max(3, c.Radius * 0.15)).ToList();
            // a drive is up to four wheels of one size on parallel axles; other round parts at that height don't count
            var set = onFloor.Select(c => onFloor.Where(o => o.AxisIndex == c.AxisIndex && Math.Abs(o.Radius - c.Radius) / c.Radius < 0.12)
                .OrderByDescending(o => o.Score).Take(4).ToList()).OrderByDescending(s => s.Count).ThenByDescending(s => s.Sum(o => o.Score)).FirstOrDefault() ?? new();
            double score = set.Count * 10 + set.Sum(c => c.Score) + (up == Vec3.UnitZ ? 0.5 : up == Vec3.UnitY ? 0.3 : 0);
            if (onFloor.Count >= 1 && score > bestScore) { bestScore = score; bestUp = up; bestFloor = onFloor; }
        }
        frame.Up = bestUp;
        if (bestFloor.Count == 0) bestFloor = cands;

        // Same size and the most common axle direction
        var groups = bestFloor.GroupBy(c => c.AxisIndex).OrderByDescending(g => g.Count()).First().ToList();
        var typical = groups.OrderBy(c => c.Radius).ElementAt(groups.Count / 2).Radius;
        var same = groups.Where(c => Math.Abs(c.Radius - typical) / typical < 0.12).ToList();
        if (same.Count > 4)
        {
            // keep the four corner wheels
            var mid = BoxOf(same.SelectMany(s => s.Parts)).Center;
            var lat = Basis(same[0].AxisIndex);
            var fwdAxis = frame.Up.Cross(lat);
            var sides = same.GroupBy(c => (c.Center - mid).Dot(lat) > 0);
            same = sides.SelectMany(s => new[] { s.MaxBy(c => (c.Center - mid).Dot(fwdAxis))!, s.MinBy(c => (c.Center - mid).Dot(fwdAxis))! }).Distinct().ToList();
            Findings.Add($"More than four wheels were found; using the four at the corners: {string.Join(", ", same.Select(s => s.Node))}.");
        }
        drive = same;

        var axle = Basis(drive[0].AxisIndex);
        if (cfg.ForwardAxis != "auto") frame.Forward = ParseAxis(cfg.ForwardAxis);
        else
        {
            // Forward is across the axles. Its sign can't be known from the wheels alone: we take the CAD's
            // positive direction, unless a part named like an intake or claw sits clearly at the other end.
            // Many teams' parts are only numbers, so without a name we look for the intake's row of small wheels.
            var f = frame.Up.Cross(axle);
            int k = Math.Abs(f.X) > 0.5 ? 0 : Math.Abs(f.Y) > 0.5 ? 1 : 2;
            var fwd = Basis(k);
            var front = cad.Parts.Where(p => Regex.IsMatch(p.FullPath, "intake|claw|grip|front", RegexOptions.IgnoreCase)).ToList();
            double c = front.Count > 0 ? BoxOf(front).Center.Dot(fwd) - BoxOf(drive.SelectMany(d => d.Parts)).Center.Dot(fwd) : 0;
            if (Math.Abs(c) > 20)
            {
                if (c < 0) fwd = -fwd;
                cfg.FrontSure = true;
            }
            else if (IntakeRow.Find(cad.Parts, drive.SelectMany(d => d.Parts), frame.Up, fwd, axle) is { } row)
            {
                if (row.End < 0) fwd = -fwd;
                cfg.FrontSure = true;
                Findings.Add($"Front: no part's name says which end is the front, but {row.Count} small wheels ({row.Label}) sit in a row at the CAD's {AxisName(fwd)} end, like an intake. I made that end the front.");
            }
            else cfg.FrontSure = false;
            frame.Forward = fwd;
        }
        if (Math.Abs(frame.Forward.Dot(frame.Up)) > 0.1) throw new InvalidDataException("forwardAxis and upAxis in the config point the same way");
        frame.Left = frame.Up.Cross(frame.Forward);
        var wc = drive.Select(d => d.Center).Aggregate(Vec3.Zero, (a, b) => a + b) / drive.Count;
        double floorAt = drive.Min(d => Lowest(BoxOf(d.Parts), frame.Up));
        frame.Origin = wc - frame.Up * (wc.Dot(frame.Up) - floorAt);
        return (frame, drive);
    }

    /// <summary>Height of the lowest point of a box, measured along up (up is a ± CAD axis).</summary>
    static double Lowest(Box3 b, Vec3 up) => Math.Min(b.Min.Dot(up), b.Max.Dot(up));

    public static string PositionName(RobotFrame f, Vec3 centerCad)
    {
        var r = f.ToRobot(centerCad);
        return (r.X >= 0 ? "front" : "back") + (r.Y >= 0 ? "left" : "right");
    }

    /// <summary>Roller handedness from the roller parts' axes: "left" when the roller touching the floor runs front-left to back-right… see README.</summary>
    public static (string hand, int votes) RollerHand(List<CadPart> parts, Vec3 wheelCenter, Vec3 axleLeft, RobotFrame frame)
    {
        if (parts.Count < 6) return ("unknown", 0);
        // rollers: the biggest set of parts with the same volume
        var rollers = parts.GroupBy(p => Math.Round(Math.Log(Math.Max(p.Volume, 1e-6)) * 30)).OrderByDescending(g => g.Count()).First().ToList();
        if (rollers.Count < 6) return ("unknown", 0);
        int plus = 0, minus = 0;
        foreach (var r in rollers)
        {
            Vec3 e;
            var cyl = r.Cylinders.OrderByDescending(c => c.Area).FirstOrDefault();
            if (cyl != null) e = cyl.AxisV;
            else if (r.InertiaAxes != null && r.InertiaMoments != null)
            {
                int i = Array.IndexOf(r.InertiaMoments, r.InertiaMoments.Min());
                e = Vec3.From(r.InertiaAxes[i]).Normalized();
            }
            else continue;
            var radial = r.Center - wheelCenter;
            radial = (radial - axleLeft * radial.Dot(axleLeft)).Normalized();
            if (radial.Length < 0.5) continue;
            double sin = e.Dot(radial.Cross(axleLeft)), cos = e.Dot(axleLeft);
            if (Math.Abs(sin) < 0.2 || Math.Abs(cos) < 0.2) continue; // not a tilted roller
            if (sin * cos > 0) plus++; else minus++;
        }
        if (plus + minus < 4) return ("unknown", plus + minus);
        // floor roller axis = L cos + F sin  (see README): sin*cos>0 -> runs front-left / back-right
        return (plus > minus ? "left" : "right", Math.Max(plus, minus));
    }

    // ------------------------------------------------------------------ motors

    static readonly Regex MotorHolder = new(@"plate|mount|bracket|holder|stand-?off|pulley|sprocket|cover|guard|spacer|clamp|adapt|screw|bolt|wire|cable|controller", RegexOptions.IgnoreCase);

    public sealed class MotorGuess { public string Node = ""; public List<CadPart> Parts = new(); public Vec3 AxisPoint; public Vec3 Axis; public double Radius; }

    public List<MotorGuess> FindMotors(Vec3 axle)
    {
        var nodes = Nodes();
        var named = nodes.Where(n => MotorName.IsMatch(n.Key.Split('/').Last())).Select(n => n.Key).ToList();
        // "motor plate assembly" with two motors on it is not a motor: look inside. A motor's own parts (can, gearbox) stay together.
        List<string> Outer(IEnumerable<string> of) { var l = of.ToList(); return l.Where(n => !l.Any(o => o != n && n.StartsWith(o + "/", StringComparison.Ordinal))).ToList(); }
        IEnumerable<string> Single(string n)
        {
            var inner = Outer(named.Where(o => o.StartsWith(n + "/", StringComparison.Ordinal))).SelectMany(Single).ToList();
            bool holder = MotorHolder.IsMatch(n.Split('/').Last());
            if (inner.Count == 0) return holder ? inner : new() { n };
            if (holder) return inner;
            var lines = inner.Select(i => MotorFrom(i, nodes[i], axle)!).ToList();
            bool several = lines.Any(a => lines.Any(b => Math.Abs(a.Axis.Dot(b.Axis)) > 0.99 && BoxOf(a.Parts).Center.DistanceToLine(b.AxisPoint, b.Axis) > 30));
            return several ? inner : new() { n };
        }
        var motors = new List<MotorGuess>();
        foreach (var n in Outer(named).SelectMany(Single))
        {
            var m = MotorFrom(n, nodes[n], axle);
            if (m != null) motors.Add(m);
        }
        if (motors.Count >= 4) return motors;
        // No names: motor-sized cans (radius 14–25 mm, 50–200 mm long) lying along the axle direction
        foreach (var p in cad.Parts)
        {
            if (motors.Any(m => m.Parts.Contains(p))) continue;
            var cyl = p.Cylinders.Where(c => c.Radius >= 14 && c.Radius <= 25 && Math.Abs(c.AxisV.Dot(axle)) > 0.99).OrderByDescending(c => c.Area).FirstOrDefault();
            if (cyl == null) continue;
            double len = Math.Abs(p.Box.Size.Dot(axle));
            if (len < 50 || len > 200) continue;
            if (cyl.Area < 2 * Math.PI * cyl.Radius * len * 0.4) continue; // the can is mostly that cylinder
            motors.Add(new MotorGuess { Node = p.FullPath, Parts = new() { p }, Axis = cyl.AxisV, AxisPoint = cyl.PointV, Radius = cyl.Radius });
        }
        return motors;
    }

    static MotorGuess? MotorFrom(string node, List<CadPart> parts, Vec3 axle)
    {
        var cyl = parts.SelectMany(p => p.Cylinders).Where(c => c.Radius >= 8 && c.Radius <= 40).OrderByDescending(c => c.Area).FirstOrDefault();
        var b = BoxOf(parts);
        if (cyl != null) return new MotorGuess { Node = node, Parts = parts, Axis = cyl.AxisV, AxisPoint = cyl.PointV, Radius = cyl.Radius };
        var s = b.Size;
        int k = s.X >= s.Y && s.X >= s.Z ? 0 : s.Y >= s.Z ? 1 : 2;
        return new MotorGuess { Node = node, Parts = parts, Axis = Basis(k), AxisPoint = b.Center, Radius = Math.Min(s[(k + 1) % 3], s[(k + 2) % 3]) / 2 };
    }

    // ------------------------------------------------------------------ mechanisms (joints)

    public sealed class Component { public string Node = ""; public List<CadPart> Parts = new(); public double Volume => Parts.Sum(p => p.Volume); }

    public List<Component> Components(IEnumerable<CadPart> exclude)
    {
        var ex = exclude.ToHashSet();
        var parts = cad.Parts.Where(p => !ex.Contains(p)).ToList();
        if (parts.Count == 0) return new();
        // common prefix of all paths
        var prefix = cad.Parts[0].Path.ToList();
        foreach (var p in cad.Parts)
        {
            int i = 0;
            while (i < prefix.Count && i < p.Path.Count && prefix[i] == p.Path[i]) i++;
            prefix = prefix.Take(i).ToList();
        }
        int depth = prefix.Count;
        var comps = parts.GroupBy(p => string.Join("/", p.Path.Append(p.Label).Take(depth + 1)))
            .Select(g => new Component { Node = g.Key, Parts = g.ToList() }).ToList();
        // a single sub-assembly holding everything: look one level further down
        if (comps.Count == 1 && parts.Any(p => p.Path.Count > depth + 1))
            comps = parts.GroupBy(p => string.Join("/", p.Path.Append(p.Label).Take(depth + 2)))
                .Select(g => new Component { Node = g.Key, Parts = g.ToList() }).ToList();
        return comps;
    }

    public sealed class Pivot { public Vec3 Point, Axis; public double Radius; public int Matches; public string Other = ""; }

    /// <summary>Shafts and holes on one line shared by two components. Bolted parts share several parallel lines (a bolt pattern); a pivot shares one.</summary>
    public static Pivot? FindPivot(Component a, Component b)
    {
        var ca = a.Parts.SelectMany(p => p.Cylinders.Where(c => c.Radius is >= 1.5 and <= 25)).ToList();
        var cb = b.Parts.SelectMany(p => p.Cylinders.Where(c => c.Radius is >= 1.5 and <= 25)).ToList();
        if (ca.Count == 0 || cb.Count == 0 || ca.Count * cb.Count > 4_000_000) return null;
        var boxB = BoxOf(b.Parts);
        var lines = new List<(Vec3 p, Vec3 d, double r, int n)>();
        foreach (var x in ca)
        {
            if (boxB.DistanceTo(x.PointV) > 200) continue;
            foreach (var y in cb)
            {
                if (Math.Abs(x.AxisV.Dot(y.AxisV)) < 0.9995) continue;
                if (y.PointV.DistanceToLine(x.PointV, x.AxisV) > 0.3) continue;
                if (Math.Abs(x.Radius - y.Radius) > 1.5) continue; // a shaft in its own hole or bearing
                // and they overlap along the axis (near each other)
                if (Math.Abs((y.PointV - x.PointV).Dot(x.AxisV)) > 150) continue;
                int i = lines.FindIndex(l => Math.Abs(l.d.Dot(x.AxisV)) > 0.9995 && x.PointV.DistanceToLine(l.p, l.d) < 0.5);
                if (i < 0) lines.Add((x.PointV, x.AxisV, Math.Min(x.Radius, y.Radius), 1));
                else lines[i] = (lines[i].p, lines[i].d, Math.Min(lines[i].r, x.Radius), lines[i].n + 1);
            }
        }
        if (lines.Count != 1) return null;
        var l0 = lines[0];
        // put the pivot point at the middle of the shared section
        var pts = ca.Concat(cb).Where(c => c.PointV.DistanceToLine(l0.p, l0.d) < 0.5).Select(c => (c.PointV - l0.p).Dot(l0.d)).ToList();
        var mid = l0.p + l0.d * ((pts.Min() + pts.Max()) / 2);
        return new Pivot { Point = mid, Axis = l0.d, Radius = l0.r, Matches = l0.n, Other = b.Node };
    }

    // ------------------------------------------------------------------ first config

    static readonly Regex IntakeName = new(@"intake|collector|sweeper|scoop|claw|grip|gripper|pincher|roller ?bar|spinner|brush", RegexOptions.IgnoreCase);
    static readonly Regex ShooterName = new(@"shoot|launch|flywheel|catapult|cannon|turret|outtake|hood|kicker", RegexOptions.IgnoreCase);

    /// <summary>A path without the name of the whole robot, which every part has: "dual-shooter robot" doesn't make every part a shooter.</summary>
    string Local(string path)
    {
        root ??= cad.Parts.Count > 1 && cad.Parts.All(p => p.Path.Count > 0 && p.Path[0] == cad.Parts[0].Path[0]) ? cad.Parts[0].Path[0] + "/" : "";
        return path.StartsWith(root, StringComparison.Ordinal) ? path[root.Length..] : path;
    }
    string? root;

    static readonly Regex BlockerName = new(@"blocker|shield", RegexOptions.IgnoreCase);
    static readonly Regex RiserName = new(@"slide|stage|carriage|elevator|lift", RegexOptions.IgnoreCase);
    static readonly Regex StaysPut = new(@"guide|servo|motor|pinion|gear|upright|rail|bearing|pulley|belt|screw|bolt|nut|spacer|hub|battery|shaft|tube", RegexOptions.IgnoreCase);

    /// <summary>
    /// The parts that could slide up as a blocker: named like one, or tall slides and what sits on their upper half. How far they go
    /// up: until the bottom of the slides reaches the lowest guide that holds them. The CAD is taken to show it lowered.
    /// </summary>
    public (List<string> groups, double travelMm) FindBlocker(RobotFrame frame, HashSet<CadPart> wheelParts)
    {
        Box3 In(CadPart p) { var b = Box3.None; b.Add(frame.ToRobot(p.Box.Min)); b.Add(frame.ToRobot(p.Box.Max)); return b; }
        var box = cad.Parts.Where(p => !wheelParts.Contains(p)).ToDictionary(p => p, In);
        bool Touch(CadPart a, CadPart b, double gap = 1.5) => Enumerable.Range(0, 3).All(i => box[a].Min[i] <= box[b].Max[i] + gap && box[b].Min[i] <= box[a].Max[i] + gap);
        var risers = box.Keys.Where(p => RiserName.IsMatch(p.Label) && !StaysPut.IsMatch(p.Label) && box[p].Size.Z >= 150 && box[p].Size.Z > 3 * Math.Max(box[p].Size.X, box[p].Size.Y)).ToList();
        var named = box.Keys.Where(p => BlockerName.IsMatch(Local(p.FullPath)) && !StaysPut.IsMatch(p.Label)).ToList();
        if (named.Count > 0) risers = risers.Where(r => named.Any(n => Touch(r, n))).ToList();
        var moves = named.Concat(risers).Distinct().ToList();
        if (moves.Count == 0) return (new(), 0);
        if (named.Count == 0)
        {
            double half = risers.Max(r => (box[r].Min.Z + box[r].Max.Z) / 2);
            for (int i = 0; i < moves.Count; i++)
                moves.AddRange(box.Keys.Where(p => !moves.Contains(p) && !StaysPut.IsMatch(p.Label) && box[p].Min.Z > half && Touch(p, moves[i])).ToList());
        }
        double travel = 0;
        var guides = box.Keys.Where(p => Regex.IsMatch(p.Label, "guide|bearing", RegexOptions.IgnoreCase) && risers.Any(r => Touch(p, r, 2))).ToList();
        if (guides.Count > 0) travel = guides.Min(g => box[g].Min.Z) - risers.Min(r => box[r].Min.Z);
        return (moves.Select(p => p.FullPath).Distinct().ToList(), Math.Round(travel >= 50 ? travel : UsualTravel(moves)));
    }

    /// <summary>The flip-down bar, from the names of its parts. Side: where the intake is, as far as that is known.</summary>
    public void FindBar(MechanismsConfig m, RobotFrame frame, HashSet<CadPart> wheelParts) =>
        FlipBar.Fill(m, frame, cad, wheelParts, FlipBar.ByName(cad.Parts.Where(p => !wheelParts.Contains(p)), p => Local(p.FullPath)));

    /// <summary>With no guides to go by: 70% of its tallest part, or 200 mm for something flat.</summary>
    public static double UsualTravel(IEnumerable<CadPart> moves, int up = 2)
    {
        double tall = moves.Select(p => p.Box.Size[up]).DefaultIfEmpty(0).Max();
        return Math.Round(tall >= 150 ? Math.Min(600, tall * 0.7) : 200);
    }

    /// <summary>Which side picks up and which way it shoots, from the names and places of the parts. With no intake found, the front picks up.</summary>
    void DetectMechanisms(RobotConfig cfg, RobotFrame frame, List<CadPart> wheelParts)
    {
        var m = cfg.Mechanisms;
        var wheelSet = wheelParts.ToHashSet();
        var all = cad.Parts.Where(p => !wheelSet.Contains(p)).ToList();
        if (all.Count == 0) return;
        var rb = BoxOf(all);
        Vec3 lo = frame.ToRobot(rb.Min), hi = frame.ToRobot(rb.Max);
        double halfF = Math.Max(1, Math.Abs(hi.X - lo.X) / 2), halfL = Math.Max(1, Math.Abs(hi.Y - lo.Y) / 2);
        var mid = (lo + hi) / 2;
        if (cad.Parts.Any(p => Regex.IsMatch(p.FullPath, DualName, RegexOptions.IgnoreCase))) m.Shooters = "dual";
        if (all.Any(p => Regex.IsMatch(p.FullPath, "blocker", RegexOptions.IgnoreCase))) m.Blocker = true;
        (m.BlockerGroups, m.BlockerTravelMm) = FindBlocker(frame, wheelSet);
        FindBar(m, frame, wheelSet);
        m.FlipBar = m.FlipBarGroups.Count > 0;
        // two flywheels side by side: the wider one is for nectar, which is bigger
        var fly = all.Where(p => Regex.IsMatch(p.Label, "fly ?wheel", RegexOptions.IgnoreCase))
            .Select(p => (at: frame.ToRobot(p.Box.Center).Y - mid.Y, wide: Math.Abs(frame.DirToRobot(p.Box.Size).Y), flywheel: p.Center.ToArray(1).Append(Math.Round(Math.Abs(frame.DirToRobot(p.Box.Size).Z) / 2, 1)).ToArray())).ToList();
        if (fly.Count == 2 && fly.All(f => Math.Abs(f.at) > 20) && fly[0].at * fly[1].at < 0 && Math.Abs(fly[0].wide - fly[1].wide) > 3)
        {
            var (nectar, pollen) = fly[0].wide > fly[1].wide ? (fly[0], fly[1]) : (fly[1], fly[0]);
            (m.PollenFlywheelMm, m.NectarFlywheelMm) = (pollen.flywheel, nectar.flywheel);
        }
        if (cad.GamePieces.Count > 0) Findings.Add($"Left out {cad.GamePieces.Count} game piece(s) drawn in the CAD, because they aren't part of the robot: {string.Join(", ", cad.GamePieces)}.");
        // the side a group of parts sits on, or null when it is in the middle of the robot
        string? SideOf(List<CadPart> ps)
        {
            // the middle one of the parts' places, so one odd part elsewhere doesn't count
            double Middle(Func<Vec3, double> along) { var v = ps.Select(p => along(frame.ToRobot(p.Box.Center) - mid)).OrderBy(x => x).ToList(); return v[v.Count / 2]; }
            var c = new Vec3(Middle(v => v.X), Middle(v => v.Y), 0);
            double f = c.X / halfF, l = c.Y / halfL;
            if (Math.Max(Math.Abs(f), Math.Abs(l)) < 0.25) return null;
            return Math.Abs(f) >= Math.Abs(l) ? (f > 0 ? "front" : "back") : (l > 0 ? "left" : "right");
        }
        var intake = all.Where(p => IntakeName.IsMatch(Local(p.FullPath)) && !ShooterName.IsMatch(Local(p.FullPath))).ToList();
        var shooter = all.Where(p => ShooterName.IsMatch(Local(p.FullPath))).ToList();
        m.IntakeParts = intake.Select(p => p.FullPath).Distinct().Take(20).ToList();
        m.ShooterParts = shooter.Select(p => p.FullPath).Distinct().ToList();
        var intakeSide = intake.Count > 0 ? SideOf(intake) : null;
        m.Pickup = intakeSide ?? "front";
        Findings.Add(intake.Count > 0 && intakeSide == null
            ? "Intake: the parts named like an intake sit in the middle of the robot, so I used the front. Change mechanisms.pickup in the config if that's wrong."
            : intake.Count > 0
            ? $"Intake: {intake.Count} part(s) named like an intake sit at the robot's {m.Pickup}, so it picks up there."
            : "Intake: no part is named like an intake, so the robot picks up at its front. Change mechanisms.pickup in the config if that's wrong.");
        if (shooter.Count > 0)
        {
            bool turret = shooter.Any(p => Regex.IsMatch(Local(p.FullPath), "turret", RegexOptions.IgnoreCase));
            var way = ShootWay.Find(shooter, SideOf(shooter), frame, cad.Folder);
            (m.Shoot, m.ShootSure) = turret ? (Mechanisms.Turret, true) : (way.Side, way.Sure);
            FindTurret(m, frame, wheelSet);
            Findings.Add($"Shooter: {shooter.Count} part(s) named like a shooter; it shoots {(turret ? "from a turret." : way.Sure ? $"to the {m.Shoot}, because {way.How}." : $"to the {m.Shoot}, but that is only a guess: {way.How}.")}");
        }
        else
        {
            (m.Shoot, m.ShootSure) = ("front", false);
            Findings.Add("Shooter: no part is named like a shooter. Almost every robot has one, so I gave it one that shoots to the front. If it has none, set mechanisms.shoot to none.");
        }
    }

    public const string DualName = @"dual[ _-]*(shooter|launcher|flywheel)";
    static readonly Regex TurretPart = new(@"turret|shooter|launcher|flywheel", RegexOptions.IgnoreCase);
    static readonly Regex TurretDrive = new(@"gear|pinion|motor|plate|mount|bearing|bracket", RegexOptions.IgnoreCase); // often named after the turret but bolted to the body

    /// <summary>The parts that turn with the turret, the line they turn about, and the way they face. Done for every shooter, since the team may say it is a turret when no part's name does.</summary>
    void FindTurret(MechanismsConfig m, RobotFrame frame, HashSet<CadPart> wheelParts)
    {
        // the biggest assembly named like one. One that holds a drive wheel is the robot itself.
        var best = Nodes().Where(n => n.Value.Count > 1 && !n.Value.Any(wheelParts.Contains))
            .Where(n => { var leaf = n.Key.Split('/').Last(); return TurretPart.IsMatch(leaf) && !TurretDrive.IsMatch(leaf); })
            .OrderByDescending(n => n.Value.Sum(p => p.Volume)).ThenBy(n => n.Key.Length).FirstOrDefault();
        if (best.Value == null) return;
        UseTurret(m, frame, new() { best.Key }, out var note);
        Findings.Add(note);
    }

    public const string TurretNote = "Turret, if it is one:";

    /// <summary>Works out the line these assemblies turn about and the way they face. False when it can't tell the way they face.</summary>
    public bool UseTurret(MechanismsConfig m, RobotFrame frame, List<string> groups, out string note)
    {
        var parts = cad.Parts.Where(p => groups.Any(g => InGroup(p, g))).ToList();

        // it turns about its ring gear or bearing: the upright line with the biggest round faces
        var lines = new List<(Vec3 at, double area)>();
        foreach (var c in parts.SelectMany(p => p.Cylinders).Where(c => c.Radius >= 35 && Math.Abs(c.AxisV.Dot(frame.Up)) > 0.999))
        {
            int i = lines.FindIndex(l => c.PointV.DistanceToLine(l.at, frame.Up) < 1);
            if (i < 0) lines.Add((c.PointV, c.Area)); else lines[i] = (lines[i].at, lines[i].area + c.Area);
        }
        var box = BoxOf(parts);
        var pivot = lines.Count > 0 ? lines.MaxBy(l => l.area).at : box.Center;
        m.TurretGroups = groups;
        m.TurretPivotMm = pivot.ToArray(2);

        // a flywheel sits at the end the piece leaves from, and a camera looks that way
        var aim = parts.Where(p => Regex.IsMatch(p.FullPath, "fly ?wheel", RegexOptions.IgnoreCase)).ToList();
        if (aim.Count == 0) aim = parts.Where(p => Regex.IsMatch(p.FullPath, "limelight|camera|webcam|husky", RegexOptions.IgnoreCase)).ToList();
        var d = aim.Count == 0 ? Vec3.Zero : frame.DirToRobot(BoxOf(aim).Center - pivot);
        bool known = Math.Sqrt(d.X * d.X + d.Y * d.Y) > 15;
        m.TurretRestDegrees = known ? Math.Round(Math.Atan2(d.Y, d.X) * 180 / Math.PI, 1) : 0;
        note = $"{TurretNote} \"{string.Join("\", \"", groups.Select(g => g.Split('/').Last()))}\" ({parts.Count} parts) turn{(groups.Count == 1 ? "s" : "")} about {(lines.Count > 0 ? "its biggest upright round part" : "its middle, because it has no big upright round part")}" +
            (known ? $", and face{(groups.Count == 1 ? "s" : "")} {m.TurretRestDegrees:0} degrees from the front in the CAD (+ = left)." : ". I couldn't tell which way it faces in the CAD, so I used the front.") +
            " To change that, run this again and choose the parts, or edit turretGroups, turretPivotMm and turretRestDegrees in the config.";
        return known;
    }

    /// <summary>`forward` is the CAD axis the front points along, when the team has said so.</summary>
    public RobotConfig MakeConfig(string stepPath, string robotName, string outputFolder, string forward = "auto")
    {
        var cfg = new RobotConfig { RobotName = robotName, StepFile = Path.GetFullPath(stepPath), OutputFolder = outputFolder, ForwardAxis = forward };
        var (frame, wheels) = FindDrive(cfg);
        cfg.UpAxis = AxisName(frame.Up);
        cfg.ForwardAxis = AxisName(frame.Forward);
        Findings.Add($"Robot axes: up is the CAD's {cfg.UpAxis} axis and forward is {cfg.ForwardAxis}. If the robot drives backwards in the game, change forwardAxis to the opposite sign.");

        var wheelParts = wheels.SelectMany(w => w.Parts).ToList();
        var motors = wheels.Count > 0 ? FindMotors(frame.Left) : new();
        var used = new HashSet<MotorGuess>();
        foreach (var w in wheels.OrderBy(w => w.Node))
        {
            var pos = PositionName(frame, w.Center);
            var axle = Basis(w.AxisIndex);
            var (hand, votes) = w.Mecanum ? RollerHand(w.Parts, w.Center, frame.Left, frame) : ("none", 0);
            var wc = new WheelConfig
            {
                Position = pos,
                Groups = GroupsFor(w),
                CenterMm = w.Center.ToArray(3),
                Axis = (axle.Dot(frame.Left) >= 0 ? axle : -axle).ToArray(3),
                RadiusMm = Math.Round(w.Radius, 2),
                WidthMm = Math.Round(w.Width, 2),
                Mecanum = w.Mecanum,
                RollerHand = hand,
                GameWheelType = w.Mecanum ? "2:0" : "0:0",
            };
            // the motor that drives this wheel: on the axle line, else the nearest one parallel to it
            var best = motors.Where(m => !used.Contains(m) && Math.Abs(m.Axis.Dot(axle)) > 0.99)
                .Select(m => (m, off: w.Center.DistanceToLine(m.AxisPoint, m.Axis), dist: (BoxOf(m.Parts).Center - w.Center).Length))
                .Where(x => x.dist < 300)
                .OrderBy(x => x.off < 3 ? 0 : 1).ThenBy(x => x.dist).FirstOrDefault();
            if (best.m != null)
            {
                used.Add(best.m);
                wc.MotorGroup = best.m.Node;
                wc.MotorCoupling = best.off < 3 ? "direct (motor shaft on the wheel axle)" : $"offset {best.off:0} mm from the axle (belt, chain or gears)";
            }
            cfg.Drive.Wheels.Add(wc);
        }
        // order FL FR BL BR, and make positions unique
        var order = new[] { "frontleft", "frontright", "backleft", "backright" };
        cfg.Drive.Wheels = cfg.Drive.Wheels.OrderBy(w => Array.IndexOf(order, w.Position)).ToList();
        if (cfg.Drive.Wheels.Select(w => w.Position).Distinct().Count() != cfg.Drive.Wheels.Count)
            Findings.Add("PROBLEM: two wheels got the same position name. Fix \"position\" in the config.");
        cfg.Drive.Type = cfg.Drive.Wheels.Count > 0 && cfg.Drive.Wheels.All(w => w.Mecanum) ? "mecanum" : "tank";
        if (cfg.Drive.Type == "tank") foreach (var w in cfg.Drive.Wheels) w.SetKind(false); // omni wheels have rollers too, but no slant
        if (cfg.Drive.Wheels.Count > 0) Findings.Add(cfg.Drive.Type == "mecanum" ? "Drive wheels: mecanum." : "Drive wheels: they don't all look like mecanum wheels, so those that don't are plain wheels in the game and it can't drive sideways. If they are mecanum, answer mecanum or add --wheels mecanum.");

        // Mechanisms
        var comps = Components(wheelParts);
        double total = comps.Sum(c => c.Volume);
        var motorParts = cfg.Drive.Wheels.Where(w => w.MotorGroup != "").SelectMany(w => cad.Parts.Where(p => InGroup(p, w.MotorGroup))).ToHashSet();
        var baseComp = comps.OrderByDescending(c => c.Parts.Count(motorParts.Contains)).ThenByDescending(c => c.Volume).FirstOrDefault();
        var links = new List<LinkConfig> { new() { Name = "base", Groups = new() { "*" } } };
        int jn = 0;
        if (cad.Joints != null) UseCadJoints(cfg, links);
        else if (baseComp != null)
        {
            var linkOf = new Dictionary<Component, string> { [baseComp] = "base" };
            // a drive pod holds wheels, so it can't be a moving part
            var pods = comps.Where(c => c != baseComp && wheelParts.Any(p => InGroup(p, c.Node))).ToHashSet();
            var pending = comps.Where(c => c != baseComp && !pods.Contains(c) && (c.Volume >= total * 0.01 || MechanismName.IsMatch(c.Node))).ToList();
            // breadth first from the base, so an arm on a lift gets the lift as its parent
            var frontier = new List<Component> { baseComp };
            while (frontier.Count > 0 && pending.Count > 0)
            {
                var next = new List<Component>();
                foreach (var parent in frontier)
                    foreach (var c in pending.ToList())
                    {
                        var pv = FindPivot(c, parent);
                        if (pv == null) continue;
                        pending.Remove(c);
                        var name = LinkName(c.Node, links);
                        links.Add(new LinkConfig { Name = name, Groups = new() { c.Node } });
                        linkOf[c] = name;
                        cfg.Joints.Add(new JointConfig
                        {
                            Name = $"{name}_joint", Type = "revolute", Parent = linkOf[parent], Child = name,
                            Enabled = IsDrivenJoint(c.Node.Split('/').Last()), // rollers and pulleys turn on shafts too, but aren't joints to drive
                            PivotMm = pv.Point.ToArray(3), Axis = pv.Axis.ToArray(5),
                            DetectedBy = $"{pv.Matches} matching shaft/hole surface(s) of radius {pv.Radius:0.##} mm shared with {parent.Node}" + (IsDrivenJoint(c.Node.Split('/').Last()) ? "" : ". Not named like an arm, lift or claw, so it is off: set enabled to true if it should move"),
                        });
                        jn++;
                        next.Add(c);
                    }
                frontier = next;
            }
            foreach (var c in pending.Where(c => MechanismName.IsMatch(c.Node)))
            {
                var name = LinkName(c.Node, links);
                bool slide = SlideName.IsMatch(c.Node);
                var b = BoxOf(c.Parts); var s = b.Size;
                int k = s.X >= s.Y && s.X >= s.Z ? 0 : s.Y >= s.Z ? 1 : 2;
                links.Add(new LinkConfig { Name = name, Groups = new() { c.Node } });
                cfg.Joints.Add(new JointConfig
                {
                    Name = $"{name}_joint", Type = slide ? "prismatic" : "revolute", Parent = "base", Child = name, Enabled = false,
                    PivotMm = b.Center.ToArray(3), Axis = Basis(k).ToArray(), Lower = 0, Upper = slide ? Math.Round(s[k] * 0.9) : 90,
                    DetectedBy = "name only: no shaft found. Set pivotMm and axis, then set enabled to true.",
                });
            }
        }
        cfg.Links = links;
        DetectMechanisms(cfg, frame, wheelParts);
        if (cad.Joints != null) MechanismsFromJoints(cfg.Mechanisms, frame);
        if (cad.MassKg is { } mass) cfg.RobotMassKg = mass;
        Findings.AddRange(cad.Notes);
        cfg.Notes = Findings.ToList();
        return cfg;
    }

    /// <summary>The CAD lists the joints: take them as they are. Only what spins freely and isn't named like something that swings stays off, such as a roller or a flywheel.</summary>
    void UseCadJoints(RobotConfig cfg, List<LinkConfig> links)
    {
        bool Within(string path, string group) => path == group || path.StartsWith(group + "/", StringComparison.Ordinal);
        var wheelGroups = cfg.Drive.Wheels.SelectMany(w => w.Groups).ToList();
        var linkOf = new Dictionary<string, string> { [""] = "base" };
        int still = 0, onWheels = 0;
        foreach (var j in cad.Joints!) // parents first
        {
            var parent = linkOf.GetValueOrDefault(j.Parent, "base");
            // a drive wheel, a roller on one, or the shaft one sits on: the game has its own wheels
            if (wheelGroups.Any(g => Within(j.Child, g) || Within(g, j.Child))) { linkOf[j.Child] = "base"; onWheels++; continue; }
            var deeper = cad.Joints.Where(o => o != j && Within(o.Child, j.Child)).Select(o => o.Child).ToList();
            if (!cad.Parts.Any(p => InGroup(p, j.Child) && !deeper.Any(d => InGroup(p, d)))) { linkOf[j.Child] = parent; still++; continue; } // nothing to see: it only holds another joint
            var leaf = j.Child.Split('/').Last();
            bool named = IsDrivenJoint(leaf) || IsDrivenJoint(j.Name), limited = j.Lower != null, on = limited || j.Slides || named;
            var name = LinkName(j.Child, links);
            linkOf[j.Child] = name;
            links.Add(new LinkConfig { Name = name, Groups = new() { j.Child } });
            cfg.Joints.Add(new JointConfig
            {
                // an arm with no limits in the CAD does have an end: the test finds it. A turret may go all the way round.
                Name = $"{name}_joint", Type = j.Type == "continuous" && named && !leaf.Contains("turret", StringComparison.OrdinalIgnoreCase) ? "revolute" : j.Type,
                Parent = parent, Child = name, Enabled = on, PivotMm = Vec3.From(j.Point).ToArray(3), Axis = j.AxisV.ToArray(6), Lower = j.Lower, Upper = j.Upper, FromCad = true,
                DetectedBy = $"joint \"{j.Name}\" in the URDF" + (!on ? ". It spins freely, like a roller or a flywheel, so it isn't a joint to drive: set enabled to true if it is." : limited ? "" : ". It has no limits there, so the range was worked out from the shapes."),
            });
        }
        var (moving, free) = (cfg.Joints.Where(j => j.Enabled).ToList(), cfg.Joints.Where(j => !j.Enabled).ToList());
        if (cad.Joints.Count > 0) Findings.Add($"Joints: the URDF lists {cad.Joints.Count}. {onWheels} are for the drive wheels, and {moving.Count} more move in the game{(moving.Count > 0 ? ": " + string.Join(", ", moving.Select(j => j.Child)) : "")}." +
            (free.Count > 0 ? $" These spin freely, like rollers, so they stay still: {string.Join(", ", free.Select(j => j.Child))}." : "") + (still > 0 ? $" {still} have no shapes of their own." : ""));
        var open = moving.Where(j => j.Lower == null && j.Type != "continuous").ToList();
        if (open.Count > 0) Findings.Add($"PLEASE CHECK: no limits were set in the CAD for {string.Join(", ", open.Select(j => j.Child))}, so they move until they hit another part. Set a minimum and a maximum in the CAD to choose the range.");
    }

    /// <summary>A joint says better than the shapes do what a turret, a blocker or a flip-down bar turns about, and how far it goes.</summary>
    void MechanismsFromJoints(MechanismsConfig m, RobotFrame frame)
    {
        bool Named(CadJoint j, Regex r) => r.IsMatch(j.Child.Split('/').Last()) || r.IsMatch(j.Name);
        double Upright(CadJoint j) => j.AxisV.Dot(frame.Up);
        static double Far(CadJoint j) => Math.Max(Math.Abs(j.Lower ?? 0), Math.Abs(j.Upper ?? 0));
        var turret = cad.Joints!.Where(j => !j.Slides && Math.Abs(Upright(j)) > 0.99 && Named(j, TurretPart)).OrderBy(j => j.Child.Length).FirstOrDefault();
        if (turret != null && cad.Parts.Any(p => InGroup(p, turret.Child)))
        {
            Findings.RemoveAll(f => f.StartsWith(TurretNote, StringComparison.Ordinal));
            UseTurret(m, frame, new() { turret.Child }, out _);
            m.TurretPivotMm = turret.Point.Take(3).Select(x => Math.Round(x, 2)).ToArray();
            (m.Shoot, m.ShootSure) = (Mechanisms.Turret, true);
            m.Turret = "360";
            if (turret.Lower is { } lo && turret.Upper is { } hi && hi - lo < 360)
            {
                if (Upright(turret) < 0) (lo, hi) = (-hi, -lo);
                m.Turret = Questions.TurretRange(FormattableString.Invariant($"{m.TurretRestDegrees + lo:0}..{m.TurretRestDegrees + hi:0}")) ?? "360";
            }
            Findings.Add($"{TurretNote} \"{turret.Child.Split('/').Last()}\" turns about the joint \"{turret.Name}\" in the URDF, {(m.Turret == "360" ? "all the way round" : "from " + m.Turret.Replace("..", " to ") + " degrees (0 = front, + = left)")}. It faces {m.TurretRestDegrees:0} degrees from the front in the CAD.");
        }
        if (cad.Joints!.FirstOrDefault(j => j.Slides && Math.Abs(Upright(j)) > 0.9 && Named(j, BlockerName)) is { } blocker)
        {
            m.BlockerGroups = new() { blocker.Child };
            if (Far(blocker) > 0) m.BlockerTravelMm = Math.Round(Far(blocker));
        }
        if (m.FlipBar && cad.Joints!.FirstOrDefault(j => !j.Slides && Math.Abs(Upright(j)) < 0.1 && m.FlipBarGroups.Any(g => g == j.Child || g.StartsWith(j.Child + "/", StringComparison.Ordinal))) is { } bar)
        {
            m.FlipBarGroups = new() { bar.Child };
            m.FlipBarPivotMm = bar.Point.ToArray();
            if (Far(bar) > 0) m.FlipBarDegrees = Math.Round(Far(bar));
        }
    }

    List<string> GroupsFor(WheelGuess w)
    {
        // the wheel's node, plus loose parts that were pulled in
        var nodeParts = cad.Parts.Where(p => InGroup(p, w.Node)).ToHashSet();
        var groups = new List<string> { w.Node };
        groups.AddRange(w.Parts.Where(p => !nodeParts.Contains(p)).Select(p => p.FullPath));
        return groups;
    }

    static string LinkName(string node, List<LinkConfig> existing)
    {
        var last = node.Split('/').Last();
        var name = Regex.Replace(last.ToLowerInvariant(), "[^a-z0-9]+", "_").Trim('_');
        if (name == "" || name == "base") name = "part";
        var n = name; int i = 2;
        while (existing.Any(l => l.Name == n)) n = $"{name}_{i++}";
        return n;
    }
}
