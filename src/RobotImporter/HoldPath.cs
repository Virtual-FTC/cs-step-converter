using System.Globalization;
using System.Xml;

namespace RobotImporter;

/// <summary>
/// Where held pieces sit inside the robot: a low line from the intake to a gate, and the next shot up at the turret. It is written as the hold_path attribute
/// of &lt;store&gt;: points in the boxes' frame, the piece that is shot next first, the intake end last. A game without
/// hold-path support ignores it and holds the pieces in front of the robot, as before.
/// </summary>
public static class HoldPath
{
    public const double BallRadius = 36, Spacing = 76; // mm; pollen just touching
    const double Cell = 10;
    const double Sideways = 60;                        // how far from the robot's middle line a channel may be

    /// <summary>Points in the LUF frame (+X left, +Y up, +Z front), mm. `tri` holds three LUF vertices per triangle.</summary>
    public static List<Vec3> Make(IReadOnlyList<Vec3> tri, Vec3 lo, Vec3 hi, string pickup, int holds, out bool foundChannel) => Make(tri, lo, hi, pickup, holds, null, out foundChannel, out _);

    /// <summary>`shooter`: where the shooter is. With no clear channel, the pieces go in the open space between it and the intake.</summary>
    public static List<Vec3> Make(IReadOnlyList<Vec3> tri, Vec3 lo, Vec3 hi, string pickup, int holds, Vec3? shooter, out bool foundChannel, out bool foundSpace)
    {
        foundSpace = false;
        double midX = (lo.X + hi.X) / 2, midZ = (lo.Z + hi.Z) / 2;
        double cx = midX, cz = midZ, top = hi.Y - 2 * BallRadius;
        foundChannel = FindColumn(tri, lo, hi, out var fx, out var fz, out var fTop, out var solid);
        if (foundChannel) { cx = fx; cz = fz; top = Math.Min(top, fTop); }
        top = Math.Max(top, BallRadius + 10);

        // The next shot waits up at the turret. The rest queue in a low line from the gate, just before the turret, to the intake.
        double inset = BallRadius + 30;
        Vec3 end = pickup switch
        {
            "back" => new(midX, 0, lo.Z + inset),
            "left" => new(hi.X - inset, 0, midZ),
            "right" => new(lo.X + inset, 0, midZ),
            _ => new(midX, 0, hi.Z - inset),
        };
        Vec3 inward = pickup switch { "back" => new(0, 0, 1), "left" => new(-1, 0, 0), "right" => new(1, 0, 0), _ => new(0, 0, -1) };
        double across = pickup is "left" or "right" ? hi.X - lo.X : hi.Z - lo.Z;
        if (!foundChannel && shooter is { } to && solid != null && InSpace(solid, lo, hi, to, end with { Y = BallRadius + 30 }, holds) is { } open) { foundSpace = true; return open; }
        if (!foundChannel && solid != null) // something tall elsewhere on the robot must not lift the next shot out of a low chassis
        {
            int i = (int)((cx - lo.X) / Cell), j = (int)((cz - lo.Z) / Cell), near = -1;
            for (int x = Math.Max(0, i - 7); x < Math.Min(solid.GetLength(0), i + 8); x++)
                for (int z = Math.Max(0, j - 7); z < Math.Min(solid.GetLength(2), j + 8); z++)
                    for (int y = solid.GetLength(1) - 1; y > near; y--) if (solid[x, y, z]) near = y;
            if (near >= 0) top = Math.Max(Math.Min(top, lo.Y + near * Cell - BallRadius), BallRadius + 10);
        }
        bool lifted = top >= 3 * BallRadius + 10; // with no room above the others, the next shot waits in the line too
        int queued = lifted ? Math.Max(0, holds - 1) : holds;
        double toTurret = (new Vec3(cx, 0, cz) - end).Dot(inward), length = Math.Max(0, queued - 1) * Spacing;
        // a turret close to the intake leaves no room before it: the line then runs on underneath
        double gate = Math.Min(Math.Max(toTurret - 2 * BallRadius, length), across - 2 * inset);
        double step = queued > 1 ? Math.Min(Spacing, gate / (queued - 1)) : 0;

        var path = new List<Vec3>();
        if (lifted) path.Add(new(cx, top, cz));
        for (int i = 0; i < queued; i++) path.Add(OnFloor(end + inward * (gate - i * step)));
        if (gate - Math.Max(0, queued - 1) * step > 5 || queued == 0) path.Add(OnFloor(end)); // where a new piece comes in
        return path;

        // resting on whatever is there: a floor plate, a ramp, or the field
        Vec3 OnFloor(Vec3 p)
        {
            for (double y = BallRadius; solid != null && y < 200 && y < top; y += 5)
                if (Clear(solid, 3, (int)((p.X - lo.X) / Cell), (int)((y - lo.Y) / Cell), (int)((p.Z - lo.Z) / Cell))) return p with { Y = y };
            return p with { Y = BallRadius + 10 };
        }
    }

