using System.Text.RegularExpressions;

namespace RobotImporter;

/// <summary>A round roller on the end of the bar: its middle, radius and width (robot frame, mm).</summary>
public readonly record struct BarRoller(Vec3 At, double Radius, double Width);

/// <summary>What the builder found out about the flip-down bar (robot frame, mm).</summary>
public sealed class BuiltBar
{
    public int Triangles;
    public Vec3 Pivot;
    public string Side = "front";
    public double Degrees;
    public List<Box3> Boxes = new();
    public List<BarRoller> Rollers = new();
    /// <summary>Lowest point of the bar and how far it reaches past its hinge once it is down.</summary>
    public double LowWhenDown, ReachWhenDown;
}

/// <summary>Finds the parts of a flip-down bar, the line it swings about and how far it swings.</summary>
public static class FlipBar
{
    static readonly Regex Named = new(@"flip.?down|flip.?bar|bar.?arm|knock|(intake|pollen|flower|sweep\w*|drop.?down|fold\w*).?bar\b", RegexOptions.IgnoreCase);
    static readonly Regex Stays = new(@"stop|servo|motor|gear|bracket|bearing|pulley|belt|screw|bolt|nut|camera|bumper|mount|plate", RegexOptions.IgnoreCase);
    static readonly Regex Roller = new(@"roller|flap|brush|wheel|spinner", RegexOptions.IgnoreCase);

    public static Vec3 Way(string side) => side switch { "back" => new(-1, 0, 0), "left" => new(0, 1, 0), "right" => new(0, -1, 0), _ => new(1, 0, 0) };

    static readonly Regex Pulley = new(@"pulley|sprocket", RegexOptions.IgnoreCase);
    static readonly Regex Belt = new(@"belt|chain", RegexOptions.IgnoreCase);

    public static bool IsRoller(CadPart p) => Roller.IsMatch(p.Label);

    /// <summary>A bar that is named "Intake bar" but is as deep as it is high, wide, and has a shaft along its middle is a roller too.</summary>
    public static bool IsRound(double deep, double high, double wide, double offAxis) =>
        deep >= 40 && high >= 40 && Math.Abs(deep - high) <= 0.12 * Math.Max(deep, high) && wide >= Math.Max(deep, high) && offAxis <= 0.1 * Math.Max(deep, high);

    /// <summary>The parts named like a flip-down bar.</summary>
    public static List<CadPart> ByName(IEnumerable<CadPart> parts, Func<CadPart, string> path) =>
        parts.Where(p => Named.IsMatch(path(p)) && !Stays.IsMatch(p.Label)).ToList();

    /// <summary>
    /// Fills in the settings from the arms (or whatever was picked): what else swings with them, the hinge, and how far. The hinge is
    /// the round hole that lines up with something outside the arms, because that is what holds the bar on the robot. The CAD is
    /// taken to show the bar folded up.
    /// </summary>
    public static void Fill(MechanismsConfig m, RobotFrame frame, ExtractResult cad, HashSet<CadPart> wheels, List<CadPart> arms)
    {
        (m.FlipBarGroups, m.FlipBarPivotMm, m.FlipBarDegrees) = (new(), null, 0);
        m.FlipBarSide = Mechanisms.Sides.Contains(m.Pickup) ? m.Pickup : "front";
        if (arms.Count == 0) return;
        Vec3 way = Way(m.FlipBarSide), up = Vec3.UnitZ, across = up.Cross(way);
        (double u, double v) Side(Vec3 p) => (p.Dot(way), p.Z);
        (double lo, double hi) Span(CadPart p) { double a = frame.ToRobot(p.Box.Min).Dot(across), b = frame.ToRobot(p.Box.Max).Dot(across); return (Math.Min(a, b), Math.Max(a, b)); }
        List<(double u, double v)> Lines(CadPart p) => p.Cylinders.Where(c => Math.Abs((frame.ToRobot(c.PointV + c.AxisV) - frame.ToRobot(c.PointV)).Dot(across)) > 0.995).Select(c => Side(frame.ToRobot(c.PointV))).ToList();
        static bool Near((double u, double v) a, (double u, double v) b) => Math.Abs(a.u - b.u) < 1 && Math.Abs(a.v - b.v) < 1;

        double lo = arms.Min(a => Span(a).lo) - 2, hi = arms.Max(a => Span(a).hi) + 2;
        var rest = cad.Parts.Where(p => !arms.Contains(p) && !wheels.Contains(p)).Select(p => (p, lines: Lines(p), span: Span(p))).Where(x => x.lines.Count > 0).ToList();
        var holes = new List<(double u, double v)>();
        foreach (var h in arms.SelectMany(Lines)) if (!holes.Any(o => Near(o, h))) holes.Add(h);
        if (holes.Count == 0) return;
        bool Outside((double lo, double hi) s) => s.lo < lo || s.hi > hi;
        // most things outside the arms on the same line; a tie goes to the hole furthest from the bar's free end
        var middle = Side(arms.Aggregate(Vec3.Zero, (s, a) => s + frame.ToRobot(a.Box.Center)) / arms.Count);
        double Far((double u, double v) h) => Math.Pow(h.u - middle.u, 2) + Math.Pow(h.v - middle.v, 2);
        var hinge = holes.OrderByDescending(h => rest.Count(x => Outside(x.span) && x.lines.Any(l => Near(l, h)))).ThenByDescending(Far).First();

        // what sits in the arms' other holes, between the arms, swings with them
        var moves = arms.ToList();
        foreach (var h in holes.Where(h => !Near(h, hinge)))
            moves.AddRange(rest.Where(x => !Outside(x.span) && !moves.Contains(x.p) && !Stays.IsMatch(x.p.Label) && x.lines.Any(l => Near(l, h))).Select(x => x.p));

        // a belt that runs from the hinge to a roller on the arms swings too, with its pulleys; one that goes down to a motor stays
        foreach (var b in rest.Where(x => Belt.IsMatch(x.p.Label) && !Pulley.IsMatch(x.p.Label) && !Outside(x.span)).ToList())
        {
            if (!b.lines.All(l => holes.Any(h => Near(l, h))) || !b.lines.Any(l => !Near(l, hinge))) continue;
            moves.Add(b.p);
            moves.AddRange(rest.Where(x => Pulley.IsMatch(x.p.Label) && !moves.Contains(x.p) && x.span.lo < b.span.hi && b.span.lo < x.span.hi && x.lines.Any(l => b.lines.Any(k => Near(l, k)))).Select(x => x.p));
        }

        m.FlipBarGroups = moves.Select(p => p.FullPath).Distinct().ToList();
        double w = (arms.Min(a => Span(a).lo) + arms.Max(a => Span(a).hi)) / 2;
        var pivot = way * hinge.u + up * hinge.v + across * w;
        m.FlipBarPivotMm = (frame.Origin + frame.Forward * pivot.X + frame.Left * pivot.Y + frame.Up * pivot.Z).ToArray(3);
        m.FlipBarDegrees = Swing(frame, cad, arms, moves, hinge, Side, Span);
    }

