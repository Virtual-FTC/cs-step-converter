using System.Text.RegularExpressions;

namespace RobotImporter;

/// <summary>
/// Which way a fixed shooter points. Where the shooter sits says little: many robots carry it on one side and shoot over the back.
/// The hood says more, because a piece leaves along its top end. Without a hood it is only a guess, and Sure is false.
/// </summary>
public static class ShootWay
{
    public sealed record Answer(string Side, bool Sure, string How);

    static readonly Regex Hood = new(@"hood|deflector", RegexOptions.IgnoreCase);
    static readonly Regex Pivot = new(@"shaft|pivot|axle|hinge", RegexOptions.IgnoreCase);
    static readonly Regex Tray = new(@"tray|\bcup|basket|bucket|cradle|scoop|pouch|spoon", RegexOptions.IgnoreCase);
    static readonly Regex NotIt = new(@"motor|servo|belt|pulley|gear|bracket|mount|bearing|screw|bolt|nut|spacer|standoff|sensor", RegexOptions.IgnoreCase);
    const double Lean = 0.15; // how far the top end must lean, sideways per mm up, before it counts

    /// <summary>`sits` is the side the shooter sits on, or null for the middle.</summary>
    public static Answer Find(List<CadPart> shooter, string? sits, RobotFrame frame, string folder)
    {
        var hoods = shooter.Where(p => Hood.IsMatch(p.Label) && !NotIt.IsMatch(p.Label)).Select(p => LeansTo(p, frame, folder)).Where(s => s != null).Distinct().ToList();
        if (hoods.Count == 1) return new(hoods[0]!, true, $"the top of its hood leans to the {hoods[0]}");

        // a catapult's tray swings up and over its shaft
        var cat = shooter.Where(p => p.FullPath.Contains("catapult", StringComparison.OrdinalIgnoreCase) && !NotIt.IsMatch(p.Label)).ToList();
        var tray = cat.Where(p => Tray.IsMatch(p.Label)).MaxBy(p => p.Volume);
        var shaft = cat.Where(p => Pivot.IsMatch(p.Label)).MaxBy(p => p.Box.Size.Length);
        if (hoods.Count == 0 && tray != null && shaft != null)
        {
            var d = frame.DirToRobot(shaft.Box.Center - tray.Box.Center);
            if (Math.Max(Math.Abs(d.X), Math.Abs(d.Y)) > 40) { var over = Side(d.X, d.Y); return new(over, sits == null || sits == over, "the catapult swings its tray over its shaft"); }
        }
        return new(sits ?? "front", false, hoods.Count > 1 ? "its hoods lean different ways" : sits == null ? "it has no hood I could read, so I used the front" : "it has no hood I could read, so I used the side it sits on");
    }

    static string Side(double f, double l) => Math.Abs(f) >= Math.Abs(l) ? (f > 0 ? "front" : "back") : (l > 0 ? "left" : "right");

    /// <summary>The way the top of a curved plate leans, or null when it stands straight, lies flat or its two faces disagree.</summary>
    static string? LeansTo(CadPart part, RobotFrame frame, string folder)
    {
        var file = Path.Combine(folder, part.Stl);
        if (!File.Exists(file)) return null;
        return Leans(Mesh.ReadStl(file).V.Select(frame.ToRobot).ToList());
    }

    /// <summary>Three robot-frame vertices per triangle.</summary>
    public static string? Leans(IReadOnlyList<Vec3> tri)
    {
        if (tri.Count < 3) return null;
        double low = tri.Min(v => v.Z), high = tri.Max(v => v.Z), tall = high - low;
        if (tall < 30) return null;
        double from = high - tall * 0.5;
        var (f, l) = (Slope(v => v.X), Slope(v => v.Y));
        if (Math.Max(Math.Abs(f), Math.Abs(l)) < Lean) return null;
        return Side(f, l);

        // how both edges of the outline move across the top half; 0 when they don't move the same way
        double Slope(Func<Vec3, double> along)
        {
            const int Steps = 8;
            var a = new List<(double z, double v)>(); var b = new List<(double z, double v)>();
            for (int i = 0; i <= Steps; i++)
            {
                // cut a little in from the top, where a rounded edge or a bolt tab would mislead
                double z = from + (high - from) * (0.02 + 0.93 * i / Steps), min = double.MaxValue, max = double.MinValue;
                for (int t = 0; t + 2 < tri.Count; t += 3)
                    for (int e = 0; e < 3; e++)
                    {
                        Vec3 p = tri[t + e], q = tri[t + (e + 1) % 3];
                        if ((p.Z - z) * (q.Z - z) > 0 || Math.Abs(p.Z - q.Z) < 1e-9) continue;
                        double at = along(p + (q - p) * ((z - p.Z) / (q.Z - p.Z)));
                        min = Math.Min(min, at); max = Math.Max(max, at);
                    }
                if (min <= max) { a.Add((z, min)); b.Add((z, max)); }
            }
            if (a.Count < 4) return 0;
            double sa = Fit(a), sb = Fit(b);
            return sa * sb <= 0 || Math.Min(Math.Abs(sa), Math.Abs(sb)) < 0.03 ? 0 : (sa + sb) / 2;
        }
        static double Fit(List<(double z, double v)> p)
        {
            double mz = p.Average(x => x.z), mv = p.Average(x => x.v), d = p.Sum(x => (x.z - mz) * (x.z - mz));
            return d < 1e-9 ? 0 : p.Sum(x => (x.z - mz) * (x.v - mv)) / d;
        }
    }
}