    /// <summary>
    /// Places in a hopper: open, with a floor below and walls around, each piece next to the one before it. The first is the closest to
    /// the shooter; the rest lead back to the intake. Null when the pieces don't all fit.
    /// </summary>
    static List<Vec3>? InSpace(bool[,,] solid, Vec3 lo, Vec3 hi, Vec3 shooter, Vec3 intake, int holds)
    {
        int nx = solid.GetLength(0), ny = solid.GetLength(1), nz = solid.GetLength(2);
        Vec3 At(int x, int y, int z) => new(lo.X + (x + 0.5) * Cell, lo.Y + (y + 0.5) * Cell, lo.Z + (z + 0.5) * Cell);
        bool Hit(int x, int y, int z, int dx, int dy, int dz, int far)
        {
            for (int i = 0; i < far; i++) { x += dx; y += dy; z += dz; if (x < 0 || y < 0 || z < 0 || x >= nx || y >= ny || z >= nz) return false; if (solid[x, y, z]) return true; }
            return false;
        }
        for (int r = 3; r >= 2; r--)
        {
            var spots = new List<Vec3>();
            int edge = (int)(BallRadius / Cell);
            for (int x = edge; x < nx - edge; x++) for (int y = edge; y < ny - edge; y++) for (int z = edge; z < nz - edge; z++)
            {
                if (solid[x, y, z] || !Clear(solid, r, x, y, z) || !Hit(x, y, z, 0, -1, 0, 12)) continue; // a floor within reach
                int walls = (Hit(x, y, z, 1, 0, 0, nx) ? 1 : 0) + (Hit(x, y, z, -1, 0, 0, nx) ? 1 : 0) + (Hit(x, y, z, 0, 0, 1, nz) ? 1 : 0) + (Hit(x, y, z, 0, 0, -1, nz) ? 1 : 0);
                if (walls >= 3 && Enclosed(solid, lo, At(x, y, z))) spots.Add(At(x, y, z)); // not on top of something low, with walls only far away
            }
            bool Open(Vec3 a, Vec3 b)
            {
                for (double t = 0.25; t < 1; t += 0.25) { var q = a + (b - a) * t; if (!Clear(solid, 1, (int)((q.X - lo.X) / Cell), (int)((q.Y - lo.Y) / Cell), (int)((q.Z - lo.Z) / Cell))) return false; }
                return true;
            }
            foreach (var first in spots.OrderBy(s => (s - shooter).Length).Take(400).Where((_, i) => i % 10 == 0))
            {
                var path = new List<Vec3> { first };
                while (path.Count < holds)
                {
                    var last = path[^1];
                    var next = spots.Where(s => (s - last).Length <= Spacing * 1.35 && path.All(q => (s - q).Length >= 2 * BallRadius) && Open(last, s))
                        .OrderBy(s => (s - intake).Length + (s - last).Length + 0.3 * Math.Abs(s.X - (lo.X + hi.X) / 2)).Cast<Vec3?>().FirstOrDefault();
                    if (next is not { } n) break;
                    path.Add(n);
                }
                if (path.Count == holds) return path.OrderBy(q => (q - first).Length).ToList();
            }
        }
        return null;
    }