    static double Swing(RobotFrame frame, ExtractResult cad, List<CadPart> arms, List<CadPart> moves, (double u, double v) hinge, Func<Vec3, (double u, double v)> side, Func<CadPart, (double lo, double hi)> span)
    {
        (double u, double v) Rel((double u, double v) p) => (p.u - hinge.u, p.v - hinge.v);
        // a stop is a peg beside the hinge: swing the arms until one touches it
        var stops = cad.Parts.Where(p => Regex.IsMatch(p.Label, @"\bstop", RegexOptions.IgnoreCase) && !moves.Contains(p)).ToList();
        double best = 999;
        foreach (var arm in arms)
        {
            var file = Path.Combine(cad.Folder, arm.Stl);
            if (stops.Count == 0 || !File.Exists(file)) continue;
            var v = Mesh.ReadStl(file).V.Select(p => Rel(side(frame.ToRobot(p)))).ToList();
            var edge = new HashSet<(double u, double v)>();
            for (int i = 0; i + 2 < v.Count; i += 3)
                for (int e = 0; e < 3; e++)
                {
                    var (a, b) = (v[i + e], v[i + (e + 1) % 3]);
                    int n = Math.Clamp((int)(Math.Sqrt(Math.Pow(a.u - b.u, 2) + Math.Pow(a.v - b.v, 2)) / 2), 1, 200);
                    for (int k = 0; k <= n; k++) edge.Add((Math.Round(a.u + (b.u - a.u) * k / n, 1), Math.Round(a.v + (b.v - a.v) * k / n, 1)));
                }
            foreach (var stop in stops)
            {
                var (s, t) = (span(stop), span(arm));
                if (s.lo > t.hi || t.lo > s.hi) continue;
                var c = Rel(side(frame.ToRobot(stop.Box.Center)));
                var (p, q) = (side(frame.ToRobot(stop.Box.Min)), side(frame.ToRobot(stop.Box.Max)));
                double r = Math.Min(Math.Abs(p.u - q.u), Math.Abs(p.v - q.v)) / 2;
                for (int d = 5; d <= 200 && d < best; d++) // turning up towards the intake's side
                {
                    double cos = Math.Cos(d * Math.PI / 180), sin = Math.Sin(d * Math.PI / 180);
                    if (edge.Any(x => { double u = x.u * cos + x.v * sin - c.u, z = x.v * cos - x.u * sin - c.v; return u * u + z * z < (r + 0.5) * (r + 0.5); })) best = d;
                }
            }
        }
        if (best is >= 20 and <= 200) return best;
        // no stop found: until its end is about 12 cm off the floor, where a flower's second pollen sits
        var tip = moves.Select(p => Rel(side(frame.ToRobot(p.Box.Center)))).OrderByDescending(t => t.u * t.u + t.v * t.v).First();
        double len = Math.Max(1, Math.Sqrt(tip.u * tip.u + tip.v * tip.v));
        double now = Math.Atan2(tip.u, tip.v) * 180 / Math.PI, want = 90 + Math.Asin(Math.Clamp((hinge.v - 120) / len, -1, 1)) * 180 / Math.PI;
        return Math.Round(Math.Clamp(want - now, 30, 180));
    }

    /// <summary>A bar part's point after the swing (robot frame).</summary>
    public static Vec3 Swung(Vec3 p, Vec3 pivot, string side, double degrees) => pivot + (p - pivot).RotateAbout(Vec3.UnitZ.Cross(Way(side)), degrees * Math.PI / 180);
}
