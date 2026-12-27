using System.Text.RegularExpressions;

namespace RobotImporter;

/// <summary>
/// Robots that don't hold their pieces in a line: a catapult carries them side by side in its tray, and a carousel has a pocket for
/// each. This finds those places from the CAD, so the game draws held pieces where they really sit.
/// </summary>
public static class Pockets
{
    static readonly Regex Tray = new(@"tray|\bcup|basket|bucket|cradle|scoop|pouch|spoon", RegexOptions.IgnoreCase);
    static readonly Regex Carousel = new(@"carousel|spindexer|revolver", RegexOptions.IgnoreCase);
    static readonly Regex NotIt = new(@"motor|servo|belt|pulley|gear|shaft|plate|bracket|mount|bearing|screw|bolt|nut|spacer|sensor|guard|cover", RegexOptions.IgnoreCase);
    const double R = HoldPath.BallRadius, Side = 74; // mm between the middles of two pieces that sit side by side

    /// <summary>Where the held pieces sit (robot frame, mm), the one that is shot first in front. Null when there is no tray or carousel.</summary>
    public static (List<Vec3> at, string what)? Find(MechanismsConfig m, RobotFrame frame, ExtractResult cad, Func<CadPart, bool> isWheel)
    {
        if (string.Equals(m.Shooters, "dual", StringComparison.OrdinalIgnoreCase)) return null;
        int holds = Math.Clamp(m.Holds, 1, Questions.MostPieces);
        Box3 In(CadPart p) { var b = Box3.None; b.Add(frame.ToRobot(p.Box.Min)); b.Add(frame.ToRobot(p.Box.Max)); return b; }
        CadPart? Biggest(Regex name, Func<CadPart, bool> also) => cad.Parts.Where(p => !isWheel(p) && name.IsMatch(p.Label) && !NotIt.IsMatch(p.Label) && also(p))
            .OrderByDescending(p => { var s = In(p).Size; return s.X * s.Y; }).FirstOrDefault();

        if (string.Equals(m.ShooterKind, "catapult", StringComparison.OrdinalIgnoreCase)
            && Biggest(Tray, p => m.ShooterParts.Contains(p.FullPath) || p.FullPath.Contains("catapult", StringComparison.OrdinalIgnoreCase)) is { } tray
            && InTray(In(tray), holds) is { } row) return (row, "in the catapult's tray");

        if (Biggest(Carousel, p => In(p).Size is var s && s.X >= 120 && s.Y >= 120) is { } disc && File.Exists(Path.Combine(cad.Folder, disc.Stl)))
        {
            var tri = Mesh.ReadStl(Path.Combine(cad.Folder, disc.Stl)).V.Select(frame.ToRobot).ToList();
            var axle = disc.Cylinders.Where(c => Math.Abs((frame.ToRobot(c.PointV + c.AxisV) - frame.ToRobot(c.PointV)).Z) > 0.995).OrderBy(c => c.Radius).FirstOrDefault();
            var b = In(disc);
            var mid = axle != null ? frame.ToRobot(axle.PointV) : b.Center;
            if (InCarousel(tri, mid, b, holds) is { } round)
            {
                // the pocket furthest from the intake is shot first
                var way = FlipBar.Way(Mechanisms.Sides.Contains(m.Pickup) ? m.Pickup : "front");
                return (round.OrderBy(p => Math.Round(p.Dot(way))).ThenByDescending(p => p.Dot(Vec3.UnitZ.Cross(way))).ToList(), "in the carousel's pockets");
            }
        }
        return null;
    }

    /// <summary>Rows across the tray's longer way, from the middle out. Null if not even one piece fits.</summary>
    public static List<Vec3>? InTray(Box3 tray, int holds)
    {
        bool wide = tray.Size.Y >= tray.Size.X;
        double length = wide ? tray.Size.Y : tray.Size.X, depth = wide ? tray.Size.X : tray.Size.Y;
        int across = Math.Min(holds, (int)((length + 4) / Side)), rows = Math.Max(1, (int)((depth + 4) / Side));
        if (across < 1 || depth < R) return null;
        var spots = new List<Vec3>();
        for (int i = 0; i < holds; i++)
        {
            int layer = i / (across * rows), row = i / across % rows, inRow = Math.Min(across, holds - i / across * across);
            double a = (i % across - (inRow - 1) / 2.0) * Side, d = (row - (Math.Min(rows, (holds + across - 1) / across) - 1) / 2.0) * Side;
            var c = tray.Center;
            spots.Add(new(c.X + (wide ? d : a), c.Y + (wide ? a : d), tray.Min.Z + R + 3 + layer * 60));
        }
        return spots.Select((s, i) => (s, i)).OrderBy(x => x.i / across).ThenBy(x => Math.Round(Math.Abs((wide ? x.s.Y : x.s.X) - (wide ? tray.Center.Y : tray.Center.X)))).Select(x => x.s).ToList();
    }

    /// <summary>The evenly spaced gaps around a carousel's axle that a ball fits in. Null if there are none.</summary>
    public static List<Vec3>? InCarousel(IReadOnlyList<Vec3> tri, Vec3 axle, Box3 box, int holds)
    {
        // the outline at the height of a ball's middle, seen from above
        double y = box.Min.Z + R - 3, outer = Math.Max(box.Size.X, box.Size.Y) / 2;
        var dots = new HashSet<(int, int)>();
        for (int i = 0; i + 2 < tri.Count; i += 3)
        {
            Vec3 a = tri[i], u = tri[i + 1] - a, v = tri[i + 2] - a;
            int n = Math.Clamp((int)Math.Ceiling(Math.Max(Math.Max(u.Length, v.Length), (u - v).Length) / 3), 1, 200);
            for (int p = 0; p <= n; p++)
                for (int q = 0; p + q <= n; q++)
                {
                    var s = a + u * ((double)p / n) + v * ((double)q / n);
                    if (Math.Abs(s.Z - y) < 12) dots.Add(((int)Math.Round(s.X - axle.X), (int)Math.Round(s.Y - axle.Y)));
                }
        }
        if (dots.Count == 0) return null;
        double best = 0, turn = 0, from = 0;
        for (double r = R + 4; r <= outer + 5; r += 2)
            for (int d = 0; d < 360 / holds; d += 3)
            {
                double least = double.MaxValue;
                for (int k = 0; k < holds && least > best; k++)
                {
                    double t = (d + 360.0 * k / holds) * Math.PI / 180, x = r * Math.Cos(t), z = r * Math.Sin(t);
                    foreach (var (dx, dz) in dots) least = Math.Min(least, Math.Sqrt((dx - x) * (dx - x) + (dz - z) * (dz - z)));
                }
                least = Math.Min(least, R - 1); // a gap that is wide enough: the one closest to the axle wins
                if (least > best + 0.01) (best, turn, from) = (least, d, r);
            }
        if (best < R - 8) return null; // soft fingers may touch a ball, but this is no pocket
        return Enumerable.Range(0, holds).Select(k => (turn + 360.0 * k / holds) * Math.PI / 180).Select(t => new Vec3(axle.X + from * Math.Cos(t), axle.Y + from * Math.Sin(t), y)).ToList();
    }
}