    /// <summary>A dual-shooter robot keeps nectar apart: up near the top, about half way along the pollen line.</summary>
    public static List<Vec3> Nectar(IReadOnlyList<Vec3> tri, Vec3 lo, Vec3 hi, List<Vec3> pollen)
    {
        const double radius = 46;
        FindColumn(tri, lo, hi, out _, out _, out _, out var solid);
        Vec3 inEnd = pollen[^1], at = pollen.Count > 1 ? (pollen[1] + inEnd) / 2 : inEnd;
        double y = hi.Y - radius;
        if (solid != null)
        {
            // no higher than the parts around it, or it would float over the robot
            int ix = (int)((at.X - lo.X) / Cell), iz = (int)((at.Z - lo.Z) / Cell), topCell = 0;
            for (int dx = -10; dx <= 10; dx++) for (int dz = -5; dz <= 5; dz++) for (int iy = solid.GetLength(1) - 1; iy > topCell; iy--)
                if (ix + dx >= 0 && iz + dz >= 0 && ix + dx < solid.GetLength(0) && iz + dz < solid.GetLength(2) && solid[ix + dx, iy, iz + dz]) topCell = iy;
            y = lo.Y + topCell * Cell - radius / 2;
            for (int iy = topCell; iy * Cell > 2 * radius + BallRadius; iy--) if (Clear(solid, 4, ix, iy, iz)) { y = lo.Y + (iy + 0.5) * Cell; break; }
        }
        return new() { at with { Y = Math.Max(y, at.Y) }, inEnd };
    }

    /// <summary>Whether a ball there is inside the robot: parts around it in at least 8 of 16 level directions at its middle (one flat wall gives 7), and 6 near its top.</summary>
    static bool Enclosed(bool[,,] solid, Vec3 lo, Vec3 p, int middle = 8, int top = 6) => Around(solid, lo, p) >= middle && Around(solid, lo, p with { Y = p.Y + 26 }) >= top;

    static int Around(bool[,,] solid, Vec3 lo, Vec3 p)
    {
        int n = 0;
        for (int k = 0; k < 16; k++)
        {
            double dx = Math.Cos(k * Math.PI / 8), dz = Math.Sin(k * Math.PI / 8);
            for (int s = 1; ; s++)
            {
                int x = (int)Math.Floor((p.X + dx * s * Cell - lo.X) / Cell), y = (int)Math.Floor((p.Y - lo.Y) / Cell), z = (int)Math.Floor((p.Z + dz * s * Cell - lo.Z) / Cell);
                if (x < 0 || y < 0 || z < 0 || x >= solid.GetLength(0) || y >= solid.GetLength(1) || z >= solid.GetLength(2)) break;
                if (solid[x, y, z]) { n++; break; }
            }
        }
        return n;
    }

    /// <summary>Whether the robot hides a ball there from the side it picks up on: something is in front of at least a fifth of it. In the intake's mouth nothing is.</summary>
    static bool Hidden(bool[,,] solid, Vec3 lo, Vec3 p, string pickup)
    {
        double face = pickup switch { "back" => -90, "left" => 0, "right" => 180, _ => 90 }; // degrees from +X to +Z
        int hit = 0, all = 0;
        for (int k = -3; k <= 3; k++)
        {
            double a = (face + k * 20) * Math.PI / 180, dx = Math.Cos(a), dz = Math.Sin(a);
            foreach (int across in new[] { -25, 0, 25 }) foreach (int up in new[] { -20, 0, 20 })
            {
                all++;
                double f = face * Math.PI / 180, ox = p.X - Math.Sin(f) * across, oz = p.Z + Math.Cos(f) * across;
                for (int s = 1; ; s++)
                {
                    int x = (int)Math.Floor((ox + dx * s * Cell - lo.X) / Cell), y = (int)Math.Floor((p.Y + up - lo.Y) / Cell), z = (int)Math.Floor((oz + dz * s * Cell - lo.Z) / Cell);
                    if (x < 0 || y < 0 || z < 0 || x >= solid.GetLength(0) || y >= solid.GetLength(1) || z >= solid.GetLength(2)) break;
                    if (solid[x, y, z]) { hit++; break; }
                }
            }
        }
        return hit * 5 >= all;
    }

    /// <summary>Whether a ball there stays within the robot's outline. One in a tray may stand up higher than the robot.</summary>
    static bool Within(Vec3 lo, Vec3 hi, Vec3 p, bool tray = false)
    {
        const double r = BallRadius - 6;
        return p.X >= lo.X + r && p.X <= hi.X - r && p.Z >= lo.Z + r && p.Z <= hi.Z - r && p.Y >= lo.Y + r && (tray || p.Y <= hi.Y - r);
    }

