using System.Text.RegularExpressions;

namespace RobotImporter;

/// <summary>
/// Finds an intake by its shape, for CAD files whose part names say nothing (many suppliers' parts are only numbers).
/// An intake usually has a row of small wheels of one size on one left-right shaft, low down and near one end of the robot.
/// </summary>
public static class IntakeRow
{
    /// <summary>End: 1 when the row is at the end `fwd` points to, -1 at the other end.</summary>
    public sealed record Row(int End, int Count, string Label);

    // round parts that also sit in rows, but aren't an intake
    static readonly Regex NotIt = new(@"motor|gear|encoder|pulley|sprocket|bearing|servo|5000-000|520\d-", RegexOptions.IgnoreCase);
    const int Fewest = 4;
    const double Small = 25, Big = 130, HighestAt = 200; // wheel diameters, and how far up the shaft may be, mm

    /// <summary>The row, or null when there is none or there are rows at both ends.</summary>
    public static Row? Find(IEnumerable<CadPart> parts, IEnumerable<CadPart> driveParts, Vec3 up, Vec3 fwd, Vec3 axle)
    {
        var skip = driveParts.ToHashSet();
        var all = parts.ToList();
        if (all.Count == 0) return null;
        double Size(CadPart p, Vec3 d) => Math.Abs(p.Box.Size.Dot(d));
        double Low(CadPart p, Vec3 d) => p.Box.Center.Dot(d) - Size(p, d) / 2;
        double High(CadPart p, Vec3 d) => p.Box.Center.Dot(d) + Size(p, d) / 2;
        double floor = all.Min(p => Low(p, up)), wide = all.Max(p => High(p, axle)) - all.Min(p => Low(p, axle));
        double back = all.Min(p => Low(p, fwd)), front = all.Max(p => High(p, fwd)), mid = (back + front) / 2, half = Math.Max(1, (front - back) / 2);

        bool IsWheel(CadPart p)
        {
            double a = Size(p, up), b = Size(p, fwd);
            return !NotIt.IsMatch(p.FullPath) && a >= Small && a <= Big && Math.Abs(a - b) < 0.06 * Math.Max(a, b) && p.Box.Center.Dot(up) - floor <= HighestAt
                && p.Cylinders.Any(c => Math.Abs(c.AxisV.Dot(axle)) > 0.98);
        }

        var rows = new List<Row>();
        var wheels = all.Where(p => !skip.Contains(p) && IsWheel(p)).ToList();
        foreach (var one in wheels)
        {
            // the ones of this shape on the same shaft, each place counted once. Left- and right-hand wheels have other names but the same
            // volume; the many different round parts inside one motor don't.
            var at = wheels.Where(p => Math.Abs((p.Box.Center - one.Box.Center).Dot(up)) < 4 && Math.Abs((p.Box.Center - one.Box.Center).Dot(fwd)) < 4 && Math.Abs(Size(p, up) - Size(one, up)) < 0.03 * Size(one, up)
                    && Math.Abs(p.Volume - one.Volume) < 0.03 * one.Volume)
                .Select(p => Math.Round(p.Box.Center.Dot(axle))).Distinct().OrderBy(x => x).ToList();
            if (at.Count < Fewest) continue;
            double span = at[^1] - at[0], gap = at.Zip(at.Skip(1), (a, b) => b - a).Max();
            // motors and drive wheels come in pairs with the whole robot between them; an intake's wheels are spread out
            if (span < 0.25 * wide || gap > 0.5 * span) continue;
            double end = (one.Box.Center.Dot(fwd) - mid) / half;
            if (Math.Abs(end) >= 0.4) rows.Add(new(Math.Sign(end), at.Count, Kind(one.Label)));
        }
        return rows.Select(r => r.End).Distinct().Count() == 1 ? rows.MaxBy(r => r.Count) : null;
    }

    /// <summary>The label without the copy number CAD programs add: "3613-4008-0048:5" and "3613-4008-0048:12" are the same part.</summary>
    static string Kind(string label) => label.Split(':')[0].Trim();
}