    /// <summary>The numbers (from 1) of the first `holds` places that are out in the open or in the mouth of the intake.</summary>
    public static List<int> Outside(IReadOnlyList<Vec3> tri, Vec3 lo, Vec3 hi, List<Vec3> path, int holds, string pickup)
    {
        FindColumn(tri, lo, hi, out _, out _, out _, out var solid);
        return Enumerable.Range(0, Math.Min(holds, path.Count)).Where(i => solid == null || !Within(lo, hi, path[i]) || !Enclosed(solid, lo, path[i]) || !Hidden(solid, lo, path[i], pickup)).Select(i => i + 1).ToList();
    }

    /// <summary>
    /// Moves any of the first `holds` places that is out in the open, or in the mouth of the intake, to one inside the robot: the next shot
    /// straight down if it can, so it stays under its turret, and the others to the nearest open space. With no space left that is as big as
    /// a ball, it goes in among the parts. `rim`: how many ways a piece needs parts around its top: 0 for a tray or a carousel, which has walls
    /// lower than a piece. Returns the numbers (from 1) of those that nothing on the robot hides, such as on a bare plate.
    /// </summary>
    public static List<int> KeepInside(IReadOnlyList<Vec3> tri, Vec3 lo, Vec3 hi, List<Vec3> path, int holds, string pickup, int rim = 6)
    {
        holds = Math.Min(holds, path.Count);
        FindColumn(tri, lo, hi, out _, out _, out _, out var solid);
        if (solid == null) return Enumerable.Range(1, holds).ToList();
        for (int i = 0; i < holds; i++)
        {
            var p = path[i];
            bool Good(Vec3 q, int middle = 8, int top = 6) => Within(lo, hi, q, top == 0) && Enclosed(solid, lo, q, middle, top) && Hidden(solid, lo, q, pickup);
            if (Good(p, 8, rim)) continue;
            bool Apart(Vec3 q, double gap) => path.Take(holds).Where((_, j) => j != i).All(o => (o - q).Length >= gap);
            bool Fits(Vec3 q, int r) => Clear(solid, r, (int)((q.X - lo.X) / Cell), (int)((q.Y - lo.Y) / Cell), (int)((q.Z - lo.Z) / Cell));
            var all = new List<Vec3>();
            for (double x = lo.X + BallRadius; x <= hi.X - BallRadius; x += Cell) for (double y = lo.Y + BallRadius; y <= hi.Y - BallRadius; y += Cell) for (double z = lo.Z + BallRadius; z <= hi.Z - BallRadius; z += Cell) all.Add(new(x, y, z));
            all = all.OrderBy(q => (q - p).Length).ToList();
            Vec3? to = null;
            // well inside first, with parts nearly all around it: a place that only just counts can still show, such as on the floor under an intake
            foreach (var (middle, top) in new[] { (13, 12), (8, 6) })
            {
                for (int r = 3; r >= 1 && to == null && i == 0; r--) // the next shot stays under its shooter if it can
                    for (double y = Math.Min(p.Y, hi.Y - BallRadius); y >= lo.Y + BallRadius && to == null; y -= 5)
                        if (p with { Y = y } is var q && Fits(q, r) && Apart(q, 2 * BallRadius) && Good(q, middle, top)) to = q;
                for (int r = 3; r >= 2 && to == null; r--)
                    foreach (var q in all) if (Apart(q, 2 * BallRadius) && Fits(q, r) && Good(q, middle, top)) { to = q; break; }
            }
            // a crowded robot: in among the parts, then closer to the other pieces
            foreach (double gap in new[] { 2.0 * BallRadius, BallRadius, 0 })
                if (to == null) foreach (var q in all) if (Apart(q, gap) && Good(q)) { to = q; break; }
            // nothing hides it anywhere: where the most parts are around it
            to ??= all.Select(q => (q, n: Around(solid, lo, q))).OrderByDescending(x => x.n).Select(x => (Vec3?)x.q).FirstOrDefault();
            if (to is { } t) path[i] = t;
        }
        return Enumerable.Range(0, holds).Where(i => !Within(lo, hi, path[i], rim == 0) || !Enclosed(solid, lo, path[i], 8, rim) || !Hidden(solid, lo, path[i], pickup)).Select(i => i + 1).ToList();
    }

    static bool Clear(bool[,,] solid, int r, int ix, int iy, int iz)
    {
        for (int dx = -r; dx <= r; dx++) for (int dy = -r; dy <= r; dy++) for (int dz = -r; dz <= r; dz++)
        {
            if (dx * dx + dy * dy + dz * dz > r * r) continue;
            int px = ix + dx, py = iy + dy, pz = iz + dz;
            if (px >= 0 && py >= 0 && pz >= 0 && px < solid.GetLength(0) && py < solid.GetLength(1) && pz < solid.GetLength(2) && solid[px, py, pz]) return false;
        }
        return true;
    }

    /// <summary>The longest upright gap a ball fits through, near the middle line and under the tallest part (the turret or tower).</summary>
    static bool FindColumn(IReadOnlyList<Vec3> tri, Vec3 lo, Vec3 hi, out double x, out double z, out double top, out bool[,,]? grid)
    {
        x = z = top = 0; grid = null;
        int nx = (int)((hi.X - lo.X) / Cell) + 1, ny = (int)((hi.Y - lo.Y) / Cell) + 1, nz = (int)((hi.Z - lo.Z) / Cell) + 1;
        if ((long)nx * ny * nz > 5_000_000) return false;
        var solid = new bool[nx, ny, nz]; grid = solid;
        double tMinX = double.MaxValue, tMaxX = double.MinValue, tMinZ = double.MaxValue, tMaxZ = double.MinValue;
        double tall = lo.Y + (hi.Y - lo.Y) * 0.8;
        for (int i = 0; i + 2 < tri.Count; i += 3)
        {
            Vec3 a = tri[i], u = tri[i + 1] - a, v = tri[i + 2] - a;
            int n = Math.Max(1, (int)Math.Ceiling(Math.Max(Math.Max(u.Length, v.Length), (u - v).Length) / Cell));
            for (int p = 0; p <= n; p++)
                for (int q = 0; p + q <= n; q++)
                {
                    var s = a + u * ((double)p / n) + v * ((double)q / n);
                    int ix = (int)((s.X - lo.X) / Cell), iy = (int)((s.Y - lo.Y) / Cell), iz = (int)((s.Z - lo.Z) / Cell);
                    if (ix < 0 || iy < 0 || iz < 0 || ix >= nx || iy >= ny || iz >= nz) continue;
                    solid[ix, iy, iz] = true;
                    if (s.Y < tall) continue;
                    tMinX = Math.Min(tMinX, s.X); tMaxX = Math.Max(tMaxX, s.X); tMinZ = Math.Min(tMinZ, s.Z); tMaxZ = Math.Max(tMaxZ, s.Z);
                }
        }
        if (tMinX > tMaxX) return false;

        double midX = (lo.X + hi.X) / 2, wantX = Math.Clamp((tMinX + tMaxX) / 2, midX - Sideways, midX + Sideways), wantZ = (tMinZ + tMaxZ) / 2, best = 0;
        int lowest = (int)(BallRadius / Cell), highest = ny - 1 - (int)(2 * BallRadius / Cell);
        // Try a gap as wide as a ball first. Soft rollers often reach into a real channel, so a narrower gap counts too if it is long.
        for (int r = 3; r >= 1 && best <= 0; r--)
        for (int ix = 0; ix < nx; ix++)
            for (int iz = 0; iz < nz; iz++)
            {
                double need = r == 3 ? 2 * Spacing : Math.Max(2 * Spacing, (hi.Y - lo.Y) / 2); // room for three pieces at least
                double px = lo.X + (ix + 0.5) * Cell, pz = lo.Z + (iz + 0.5) * Cell;
                if (px < lo.X + BallRadius || px > hi.X - BallRadius || pz < lo.Z + BallRadius || pz > hi.Z - BallRadius) continue; // it would stick out
                if (Math.Abs(px - midX) > Sideways || px < tMinX || px > tMaxX || pz < tMinZ || pz > tMaxZ) continue;
                int run = 0;
                for (int iy = lowest; iy <= highest; iy++)
                {
                    run = Clear(solid, r, ix, iy, iz) ? run + 1 : 0;
                    double score = run * Cell - Math.Abs(px - wantX) / 2 - Math.Abs(pz - wantZ) / 2;
                    if (run * Cell < need || score <= best) continue;
                    best = score; x = px; z = pz; top = lo.Y + (iy + 0.5) * Cell;
                }
            }
        return best > 0;
    }

    /// <summary>The attribute's text. The boxes' frame has the back at +Z.</summary>
    public static string Text(IEnumerable<Vec3> path) => string.Join(";", path.Select(p => $"{Num.F(Math.Round(p.X, 1), 1)} {Num.F(Math.Round(p.Y, 1), 1)} {Num.F(Math.Round(-p.Z, 1), 1)}"));

    /// <summary>Reads the attribute back to LUF points. Null if it is malformed.</summary>
    public static List<Vec3>? Parse(string text)
    {
        var path = new List<Vec3>();
        foreach (var part in text.Split(';'))
        {
            var t = part.Trim().Split(' ');
            var n = new double[3];
            if (t.Length != 3) return null;
            for (int i = 0; i < 3; i++) if (!double.TryParse(t[i], NumberStyles.Float, CultureInfo.InvariantCulture, out n[i])) return null;
            path.Add(new(n[0], n[1], -n[2]));
        }
        return path;
    }

    /// <summary>Adds (or replaces) the path in a finished game folder, whichever importer made it. Returns what it did.</summary>
    public static string AddTo(string folder)
    {
        var files = GameFolder.RobotFiles(folder).Where(f => Path.GetDirectoryName(Path.GetFullPath(f)) == Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar)).ToList();
        if (files.Count == 0) throw new InvalidDataException($"There is no {GameFolder.RobotFile} in that folder.");
        var doc = new XmlDocument { PreserveWhitespace = true };
        doc.Load(files[0]);
        var box = doc.GetElementsByTagName("collider").Cast<XmlElement>().FirstOrDefault(c => c["store"] != null && c["intake"] != null)
            ?? throw new InvalidDataException("This robot has no intake box that stores pieces, so it holds nothing.");
        if (box["parent"]?.GetAttribute("link") != "unitycomp_0") throw new InvalidDataException("The intake box isn't on the robot's base (unitycomp_0).");

        // in the shape files left is -X and front is -Z
        var tri = new List<Vec3>();
        foreach (var f in Directory.GetFiles(folder, "unitycomp_*.stl")) tri.AddRange(Mesh.ReadStl(f).V.Select(v => new Vec3(-v.X, v.Y, -v.Z)));
        if (tri.Count == 0) throw new InvalidDataException("The folder has no shapes.");
        Vec3 lo = new(tri.Min(v => v.X), tri.Min(v => v.Y), tri.Min(v => v.Z)), hi = new(tri.Max(v => v.X), tri.Max(v => v.Y), tri.Max(v => v.Z));

        var at = box["origin"]!.GetAttribute("xyz").Split(' ').Select(s => double.Parse(s, CultureInfo.InvariantCulture)).ToArray();
        double dx = at[0] - (lo.X + hi.X) / 2, dz = -at[2] - (lo.Z + hi.Z) / 2;
        string side = Math.Abs(dz) >= Math.Abs(dx) ? (dz >= 0 ? "front" : "back") : (dx >= 0 ? "left" : "right");
        int holds = int.TryParse(box["store"]!.GetAttribute("limit"), out var h) ? h : 1;
        var path = Make(tri, lo, hi, side, holds, out var found);
        var open = KeepInside(tri, lo, hi, path, holds, side);
        box["store"]!.SetAttribute("hold_path", Text(path));
        if (!box["intake"]!.HasAttribute("pieces"))
        {
            box["intake"]!.SetAttribute("pieces", "Pollen");
            box.InsertBefore(doc.CreateComment(Mechanisms.SingleComment), box["store"]);
            box.InsertBefore(doc.CreateWhitespace("\n\t\t"), box["store"]);
        }
        // no byte-order mark, same line ends: the file stays as the importer wrote it
        foreach (var file in files)
        using (var w = XmlWriter.Create(file, new XmlWriterSettings { Encoding = new System.Text.UTF8Encoding(false), NewLineHandling = NewLineHandling.None }))
            doc.Save(w);
        return $"{(found ? "Found a clear channel" : "Found no clear channel, so used the robot's middle")} at x {path[0].X:0}, z {path[0].Z:0} mm (left, front), top {path[0].Y:0} mm; {holds} pieces, picked up at the {side}, {path.Count} points.{(open.Count > 0 ? $" Nothing on the robot hides piece {string.Join(" and ", open)}." : "")}";
    }
}
